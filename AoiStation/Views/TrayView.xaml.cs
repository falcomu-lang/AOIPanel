using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;

namespace AoiStation
{
    public partial class TrayView : UserControl
    {
        Tray shown;
        int firstRow=1,firstCol=1;
        string overviewKey;
        bool rebuild;
        readonly List<Button> buttons=new List<Button>();
        public event Action<Tray,Slot> Selected;
        public event Action<Tray> ReviewRequested;
        void ReviewOwnership(object sender,RoutedEventArgs e){if(shown!=null)ReviewRequested?.Invoke(shown);}
        static readonly Dictionary<string,Brush> Colors=new Dictionary<string,Brush>
        {{"待檢",Brush("#EDF1F3")},{"檢測中",Brush("#D9EDF0")},{"NG",Brush("#F9DBD8")},{"OK",Brush("#DCEDE5")},
         {"空位",Brush("#EDF1F3")},{"預留空位",Brush("#EDF1F3")},{"缺片",Brush("#F7E9C9")},{"檢測無效",Brush("#ECDFF0")},{"未檢測",Brush("#E5E8EA")}};
        static Brush Brush(string hex){var b=(Brush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b;}
        public TrayView(){InitializeComponent();}
        public void Render(string heading,Tray t,Slot selected)
        {
            Heading.Text=heading;
            int unassigned=t?.Cameras.Sum(c=>c.Unassigned.Count)??0;
            OwnershipReview.Visibility=unassigned==0?Visibility.Collapsed:Visibility.Visible;
            OwnershipReview.Content="查看歸屬待複核紅框（"+unassigned+" 筆觀測）";
            if(t==null)
            {
                if(shown!=null){shown=null;buttons.Clear();Cells.Children.Clear();Progress.Text=Summary.Text="";}
                Number.Text="尚無盤紀錄";return;
            }
            bool large=t.Config.Rows>12 || t.Config.Columns>10;
            OverviewPanel.Visibility=large?Visibility.Visible:Visibility.Collapsed;
            if(shown!=t || rebuild)
            {
                if(shown!=t){firstRow=firstCol=1;overviewKey=null;}
                rebuild=false;shown=t;Cells.Children.Clear();buttons.Clear();Cells.Columns=1+Math.Min(large?10:int.MaxValue,t.Config.Columns-firstCol+1);
                Cells.Children.Add(new TextBlock());
                for(int col=firstCol;col<firstCol+Cells.Columns-1;col++) Cells.Children.Add(Label("列 "+col));
                var slots=t.Slots.ToDictionary(s=>(s.Row-1)*t.Config.Columns+s.Column);
                for(int row=firstRow;row<=Math.Min(t.Config.Rows,firstRow+11);row++)
                {
                    Cells.Children.Add(Label("行 "+row));
                    for(int col=firstCol;col<firstCol+Cells.Columns-1;col++)
                    {
                        Slot s;
                        if(!slots.TryGetValue((row-1)*t.Config.Columns+col,out s))
                        {
                            Cells.Children.Add(new Border());
                            continue;
                        }
                        var b=new Button {Tag=s,Padding=new Thickness(3,1,3,1),Margin=new Thickness(2,1,2,1),MinWidth=42};
                        b.Click+=(o,e)=>Selected?.Invoke(t,s); Cells.Children.Add(b);buttons.Add(b);
                    }
                }
            }
            Number.Text=t.Id+"　"+t.Config.Columns+" 列 × "+t.Config.Rows+" 行";
            Progress.Text=string.Format("{0}　取像最低 {1} / {2} 幅　·　已結算 {3} / {4} 格",t.Incomplete?"取像不完整":t.Closed?"取像完成":"取像中",
                t.Cameras.Min(c=>c.CompleteFrames),t.Config.Frames,t.Slots.Count(s=>s.Final),t.Slots.Count);
            Summary.Text=string.Format("{0} NG　{1} 無效　·　{2}　·　{3}\n{4}",t.Slots.Count(s=>s.State=="NG"),
                t.Slots.Count(s=>s.State=="檢測無效"),t.CaptureOnly?"僅取像":"生產檢測",t.SaveState,
                string.Join("　",t.Cameras.Select(c=>"C"+c.Id+" "+c.Recipe.Version)))+"　·　"+t.Config.Storage.OriginalDescription;
            Progress.Text+="\n"+ProductCounts.For(t).Description();
            int mixed=t.Slots.Count(s=>s.HasIncompleteDefects());
            if(mixed>0)Summary.Text+="　無效中已發現缺陷 "+mixed+" 片";
            if(t.FrameOnly)
            {
                var frames=t.Cameras.SelectMany(c=>c.Inspections).ToList();
                int review=frames.Count(f=>f.NeedsGradeReview);
                Summary.Text=string.Format("逐幅檢測　OK {0}　NG {1}{2}　·　{3}　·　{4}",frames.Count(f=>f.Verdict=="OK"),
                    frames.Count(f=>f.Verdict=="NG"),review>0?"（待複判 "+review+"）":"",t.SaveState,string.Join("　",t.Cameras.Select(c=>"C"+c.Id+" "+c.Recipe.Version)));
            }
            foreach(var b in buttons)
            {
                var s=(Slot)b.Tag;string state=Display(t,s);b.Content=ProductCounts.SuspectMissing(t,s)?"疑似缺片":state;b.Background=Colors[state];
                if(s.HasIncompleteDefects())b.Content="無效＊";
                b.BorderBrush=s==selected?Brushes.DarkCyan:Brushes.Transparent;
                b.ToolTip=string.Format("第 {1} 列／第 {0} 行　CAM {2}　{3}",s.Row,s.Column,s.Camera,s.Reason);
                System.Windows.Automation.AutomationProperties.SetName(b,b.ToolTip+" "+s.State);
            }
            if(large)DrawOverview(t,selected);
        }
        static string Display(Tray t,Slot s){return ProductCounts.DisplayState(t,s);}
        void DrawOverview(Tray t,Slot selected)
        {
            string key=t.Id+"/"+t.Slots.Count(s=>s.Final)+"/"+t.Slots.Count(s=>s.State=="檢測中")+"/"+selected?.Row+"/"+selected?.Column;
            if(overviewKey==key)return;overviewKey=key;
            int w=t.Config.Columns,h=t.Config.Rows;var bytes=new byte[checked(w*h*4)];
            foreach(var s in t.Slots)
            {
                int i=((s.Row-1)*w+s.Column-1)*4;var color=((SolidColorBrush)Colors[Display(t,s)]).Color;
                if(s==selected)color=System.Windows.Media.Colors.DarkCyan;
                bytes[i]=color.B;bytes[i+1]=color.G;bytes[i+2]=color.R;bytes[i+3]=255;
            }
            RenderOptions.SetBitmapScalingMode(Overview,BitmapScalingMode.NearestNeighbor);
            Overview.Source=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bytes,w*4);
        }
        void MovePage(object sender,RoutedEventArgs e)
        {
            var d=((string)((Button)sender).Tag).Split(',');
            firstRow=Math.Max(1,Math.Min(((shown.Config.Rows-1)/12)*12+1,firstRow+12*int.Parse(d[0])));
            firstCol=Math.Max(1,Math.Min(((shown.Config.Columns-1)/10)*10+1,firstCol+10*int.Parse(d[1])));
            rebuild=true;Render(Heading.Text,shown,null);
        }
        void OverviewClick(object sender,MouseButtonEventArgs e)
        {
            var pos=e.GetPosition(Overview);int row=Math.Min(shown.Config.Rows,(int)(pos.Y/Overview.ActualHeight*shown.Config.Rows)+1);
            int col=Math.Min(shown.Config.Columns,(int)(pos.X/Overview.ActualWidth*shown.Config.Columns)+1);
            var slot=shown.Slots.SingleOrDefault(s=>s.Row==row && s.Column==col);if(slot==null)return;
            firstCol=((col-1)/10)*10+1;firstRow=((row-1)/12)*12+1;rebuild=true;Render(Heading.Text,shown,slot);Selected?.Invoke(shown,slot);
        }
        static TextBlock Label(string s){return new TextBlock { Text=s,HorizontalAlignment=HorizontalAlignment.Center };}
    }
}
