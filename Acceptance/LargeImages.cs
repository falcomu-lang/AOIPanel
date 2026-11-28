using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        const int LargeTimeout=300000;
        static void StartLargeApplication()
        {
            var application=new App {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            application.Resources.MergedDictionaries.Add(new ResourceDictionary {Source=new Uri("/AoiStation;component/Views/Styles.xaml",UriKind.Relative)});
        }
        static void LargeImages()
        {
            StartLargeApplication();
            var station=new Station(new Archive(Fixture("large-history")));
            var samples=Fixture("large-input");
            var window=new MainWindow(station,samples){ShowActivated=false,ShowInTaskbar=false};
            var watch=new Stopwatch();
            long peakPrivate=0;
            object sampleLock=new object();
            Action measure=()=>{
                using(var process=Process.GetCurrentProcess())
                    lock(sampleLock)peakPrivate=Math.Max(peakPrivate,process.PrivateMemorySize64);
            };
            using(var timer=new Timer(_=>measure(),null,0,100))
            {
                window.Show();
                try
                {
                    watch.Start();Press(window,"SamplesButton");
                    Pump(()=>Ui<TextBlock>(window,"SourceStatus").Text.Contains("3 支"),"載入三張全尺寸範例",LargeTimeout);
                    Console.WriteLine("Generate TIFFs and load 3 cameras: {0:F2} s",watch.Elapsed.TotalSeconds);
                    string dir=Path.Combine(samples,"16384x20000");
                    var layout=Samples.FullLayout();
                    Json.Save(Path.Combine(dir,"parameters/full.json"),new {stage="Full",sample=true});
                    layout.Cameras=Enumerable.Range(1,3).Select(id=>new CameraPlan {Camera=id,Enabled=true,Columns=2,Rows=10,ExpectedProducts=20,
                        Mode=new[]{"頭尾","頭中尾","全幅"}[id-1],Head="parameters/head.json",Middle="parameters/middle.json",Tail="parameters/tail.json",Full="parameters/full.json"}).ToArray();
                    string path=Path.Combine(dir,"large-master.json");Json.Save(path,layout);
                    Page(window,1);window.ChooseFiles=(f,m)=>new[]{path};Press(window,"OpenMasterButton");
                    Check(Ui<TextBlock>(window,"Validation").Text.Contains("整組已驗證"),"全尺寸主配方預驗證");
                    var first=CaptureLarge(window,station);
                    Check(first.Config.ActiveCameras().Length==3 && first.Config.SlotCount()==60 &&
                        first.Cameras.Select(c=>c.Recipe.Stages.Count).SequenceEqual(new[]{2,3,1}),"全尺寸三機主配方");
                    Page(window,2);
                    Pump(()=>Ui<Button>(window,"ReplayHistoryButton").IsEnabled,"歷史原圖",LargeTimeout);
                    var viewer=Ui<ImageViewer>(window,"HistoryImage");
                    Pump(()=>((TextBlock)viewer.FindName("ScaleLabel")).Text.Contains("16384 × 20000"),"大圖顯示",LargeTimeout);
                    Render(window,"large-history");
                    watch.Restart();Press(window,"ReplayHistoryButton");
                    Pump(()=>Ui<ScrollViewer>(window,"ReplayPage").IsVisible && Ui<Button>(window,"ReplayTrigger").IsEnabled,"歷史回放載入",LargeTimeout);
                    Console.WriteLine("Reload 3 archived TIFFs: {0:F2} s",watch.Elapsed.TotalSeconds);
                    var second=CaptureLarge(window,station);
                    Check(second.Parent==first.Id,"回放來源");
                    measure();
                    using(var proc=Process.GetCurrentProcess())
                        Console.WriteLine("WPF run peak working set {0:F1} MiB; sampled peak private bytes {1:F1} MiB (100 ms).",
                            proc.PeakWorkingSet64/1048576.0,peakPrivate/1048576.0);
                    for(int c=0;c<3;c++)
                    {
                        string name="CAM"+(c+1)+".tif";
                        string original=LargeHash(Path.Combine(samples,"16384x20000",name),c+1);
                        foreach(var t in new[]{first,second})
                        {
                            var cam=t.Cameras[c];
                            Check(cam.Id==c+1 && cam.Width==16384 && cam.CompleteFrames==40 && cam.Spans.Count==40,"相機幅數");
                            for(int f=0;f<40;f++)Check(cam.Spans[f].Start==f*500 && cam.Spans[f].Count==500 && cam.Spans[f].Issue==null,"行表");
                            Check(cam.Timing.Stages.All(v=>v.Active==0) && Measure(t,cam.Id,Stage.Tiff).Milliseconds>0 &&
                                Measure(t,cam.Id,Stage.Acquisition).Milliseconds>0 && Measure(t,cam.Id,Stage.DetectorCall).Finished==0,"全尺寸各機耗時");
                            Check(LargeHash(station.Store.FileFor(t.Id,cam.Image),c+1)==original,"全像素雜湊不符");
                        }
                        Console.WriteLine("CAM {0}: original/capture/replay SHA-256 {1}",c+1,original);
                    }
                    File.WriteAllLines(Path.Combine(root,"large-stage-timing.txt"),new[]{first,second}.SelectMany(t=>new[]{t.Id+" "+CameraTiming.DescribeTray(t)}.Concat(t.Cameras.Select(c=>t.Id+" "+CameraTiming.Describe(c)))));
                    Check(new[]{first,second}.All(t=>t.Timing.Stages.All(v=>v.Active==0) && t.Timing.Stages[(int)Stage.Tiff].Finished==3 &&
                        t.Timing.Stages[(int)Stage.Acquisition].Milliseconds<t.Cameras.Sum(c=>Measure(t,c.Id,Stage.Acquisition).Milliseconds)),"三機整盤耗時去除同時工作");
                    watch.Restart();
                    station.Store.MakeSample(first.Id,"三機全尺寸");
                    var frames=station.Store.CompareRuns(first.Id,first.Id,second.Id);
                    Check(frames.Count==120 && frames.All(f=>!f.Different && f.AStatus=="未檢測" && f.BStatus=="未檢測") &&
                        frames.Count(f=>f.Height==550)==117,"全尺寸標準樣本逐幅核對");
                    measure();
                    Console.WriteLine("PASS LARGE-STANDARD: 3 x 16384 x 20000 Gray8; 120 capture-only comparisons, 117 overlaps; sample creation and pixel verification {0:F1} s; process peak private {1:F1} MiB.",watch.Elapsed.TotalSeconds,peakPrivate/1048576.0);
                    Console.WriteLine("PASS LARGE: 3 x 16384 x 20000 Gray8; 120 frames per tray; all six output TIFF pixel hashes matched.");
                }
                finally {window.Close();}
            }
        }
        static void NoiseImages()
        {
            StartLargeApplication();
            var temporary=new DirectoryInfo(Path.Combine(root,"noise-work-"+Guid.NewGuid().ToString("N")));
            if(new DriveInfo(temporary.Root.FullName).AvailableFreeSpace<3L*1024*1024*1024)
                throw new IOException("低壓縮率實測需要至少 3 GiB 可用測試空間");
            temporary.Create();
            var dir=temporary.FullName;var paths=new string[3];
            Samples.CreateRecipes(dir,3);
            for(int c=0;c<3;c++)
            {
                paths[c]=Path.Combine(dir,"CAM"+(c+1)+".tif");WriteNoise(paths[c],c+1);
            }
            var station=new Station(new Archive(Path.Combine(dir,"archive")));
            var window=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false};
            window.Show();
            try
            {
                window.ChooseFiles=(filter,many)=>paths;Press(window,"ImagesButton");
                Pump(()=>Ui<TextBlock>(window,"SourceStatus").Text.Contains("3 支"),"三路低壓縮率輸入",LargeTimeout);
                Page(window,1);Ui<TextBox>(window,"FrameCount").Text="40";
                var t=CaptureLarge(window,station);
                using(var proc=Process.GetCurrentProcess())
                    Console.WriteLine("High-entropy WPF process peak working set: {0:F1} MiB",proc.PeakWorkingSet64/1048576.0);
                for(int c=0;c<3;c++)
                {
                    var hash=LargeHash(paths[c],c+1);
                    Check(LargeHash(station.Store.FileFor(t.Id,t.Cameras[c].Image),c+1)==hash,"雜訊原圖不符");
                    Console.WriteLine("Noise CAM {0}: {1}",c+1,hash);
                }
            }
            finally{window.Close();}
            if(temporary.Parent.FullName!=Path.GetFullPath(root))throw new InvalidOperationException("Unexpected scratch path");
            temporary.Delete(true);
            Console.WriteLine("PASS LARGE NOISE: three seeded high-entropy images imported, captured, saved and matched; scratch images released.");
        }
        static void WriteNoise(string path,int camera)
        {
            var r=new Raster(Samples.Width,Samples.Height,PixelFormats.Gray8);
            new Random(1000+camera).NextBytes(r.Bytes);
            for(int y=0;y<r.Height;y++)
            {
                int offset=y*r.Stride;r.Bytes[offset]=(byte)y;r.Bytes[offset+1]=(byte)(y>>8);r.Bytes[offset+2]=(byte)camera;
            }
            r.Save(path);
        }
        static Tray CaptureLarge(MainWindow window,Station station)
        {
            var prior=station.Current?.Id;var watch=Stopwatch.StartNew();
            Page(window,3);Press(window,"ReplayTrigger");
            Pump(()=>station.View(()=>station.Current!=null && station.Current.Id!=prior),"大圖觸發",LargeTimeout);
            Pump(()=>station.View(()=>station.Current.Closed),"120 幅送圖",LargeTimeout);
            double acquired=watch.Elapsed.TotalSeconds;
            Pump(()=>station.Unsaved.Length==0 || station.HasSaveFailure,"三機 TIFF 存檔",LargeTimeout);
            Check(!station.HasSaveFailure,station.LastEvent);
            var t=station.Store.Read(station.Current.Id);
            Check(!t.Incomplete && t.CaptureOnly && t.Cameras.Count==3 && t.Config.TotalLines==20000 && t.Slots.All(s=>s.State=="未檢測"),"盤結算");
            Console.WriteLine("{0} trigger through last frame {1:F2} s; through last save {2:F2} s; TIFF total {3:F1} MiB",
                prior==null?"Capture":"Replay",acquired,watch.Elapsed.TotalSeconds,t.Cameras.Sum(c=>new FileInfo(station.Store.FileFor(t.Id,c.Image)).Length)/1048576.0);
            return t;
        }
        static string LargeHash(string path,int camera,int markerOffset=0)
        {
            var raster=Raster.Load(path);
            Check(raster.Width==16384 && raster.Height==20000 && raster.Format==PixelFormats.Gray8,"TIFF 尺寸與格式");
            for(int y=0;y<raster.Height;y++)
            {
                int offset=y*raster.Stride+markerOffset;
                Check(raster.Bytes[offset]==(byte)y && raster.Bytes[offset+1]==(byte)(y>>8) && raster.Bytes[offset+2]==camera,"相機與行識別碼");
            }
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(raster.Bytes)).Replace("-","");
        }
    }
}
