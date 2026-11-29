using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AoiStation;
using SeamFixture;
using Path=System.IO.Path;

namespace Acceptance
{
    partial class Program
    {
        // These four TIFF rectangles are independent expectations from the supplier example.
        static readonly Box[] PoseBoxes={B(334,1127,12,6),B(414,1167,12,6),B(357,1184,6,12),B(357,1184,6,12)};
        static readonly string[] PoseLabels={"A-基準","B-平移","C-旋轉","D-基準不可見"};
        static Raster PoseImage(int i)
        {
            var image=new Raster(640,1500,PixelFormats.Gray8);
            int ox=i==0?300:380,oy=i==0?1110:1150;
            for(int v=-54;v<54;v++)
                for(int u=-54;u<64;u++)
                {
                    // Rotate complete pixel cells about a pixel edge, including their extents.
                    int x=i<2?ox+u:ox-v-1,y=i<2?oy+v:oy+u;
                    image.Bytes[y*image.Stride+x]=(byte)(u>=34 && u<46 && v>=17 && v<23?211:90);
                }
            if(i!=3)
            {
                image.Bytes[oy*image.Stride+ox]=100;
                image.Bytes[(oy+(i==2?20:0))*image.Stride+ox+(i<2?20:0)]=101;
            }
            image.Bytes[900*image.Stride+10]=220; // context visible only to the adjacent pair
            return image;
        }

        static void WritePoseTrays()
        {
            var plan=Plan(2,"頭尾",PlanFixtures());
            plan.Rows=plan.Columns=plan.ExpectedProducts=1;plan.SeamReviewLines=80;
            plan.Grid=new GridCalibration{Width=640,Height=1500,Rows=1,Columns=1,First=B(0,925,640,455),Last=B(0,925,640,455)};
            var layout=new Layout{Frames=3,FrameHeight=500,Overlap=50,Cameras=new[]{plan}};
            var store=new Archive(Fixture("PoseHistory"));
            string master=Path.Combine(root,"pose-master.json");Json.Save(master,layout);
            for(int i=0;i<PoseBoxes.Length;i++)
            {
                var station=new Station(store,new PoseMarkerDetector());
                var w=new MainWindow(station,Fixture("pose-settings")){ShowInTaskbar=false,ShowActivated=false};
                w.Show();
                try
                {
                    var image=PoseImage(i);string file=Path.Combine(Fixture(PoseLabels[i]),"CAM2.tif");image.Save(file);
                    Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                    Page(w,0);w.ChooseFiles=(f,m)=>new[]{file};Press(w,"ImagesButton");
                    Ui<ComboBox>(w,"Mode").SelectedIndex=1;Ui<TextBox>(w,"ExternalId").Text=PoseLabels[i];
                    Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"產品姿態就緒");
                    Press(w,"TriggerButton");Pump(()=>station.Current?.Closed==true && station.Unsaved.Length==0,"姿態盤封存");
                    var tray=store.Read(station.Current.Id);var slot=tray.Slots.Single();var d=slot.Defects.Single();
                    var box=PoseBoxes[i];
                    Check(tray.Detector==new PoseMarkerDetector().Version && slot.Camera==2 && slot.State=="NG" && d.Kind=="刮傷" &&
                        Json.Write(d.Bounds)==Json.Write(box) && d.Sources.Count==2 && d.Sources.Count(s=>s.IsSeamReview)==1,"缺陷／兩次來源 "+tray.Id);
                    foreach(var s in d.Sources)
                    {
                        Check(s.SendStart==(s.IsSeamReview?500:950) && Json.Write(s.LocalBounds.Shift(0,s.SendStart))==Json.Write(box),"局部／原圖框");
                        if(i<3)Check(s.Pose.Valid && s.Pose.OriginX==(i==0?300:380) &&
                            s.Pose.OriginY+s.SendStart==(i==0?1110:1150) && s.Pose.AngleDeg==(i==2?90:0) &&
                            s.ProductU.HasValue && s.ProductV.HasValue && Math.Abs(s.ProductU.Value-40)<1e-10 &&
                            Math.Abs(s.ProductV.Value-20)<1e-10,"本體座標 "+s.Describe());
                        else Check(!s.Pose.Valid && !s.ProductU.HasValue && !s.ProductV.HasValue &&
                            s.BodyDescription().Contains("未知（產品定位基準不可見）"),"無基準回退");
                    }
                    var saved=Raster.Load(store.FileFor(tray.Id,tray.Cameras.Single().Image));
                    Check(saved.Bytes.SequenceEqual(image.Bytes) && saved.Bytes.Count(p=>p==211)==box.W*box.H &&
                        Enumerable.Range(box.Y,box.H).All(y=>Enumerable.Range(box.X,box.W).All(x=>saved.Bytes[y*saved.Stride+x]==211)),
                        "原 TIFF 刮傷像素");
                    Page(w,2);Ui<TextBox>(w,"Query").Text=tray.Id;Press(w,"SearchButton");
                    Pump(()=>Ui<TextBlock>(w,"HistoryImageStatus").Text.Contains("指紋已核對") &&
                        Ui<ListBox>(w,"DefectList").Items.Count==1,"封存影像");
                    Ui<ListBox>(w,"DefectList").SelectedIndex=0;
                    var view=Ui<ImageViewer>(w,"HistoryImage");
                    Pump(()=>{
                        double scale=((Canvas)view.FindName("Surface")).Width/640;
                        return ((Canvas)view.FindName("Marks")).Children.OfType<Rectangle>().Any(r=>r.Stroke==Brushes.Red &&
                            Math.Abs(Canvas.GetLeft(r)-box.X*scale)<0.001 && Math.Abs(Canvas.GetTop(r)-box.Y*scale)<0.001 &&
                            Math.Abs(r.Width-Math.Max(1,box.W*scale))<0.001 && Math.Abs(r.Height-Math.Max(1,box.H*scale))<0.001);
                    },"歷史紅框四邊 "+tray.Id);
                    Console.WriteLine("PASS POSE PIXELS {0} {1} CAM2 TIFF ({2},{3},{4},{5}); raw+seam: {6}",PoseLabels[i],
                        tray.Id,box.X,box.Y,box.W,box.H,d.BodySummary());
                }
                finally{w.Close();}
            }
        }

