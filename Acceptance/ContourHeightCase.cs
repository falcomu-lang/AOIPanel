using System;
using System.IO;
using System.Linq;
using System.Windows;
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
        // Ordered vertex markers, with a concave outside corner and an open scratch.
        static readonly int[] OutlineX={285,345,345,325,325,285}, OutlineY={75,75,95,95,145,145};
        static readonly int[] ScratchX={335,339,344}, ScratchY={128,130,131};
        static void ContourHeightCase()
        {
            var job=new Job{Camera=1,Frame=1,Pixels=new Raster(16,32,PixelFormats.Gray8)};
            var hole=new InspectionContour{ObjectIndex=0,Closed=true,Hole=true,Points=new[]{
                new ContourPoint{X=14.5,Y=31},new ContourPoint{X=16,Y=31},new ContourPoint{X=16,Y=32}}};
            var invalidPath=Json.Copy(hole);invalidPath.Points[0].Y=double.NaN;
            var sample=ContourSubmission.Capture(job,new[]{invalidPath,hole});
            hole.Points[0].X=0;
            Check(sample.Paths.Single().Hole && sample.Paths[0].Points[0].X==14.5 && sample.Error.Contains("0") &&
                ContourSubmission.Capture(job,null)==null && ContourSubmission.Capture(job,new InspectionContour[0]).Paths.Count==0,
                "部分輪廓無效、孔洞與未提供／無檢出");
            var detector=new PoseMarkerDetector();
            foreach(int height in new[]{500,550,1000,1050,2000})
            {
                var pixels=new Raster(16384,height,PixelFormats.Gray8);
                int right=pixels.Width-1,bottom=height-1;
                pixels.Bytes[(bottom-1)*pixels.Stride+right-2]=150;
                pixels.Bytes[(bottom-1)*pixels.Stride+right-1]=151;
                pixels.Bytes[bottom*pixels.Stride+right]=152;
                pixels.Bytes[bottom*pixels.Stride+right-1]=211;
                var reply=detector.InspectAsync(new Job{Camera=2,Frame=1,Pixels=pixels},
                    System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                var last=reply.Contours.Single().Points.Last();
                Check(last.X==right && last.Y==bottom,"全寬原像素右下頂點 "+height);
                Console.WriteLine("PASS CONTOUR-INPUT 16384x"+height+" Gray8 last vertex="+last.X+","+last.Y);
            }
            var store=new Archive(Fixture("contour-history"));
            var station=new Station(store,new PoseMarkerDetector());
            var w=new MainWindow(station,Fixture("contour-settings")){ShowInTaskbar=false,ShowActivated=false};
            w.Show();
            try
            {
                var choices=Ui<ComboBox>(w,"FrameHeight");
                Check(!choices.IsEditable && choices.Items.Cast<int>().SequenceEqual(new[]{500,1000}),"可指定原幅高度");
                var group=PlanFixtures();
                foreach(int h in new[]{500,1000})
                {
                    var plan=Plan(2,"頭尾",group);
                    plan.Rows=plan.Columns=plan.ExpectedProducts=1;plan.SeamReviewLines=80;
                    var cell=B(0,2*h-75,640,455);
                    plan.Grid=new GridCalibration{Width=640,Height=3*h,Rows=1,Columns=1,First=cell,Last=cell};
                    var layout=new Layout{Frames=3,FrameHeight=h,Overlap=50,Cameras=new[]{plan}};
                    string dir=Fixture("contour-"+h);
                    string master=Path.Combine(dir,"master.json"),file=Path.Combine(dir,"CAM2.tif");
                    Json.Save(master,layout);
                    var raw=new Raster(640,3*h,PixelFormats.Gray8);
                    raw.Put(PoseImage(0),1000,2*h,500);
                    raw.Bytes[(2*h-100)*raw.Stride+10]=220;
                    for(int i=0;i<OutlineX.Length;i++)raw.Bytes[(2*h+OutlineY[i])*raw.Stride+OutlineX[i]]=(byte)(130+i);
                    for(int i=0;i<ScratchX.Length;i++)raw.Bytes[(2*h+ScratchY[i])*raw.Stride+ScratchX[i]]=(byte)(150+i);
                    raw.Save(file);
                    Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                    Check((int)choices.SelectedItem==h,"主配方高度讀回");
                    Page(w,0);w.ChooseFiles=(f,m)=>new[]{file};Press(w,"ImagesButton");
                    Ui<ComboBox>(w,"Mode").SelectedIndex=1;
                    Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"輪廓案例就緒");
                    string previous=station.Current?.Id;Press(w,"TriggerButton");
                    Pump(()=>station.Current?.Id!=previous && station.Current?.Closed==true && station.Unsaved.Length==0,"輪廓封存");
                    var tray=new Archive(store.Root).Read(station.Current.Id);
                    var cam=tray.Cameras.Single();
                    var sends=cam.ContourSubmissions.OrderBy(s=>s.IsSeamReview).ThenBy(s=>s.Frame).ToArray();
                    Check(sends.Select(s=>s.Height).SequenceEqual(new[]{h,h+50,h+50,2*h}) && sends.Last().IsSeamReview,"原幅、重疊、補判實際高度");
                    var observed=sends.Where(s=>s.Paths.Count>0).ToArray();
                    Check(observed.Length==2 && tray.Slots.Single().Defects.Count==1 &&
                        Raster.Load(store.FileFor(tray.Id,cam.Image)).Bytes.SequenceEqual(raw.Bytes),"輪廓與原圖及刮傷數");
                    foreach(var send in observed)
                    {
                        Check(send.Paths.Count==2 && send.Error==null,"同次兩條輪廓");
                        foreach(var path in send.Paths)
                        {
                            bool product=!path.DefectIndex.HasValue;
                            int[] xs=product?OutlineX:ScratchX,ys=product?OutlineY:ScratchY;
                            Check(path.ObjectIndex==0 && path.RegionIndex==0 && path.Closed==product &&
                                path.Points.Select(p=>p.X).SequenceEqual(xs.Select(x=>(double)x)) &&
                                path.Points.Select(p=>p.Y+send.SendStart).SequenceEqual(ys.Select(y=>(double)(2*h+y))),"歷史逐頂點對回 TIFF");
                        }
                    }
                    Page(w,2);Ui<TextBox>(w,"Query").Text=tray.Id;Press(w,"SearchButton");
                    var toggle=Ui<CheckBox>(w,"ShowContours");toggle.IsChecked=true;toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,toggle));
                    var viewer=Ui<ImageViewer>(w,"HistoryImage");
                    Pump(()=>((TextBlock)Ui<TrayView>(w,"HistoricalCard").FindName("Number")).Text.Contains(tray.Id) &&
                        Ui<TextBlock>(w,"HistoryImageStatus").Text.Contains("指紋已核對") &&
                        ((Canvas)viewer.FindName("Marks")).Children.OfType<Polyline>().Count()==4,"歷史輪廓疊圖");
                    double scale=((Canvas)viewer.FindName("Surface")).Width/640;
                    foreach(var line in ((Canvas)viewer.FindName("Marks")).Children.OfType<Polyline>())
                    {
                        bool outside=line.Stroke==Brushes.DeepSkyBlue;
                        var xs=outside?OutlineX:ScratchX;var ys=outside?OutlineY:ScratchY;
                        Check(line.Points.Count==xs.Length+(outside?1:0) && Enumerable.Range(0,line.Points.Count).All(i=>
                            Math.Abs(line.Points[i].X-xs[i%xs.Length]*scale)<1e-6 &&
                            Math.Abs(line.Points[i].Y-(2*h+ys[i%ys.Length])*scale)<1e-6),"WPF 輪廓逐點與閉合邊");
                    }
                    foreach(int rejected in new[]{499,550,1050,2000,2050,4000})
                    {
                        layout.FrameHeight=rejected;
                        string bad=Path.Combine(dir,"invalid.json");Json.Save(bad,layout);
                        Page(w,1);w.ChooseFiles=(f,m)=>new[]{bad};Press(w,"OpenMasterButton");Page(w,0);
                        Check(!Ui<Button>(w,"TriggerButton").IsEnabled && Ui<TextBlock>(w,"NextReady").Text.Contains("500 或 1000"),"拒絕配方高度 "+rejected);
                    }
                    Console.WriteLine("PASS CONTOUR-HEIGHT CAM2 "+tray.Id+" H="+h+" submissions="+string.Join("/",sends.Select(s=>s.Height))+
                        " two paths, raw/seam TIFF vertices and WPF polylines matched; 499/550/1050/2000/2050/4000 rejected as recipe heights");
                }
            }
            finally{w.Close();}
        }
    }
}
