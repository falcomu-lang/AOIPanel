using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        // Independent oracle: flood-fill the actual archived TIFF from a pixel on each scratch.
        static HashSet<int> ScratchPixels(Raster image,int startX,int startY)
        {
            var pixels=new HashSet<int>();
            var pending=new Queue<int>();
            pending.Enqueue(startY*image.Width+startX);
            while(pending.Count>0)
            {
                int at=pending.Dequeue(),x=at%image.Width,y=at/image.Width;
                if(image.Bytes[y*image.Stride+x]!=211 || !pixels.Add(at))continue;
                if(x>0)pending.Enqueue(at-1);
                if(x+1<image.Width)pending.Enqueue(at+1);
                if(y>0)pending.Enqueue(at-image.Width);
                if(y+1<image.Height)pending.Enqueue(at+image.Width);
            }
            return pixels;
        }

        static void CheckScratchLayer(Polyline line,Raster tiff,double scale,HashSet<int> expected,bool seam)
        {
            Check(line.Stroke==(seam?Brushes.Coral:Brushes.DeepSkyBlue) && (line.StrokeDashArray?.Count>0)==seam &&
                line.Points.First()==line.Points.Last(),"重開後原幅藍線與補判橘虛線閉合");
            var points=line.Points.Select(p=>new Point(p.X/scale,p.Y/scale)).ToArray();
            var polygon=new StreamGeometry();
            using(var context=polygon.Open())
            {
                context.BeginFigure(points[0],true,true);
                context.PolyLineTo(points.Skip(1).ToArray(),true,false);
            }
            var b=polygon.Bounds;
            Check(b.Left>=0 && b.Right<=tiff.Width && b.Top>=0 && b.Bottom<=tiff.Height,"輪廓超出 TIFF");
            var enclosed=new HashSet<int>();
            for(int y=(int)Math.Floor(b.Top);y<Math.Ceiling(b.Bottom);y++)
                for(int x=(int)Math.Floor(b.Left);x<Math.Ceiling(b.Right);x++)
                    if(polygon.FillContains(new Point(x+.5,y+.5)))enclosed.Add(y*tiff.Width+x);
            Check(expected.SetEquals(enclosed),"實際 WPF 圖層包住的像素必須只等於選取的刮傷");
        }

        static void ScratchPairHistory()
        {
            string trayId=CaptureScratchExample(true);
            string historyPath=Fixture("scratch-pair-history");
            var store=new Archive(historyPath);
            var tray=store.Read(trayId);
            var camera=tray.Cameras.Single();
            var tiff=Raster.Load(store.FileFor(trayId,camera.Image));
            var masks=new[]{ScratchPixels(tiff,436,1124),ScratchPixels(tiff,446,1124)};
            Check(masks.All(m=>m.Count==67) && !masks[0].Overlaps(masks[1]),"原 TIFF 含兩條各 67 像素的獨立刮傷");
            var window=new MainWindow(new Station(store),Fixture("scratch-pair-reopen")){ShowInTaskbar=false,ShowActivated=false};
            window.Show();
            try
            {
                Page(window,2);Ui<TextBox>(window,"Query").Text=trayId;Press(window,"SearchButton");
                Pump(()=>Ui<TextBlock>(window,"HistoryImageStatus").Text.Contains("指紋已核對"),"重開雙刮傷原 TIFF");
                var cells=(Panel)Ui<TrayView>(window,"HistoricalCard").FindName("Cells");
                cells.Children.OfType<Button>().Single(b=>((Slot)b.Tag).Column==2).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var list=Ui<ListBox>(window,"DefectList");
                var viewer=Ui<ImageViewer>(window,"HistoryImage");
                var marks=(Canvas)viewer.FindName("Marks");
                var surface=(Canvas)viewer.FindName("Surface");
                var scroll=(ScrollViewer)viewer.FindName("Scroll");
                Check(list.Items.Count==2,"同一枚產品有兩筆缺陷");
                foreach(int index in new[]{0,1,0})
                {
                    list.SelectedIndex=index;
                    var plus=(Button)viewer.FindName("ZoomPlus");
                    plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,plus));
                    var page=Ui<ScrollViewer>(window,"HistoryPage");
                    var panel=Ui<StackPanel>(window,"HistoryCompareArea");
                    window.UpdateLayout();
                    page.ScrollToVerticalOffset(panel.TransformToAncestor((Visual)page.Content).Transform(new Point()).Y);
                    window.UpdateLayout();
                    int cx=450+index*10,u=40+index*10;
                    foreach(int mode in new[]{0,1,2,3})
                    {
                        Ui<ComboBox>(window,"SelectedContourMode").SelectedIndex=mode;window.UpdateLayout();
                        double scale=surface.Width/tiff.Width;
                        var visible=new Rect(scroll.HorizontalOffset,scroll.VerticalOffset,scroll.ViewportWidth,scroll.ViewportHeight);
                        Check(visible.Contains(new Rect((cx-14)*scale,1124*scale,28*scale,12*scale)),"放大後整條選定刮傷仍在可視範圍內");
                        int layers=mode==0?0:mode==3?2:1;
                        Check(scale>1 && marks.Children.Count==layers,"四種模式的實際圖層數");
                        for(int i=0;i<layers;i++)
                            CheckScratchLayer((Polyline)marks.Children[i],tiff,scale,masks[index],mode==2 || i==1);
                        string coords=Ui<TextBlock>(window,"ContourCoordinates").Text;
                        Check(coords.Contains("TIFF ("+cx+", 1130)") && coords.Contains("產品本體 ("+u+", 20)"),"雙刮傷框中心 TIFF 和本體");
                        int px=436+index*10;
                        viewer.ReportPointer(new Point(px*scale,1124*scale));
                        string pointer=Ui<TextBlock>(window,"PointerCoordinates").Text;
                        Check(pointer.Contains("TIFF ("+px+", 1124)") && pointer.Contains("("+(px-410)+", 14)"),"所選刮傷像素的游標與本體座標");
                        if(mode==3)Render(window,"scratch-pair-"+(index+1));
                    }
                    Console.WriteLine("PASS SCRATCH-PAIR selection="+(index+1)+" TIFF=("+cx+",1130) body=("+u+",20) each layer encloses 67 selected pixels, 0 neighbor pixels");
                }
            }
            finally{window.Close();}
            ReopenContourStation(historyPath,trayId,new[]{40,50});
            Check(new Archive(historyPath).Read(trayId).Slots.Sum(s=>s.Defects.Count)==2,"獨立程序重開後整盤最終缺陷數");
        }
    }
}