        static void ProductPoseCase()
        {
            var job=new Job{TrayId="pose-edge",Camera=2,Frame=1,SendStart=500,Pixels=new Raster(120,100,PixelFormats.Gray8)};
            var box=B(54,12,1,1);
            var pose=new ProductPose{Valid=true,DatumId="孔",OriginX=10.5,OriginY=20.5,AngleDeg=-36.86989764584402};
            var source=DefectSource.From(job,box,pose);
            Check(source.ProductU.HasValue && Math.Abs(source.ProductU.Value-40)<1e-10 &&
                source.ProductV.HasValue && Math.Abs(source.ProductV.Value-20)<1e-10,"負角度／半像素基準");
            pose.OriginY=null;
            var incomplete=DefectSource.From(job,box,pose);
            pose.OriginY=double.NaN;
            var invalid=DefectSource.From(job,box,pose);
            foreach(var unknown in new[]{incomplete,invalid,DefectSource.From(job,box)})
                Check(!unknown.ProductU.HasValue && !unknown.ProductV.HasValue && unknown.BodyDescription().Contains("未知") &&
                    Json.Write(unknown.LocalBounds)==Json.Write(box),"缺少有效姿態仍保留原始框");
            Console.WriteLine("PASS POSE EDGE negative rotation, subpixel origin, partial/NaN/absent pose");
            using(var writer=Process.Start(TestProcess("--pose-write")))
            {
                if(!writer.WaitForExit(120000)){writer.Kill();throw new TimeoutException("姿態測試站逾時");}
                Check(writer.ExitCode==0,"姿態盤建立與原 TIFF 紅框核對");
            }
            var store=new Archive(Fixture("PoseHistory"));
            using(var app=Process.Start(new ProcessStartInfo(typeof(App).Assembly.Location,"--history \""+store.Root+"\""){UseShellExecute=false}))
            {
                try
                {
                    var ui=new StationControls(app);ui.Select("歷史查閱");
                    for(int i=0;i<PoseLabels.Length;i++)
                    {
                        var tray=store.Search(PoseLabels[i]).Single();var b=PoseBoxes[i];
                        ui.Set("Query",tray.Id);ui.Click("SearchButton");
                        ui.Until(()=>ui.Name(tray.Id+"　1 列 × 1 行")!=null &&
                            ui.Id("HistoryImageStatus")?.Current.Name.Contains("指紋已核對")==true,"重開查盤 "+tray.Id);
                        ui.Until(()=>{
                            var item=ui.Id("DefectList")?.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem));
                            if(item==null)return false;
                            ((SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                            string text=ui.Id("DefectSources")?.Current.Name??"";
                            return text.Contains("TIFF 框 ("+b.X+", "+b.Y+", "+b.W+", "+b.H+")") &&
                                text.Contains("原幅送檢 第 3 幅") && text.Contains("補判合圖 第 2＋3 幅") &&
                                text.Contains(i==3?"本體座標 未知（產品定位基準不可見）":"本體座標 (40, 20) 參考 px");
                        },"獨立主程式查刮傷本體座標 "+tray.Id);
                        Console.WriteLine("PASS POSE REOPEN pid="+app.Id+" "+tray.Id+" "+PoseLabels[i]);
                    }
                    Check(app.CloseMainWindow() && app.WaitForExit(12000) && app.ExitCode==0,"關閉歷史站");
                }
                finally{if(!app.HasExited){app.Kill();app.WaitForExit(5000);}}
            }
        }
    }
}
