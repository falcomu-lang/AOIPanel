using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AoiStation;
using Path=System.IO.Path;

namespace Acceptance
{
    partial class Program
    {
        const string overlayTrayId="20261128-143205-980-b896e48a47fe42eca99b2a5d37366001";
        static void HistoryContourViewCase()
        {
            string project=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..",".."));
            string storePath=Fixture("reopen-contour-history");
            ZipFile.ExtractToDirectory(Path.Combine(project,"docs","evidence","history-contour-view-20261128","history.zip"),storePath);
            var archive=new Archive(storePath);var tray=archive.Read(overlayTrayId);
            var camera=tray.Cameras.Single();var defect=tray.Slots.Single(s=>s.Column==2).Defects.Single();
            string manifest=archive.FileFor(tray.Id,"tray.json"),tiff=archive.FileFor(tray.Id,camera.Image);
            byte[] originalManifest=File.ReadAllBytes(manifest),originalTiff=File.ReadAllBytes(tiff);
            var evidence=Path.Combine(project,"docs","evidence","scratch-overlay-20261128");
            Check(originalManifest.SequenceEqual(File.ReadAllBytes(Path.Combine(evidence,"tray.json"))) &&
                originalTiff.SequenceEqual(File.ReadAllBytes(Path.Combine(evidence,"CAM2-original.tif"))),"使用前次封存原盤與原 TIFF");
            var observations=camera.ContourSubmissions.Where(s=>s.Paths.Any()).OrderBy(s=>s.IsSeamReview).ToArray();
            Check(observations.Length==2,"兩次封存輪廓");
            var src=defect.Sources.First(s=>!s.IsSeamReview);
            var other=Json.Copy(src);
            Check(DefectContours.Find(src,observations[0],new[]{src,other}).Count==0,"舊盤重疊框不可借用輪廓");
            var indexed=Json.Copy(src);indexed.ObjectIndex=indexed.DefectIndex=indexed.RegionIndex=0;
            Check(DefectContours.Find(indexed,observations[0],new[]{indexed,other}).Count==1,"明確物件／區域／缺陷識別");
            indexed.DefectIndex=1;
            Check(DefectContours.Find(indexed,observations[0],new[]{indexed}).Count==0,"其他缺陷索引");

            var w=new MainWindow(new Station(archive),Fixture("history-contour-settings")){ShowInTaskbar=false,ShowActivated=false};
            w.Show();
            try
            {
                Page(w,2);Ui<TextBox>(w,"Query").Text=tray.Id;Press(w,"SearchButton");
                Pump(()=>Ui<TextBlock>(w,"HistoryImageStatus").Text.Contains("指紋已核對"),"載入封存盤");
                var cells=(Panel)Ui<TrayView>(w,"HistoricalCard").FindName("Cells");
                var button=cells.Children.OfType<Button>().Single(b=>((Slot)b.Tag).Column==2);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
                var list=Ui<ListBox>(w,"DefectList");Check(list.Items.Count==1,"右格一條刮傷");list.SelectedIndex=0;
                var viewer=Ui<ImageViewer>(w,"HistoryImage");
                var surface=(Canvas)viewer.FindName("Surface");var scroll=(ScrollViewer)viewer.FindName("Scroll");
                var mode=Ui<ComboBox>(w,"SelectedContourMode");
                var panel=Ui<StackPanel>(w,"HistoryCompareArea");w.UpdateLayout();
                var outer=Ui<ScrollViewer>(w,"HistoryPage");
                var top=panel.TransformToAncestor((Visual)outer.Content).Transform(new Point(0,0));
                outer.ScrollToVerticalOffset(top.Y);w.UpdateLayout();
                var plus=(Button)viewer.FindName("ZoomPlus");
                double oldScale=surface.Width/camera.Width;
                plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,plus));w.UpdateLayout();
                double scale=surface.Width/camera.Width;
                Check(scale>oldScale && scroll.HorizontalOffset<=450*scale && 450*scale<scroll.HorizontalOffset+scroll.ViewportWidth &&
                    scroll.VerticalOffset<=1130*scale && 1130*scale<scroll.VerticalOffset+scroll.ViewportHeight,"放大仍看到刮傷中心");
                double x=scroll.HorizontalOffset,y=scroll.VerticalOffset;
                foreach(int view in new[]{0,1,2,3})
                {
                    mode.SelectedIndex=view;w.UpdateLayout();
                    var shapes=((Canvas)viewer.FindName("Marks")).Children;
                    var expected=observations.Where(o=>view==3 || (view==1 && !o.IsSeamReview) || (view==2 && o.IsSeamReview)).ToArray();
                    Check(shapes.Count==expected.Length && list.SelectedIndex==0 && surface.Width/camera.Width==scale &&
                        Math.Abs(scroll.HorizontalOffset-x)<1 && Math.Abs(scroll.VerticalOffset-y)<1,"切換維持相同放大範圍／純原圖");
                    for(int i=0;i<expected.Length;i++)
                    {
                        var line=(Polyline)shapes[i];var o=expected[i];var path=o.Paths.Single();
                        Check(line.Stroke==(o.IsSeamReview?Brushes.Coral:Brushes.DeepSkyBlue) &&
                            (line.StrokeDashArray?.Count>0)==o.IsSeamReview && line.Points.Count==path.Points.Length+1 &&
                            line.Points.Last()==line.Points.First(),"來源顏色、虛線與閉合");
                        for(int j=0;j<path.Points.Length;j++)Check(
                            Math.Abs(line.Points[j].X/scale-path.Points[j].X)<1e-7 &&
                            Math.Abs(line.Points[j].Y/scale-path.Points[j].Y-o.SendStart)<1e-7,"WPF 頂點對回 TIFF");
                    }
                    var coords=Ui<TextBlock>(w,"ContourCoordinates").Text;
                    Check(coords.Contains("TIFF (450, 1130)") && coords.Contains("產品本體 (40, 20)") && coords.Contains("第 2 列、第 1 行"),"兩套中心座標");
                    viewer.ReportPointer(new Point(446*scale,1127*scale));
                    var pointer=Ui<TextBlock>(w,"PointerCoordinates").Text;
                    Check(pointer.Contains("TIFF (446, 1127)") && pointer.Contains("(36, 17)"),"游標 TIFF／本體座標");
                    Render(w,"history-contour-"+view);
                    Console.WriteLine("PASS HISTORY-CONTOUR view="+view+" paths="+shapes.Count+" scale="+scale+" TIFF(450,1130) body(40,20)");
                }
                cells.Children.OfType<Button>().Single(b=>((Slot)b.Tag).Column==1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(list.Items.Count==0 && !Ui<StackPanel>(w,"SelectedContourPanel").IsVisible,"空位不殘留上一枚輪廓");
            }
            finally{w.Close();}

