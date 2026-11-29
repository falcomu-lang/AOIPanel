using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace AoiStation
{
    public partial class ProductRuleEditor : UserControl
    {
        public sealed class Entry
        {
            public string Kind {get;set;}
            public string Action {get;set;}="依門檻";
            public string Metric {get;set;}="外框寬";
            public string Size {get;set;}
            public string Floor {get;set;}
            public string Total {get;set;}
            public string W {get;set;}
            public string H {get;set;}
            public string Local {get;set;}
        }
        readonly ObservableCollection<Entry> entries=new ObservableCollection<Entry>();
        readonly TextBox[,] scales=new TextBox[3,2];
        public ProductRuleEditor()
        {
            InitializeComponent();RulesGrid.ItemsSource=entries;
            Actions.ItemsSource=new[]{"依門檻","直接 NG","只記錄"};
            Metrics.ItemsSource=new[]{"外框寬","外框高","核心長度","核心面積"};
            for(int cam=0;cam<3;cam++)
            {
                var row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,3,12,3)};
                ScaleFields.Children.Add(row);
                for(int axis=0;axis<2;axis++)
                {
                    row.Children.Add(new TextBlock{Text=axis==0?"CAM "+(cam+1)+" X ":" Y ",VerticalAlignment=VerticalAlignment.Center});
                    scales[cam,axis]=new TextBox{Width=68};row.Children.Add(scales[cam,axis]);
                }
            }
        }
        void AddRow(object sender,RoutedEventArgs e){var row=new Entry();entries.Add(row);RulesGrid.SelectedItem=row;RulesGrid.ScrollIntoView(row);}
        void RemoveRow(object sender,RoutedEventArgs e){if(RulesGrid.SelectedItem is Entry row)entries.Remove(row);}
        internal void LoadRules(ProductRuleSet set)
        {
            entries.Clear();EnabledBox.IsChecked=set?.Enabled==true;
            foreach(var saved in set?.Rules??Enumerable.Empty<DefectRule>())
            {
                var r=saved??new DefectRule();
                entries.Add(new Entry{Kind=r.Kind,Action=r.Action,Metric=r.Metric,Size=Text(r.Size),Floor=Text(r.CountFloor),
                    Total=Text(r.Total),W=Text(r.WindowW),H=Text(r.WindowH),Local=Text(r.Local)});
            }
            for(int i=0;i<3;i++)
            {
                var scale=set?.Scales?.FirstOrDefault(s=>s?.Camera==i+1);
                scales[i,0].Text=Text(scale?.X);scales[i,1].Text=Text(scale?.Y);
            }
        }
        static string Text(decimal? n)=>n?.ToString(CultureInfo.InvariantCulture)??"";
        static decimal? Number(string text,string label)
        {
            if(string.IsNullOrWhiteSpace(text))return null;
            if(decimal.TryParse(text.Trim(),NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var n))return n;
            throw new InvalidDataException(label+" 請輸入數值，例如 0.02");
        }
        static int? Count(string text,string label)
        {
            if(string.IsNullOrWhiteSpace(text))return null;
            if(int.TryParse(text.Trim(),out var n))return n;
            throw new InvalidDataException(label+" 請輸入整數");
        }
        internal ProductRuleSet ReadRules()
        {
            RulesGrid.CommitEdit(DataGridEditingUnit.Cell,true);RulesGrid.CommitEdit(DataGridEditingUnit.Row,true);
            var set=new ProductRuleSet{Enabled=EnabledBox.IsChecked==true};
            foreach(var e in entries)
                set.Rules.Add(new DefectRule{Kind=e.Kind?.Trim(),Action=e.Action,Metric=e.Metric,Size=Number(e.Size,"單一尺寸"),
                    CountFloor=Number(e.Floor,"參與計數下限"),Total=Count(e.Total,"整枚數"),WindowW=Number(e.W,"區寬"),
                    WindowH=Number(e.H,"區高"),Local=Count(e.Local,"區內數")});
            for(int i=0;i<3;i++)
            {
                var x=Number(scales[i,0].Text,"CAM "+(i+1)+" X");
                var y=Number(scales[i,1].Text,"CAM "+(i+1)+" Y");
                if(x.HasValue || y.HasValue)set.Scales.Add(new ProductScale{Camera=i+1,X=x,Y=y});
            }
            return !set.Enabled && set.Rules.Count==0 && set.Scales.Count==0?null:set;
        }
    }
}
