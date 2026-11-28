using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static Rect VisibleControl(FrameworkElement element,FrameworkElement viewport)
        {
            var bounds=element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize));
            Check(element.IsVisible && bounds.Width>0 && bounds.Height>0 &&
                bounds.Left>=-1 && bounds.Top>=-1 && bounds.Right<=viewport.ActualWidth+1 && bounds.Bottom<=viewport.ActualHeight+1,
                "框線超出顯示區 "+element.Name+" "+bounds+" / "+viewport.RenderSize);
            return bounds;
        }
        static void DisplayLayoutWindow()
        {
            var dir=Fixture("display-layout");
            var station=new Station(new Archive(Path.Combine(dir,"history")));
            var w=new MainWindow(station,dir){ShowInTaskbar=false};
            w.Show();
            try
            {
                var viewport=Ui<Grid>(w,"WindowViewport");
                Pump(()=>w.IsLoaded && viewport.ActualWidth>0,"主畫面開啟");
                Check(w.WindowState==WindowState.Maximized,"啟動未使用螢幕工作區");
                var samples=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","..","samples","雙機3列10行"));
                Page(w,1);
                w.ChooseFiles=(f,m)=>new[]{Path.Combine(samples,"主配方.json")};
                Press(w,"OpenMasterButton");Page(w,0);
                w.ChooseFiles=(f,m)=>new[]{Path.Combine(samples,"CAM1.tif"),Path.Combine(samples,"CAM2.tif")};
                Press(w,"ImagesButton");
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled && Ui<TextBlock>(w,"Notice").Text.Contains("CAM2.tif"),"監控雙機原圖就緒");
                for(int i=0;i<2;i++)
                {
                    var previous=station.Current?.Id;
                    Press(w,"TriggerButton");
                    Pump(()=>station.Current!=null && station.Current.Id!=previous && station.Current.Closed && station.Unsaved.Length==0,"雙盤離線取像存檔");
                }
                // Windows limits a native window to its monitor. Size the real client in WPF
                // units so a 125% desktop can also exercise the larger 100% layout.
                w.Content=null;
                w.Content=new Viewbox {Child=viewport,Stretch=Stretch.Uniform};
                foreach(double dpi in new[]{96.0,120.0,144.0})
                {
                    double width=1900*96/dpi,height=998*96/dpi;
                    viewport.Width=width;viewport.Height=height;w.UpdateLayout();
                    Pump(()=>Math.Abs(viewport.ActualWidth-width)<2 && Math.Abs(viewport.ActualHeight-height)<2,"1920x1080 等效工作區 "+dpi);
                    Page(w,0);
                    var page=Ui<ScrollViewer>(w,"MonitorPage");page.ScrollToTop();w.UpdateLayout();
                    var scale=((DockPanel)viewport.Children[0]).LayoutTransform.Value;
                    double expected=Math.Min(viewport.ActualWidth/1350,viewport.ActualHeight/900);
                    Check(Math.Abs(scale.M11-expected)<0.001 && scale.M11==scale.M22,"縮放未依工作區等比調整");
                    VisibleControl(Ui<WrapPanel>(w,"Nav"),viewport);
                    VisibleControl(Ui<TextBlock>(w,"Notice"),viewport);
                    var left=VisibleControl(Ui<TrayView>(w,"CurrentCard"),viewport);
                    var right=VisibleControl(Ui<TrayView>(w,"PreviousCard"),viewport);
                    Check(Math.Abs(left.Top-right.Top)<1 && left.Right<=right.Left+1,"目前及上一盤排列錯位");
                    foreach(string cardName in new[]{"CurrentCard","PreviousCard"})
                    {
                        var cells=(Panel)Ui<TrayView>(w,cardName).FindName("Cells");
                        var buttons=cells.Children.OfType<Button>().ToArray();
                        Check(buttons.Length==60,"雙機盤面格數錯誤");
                        foreach(var button in buttons)
                        {
                            var rect=VisibleControl(button,viewport);
                            foreach(var point in new[]{new Point(rect.Left+1,rect.Top+1),new Point(rect.Right-1,rect.Bottom-1)})
                            {
                                var hit=viewport.InputHitTest(point) as DependencyObject;
                                Check(hit==button || (hit!=null && button.IsAncestorOf(hit)),cardName+" 格位被遮住 "+button.ToolTip);
                            }
                        }
                    }
                    page.ScrollToTop();w.UpdateLayout();Render(viewport,"display-monitor-"+(int)dpi,dpi);
                    for(int i=1;i<=4;i++)
                    {
                        Page(w,i);
                        string button=new[]{"","OpenMasterButton","SearchButton","StepButton","SaveDevices"}[i];
                        var control=Ui<Button>(w,button);control.BringIntoView();w.UpdateLayout();
                        VisibleControl(control,viewport);
                    }
                    OpenSettings(w,"米輪設定");
                    var wheel=Ui<Button>(w,"SaveWheelButton");wheel.BringIntoView();w.UpdateLayout();
                    VisibleControl(wheel,viewport);
                    OpenSettings(w,"相機設定");
                    Console.WriteLine("PASS DISPLAY "+dpi+" DPI equivalent: client "+viewport.RenderSize+
                        ", uniform scale "+scale.M11.ToString("F3")+", all 120 cells hit without scrolling, five pages and wheel save reachable.");
                }
            }
            finally{w.Close();}
        }
    }
}