            ReopenContourStation(storePath,tray.Id,new[]{40});
            Check(originalManifest.SequenceEqual(File.ReadAllBytes(manifest)) && originalTiff.SequenceEqual(File.ReadAllBytes(tiff)),"歷史檢視保留機判與原 TIFF");
        }

        static void ReopenContourStation(string storePath,string trayId,int[] bodyCenters)
        {
            string project=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..",".."));
            string config=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory).Name;
            string exe=Path.Combine(project,"AoiStation","bin","x64",config,"AoiStation.exe");
            using(var app=Process.Start(new ProcessStartInfo(exe,"--history \""+storePath+"\""){UseShellExecute=false}))
            {
                try
                {
                    var ui=new StationControls(app);ui.Select("歷史查閱");ui.Set("Query",trayId);ui.Click("SearchButton");
                    ui.Until(()=>ui.Id("HistoryImageStatus")?.Current.Name.Contains("指紋已核對")==true,"重開核對原 TIFF");
                    var cell=ui.Id("HistoricalCard").FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button))
                        .Cast<AutomationElement>().Single(b=>b.Current.Name.StartsWith("第 2 列／第 1 行　CAM 2"));
                    ((InvokePattern)cell.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    var items=ui.Id("DefectList").FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem));
                    Check(items.Count==bodyCenters.Length,"獨立歷史程序缺陷數");
                    foreach(int index in bodyCenters.Length==1?new[]{0}:new[]{0,1,0})
                    {
                        ((SelectionItemPattern)items[index].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                        var zoom=ui.Id("HistoryImage").FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"ZoomPlus"));
                        ((InvokePattern)zoom.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                        foreach(int view in new[]{0,1,2,3})
                        {
                            SelectReviewItem(ui.Id("SelectedContourMode"),view);
                            ui.Until(()=>ui.Id("ContourStatus").Current.Name.StartsWith(new[]{"原圖","原幅輪廓","補判輪廓","兩者疊圖"}[view]) &&
                                ui.Id("ContourCoordinates").Current.Name.Contains("產品本體 ("+bodyCenters[index]+", 20)") &&
                                ui.Id("ContourCoordinates").Current.Name.Contains("TIFF ("+(410+bodyCenters[index])+", 1130)"),"獨立程序切換所選刮傷 "+index+" 模式 "+view);
                        }
                    }
                    Console.WriteLine("PASS HISTORY-CONTOUR REOPEN PID="+app.Id+" "+trayId+" CAM2 R1C2 zoom and four modes, defects="+items.Count);
                    Check(app.CloseMainWindow() && app.WaitForExit(10000) && app.ExitCode==0,"關閉歷史查閱程序");
                }finally{if(!app.HasExited){app.Kill();app.WaitForExit(5000);}}
            }
        }

    }
}
