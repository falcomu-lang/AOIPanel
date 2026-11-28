using System;
using System.IO;
using System.Linq;
using System.Threading;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static string root;
        static void Check(bool ok,string text) {if(!ok)throw new Exception(text);}
        static void Wait(Func<bool> condition,string message,int ms=10000)
        {if(!SpinWait.SpinUntil(condition,ms))throw new TimeoutException(message);}
        static void Saved(Station s) {Wait(()=>s.Unsaved.Length==0 || s.HasSaveFailure,"存圖未完成");Check(!s.HasSaveFailure,s.LastEvent);}
        static void RoundTrip()
        {
            var paths=Samples.CreateSmall(Path.Combine(root,"samples"));
            for(int count=1;count<=3;count++)
            {
                var src=ReplayInput.Files(paths.Take(count).ToArray(),paths.Take(count).Select(p=>Path.ChangeExtension(p,"json")).ToArray());
                var station=new Station(new Archive(Path.Combine(root,"flow"+count)));
                var run=new ReplaySource(station,new Layout {OnlyAbnormal=true},src,true,"sample");
                for(int i=0;i<10;i++)
                {
                    run.Step();
                    foreach(var p in station.CameraPreviews.Values)
                    {
                        int y=i*500-(i==0?0:50);
                        Check(p.Job.SendStart==y && p.Job.Pixels.Bytes.SequenceEqual(src[p.Job.Camera-1].Image.Slice(y,i==0?500:550).Bytes),"重疊像素");
                    }
                }
                Saved(station);var record=station.Store.Read(run.Id);
                Check(record.Slots.All(s=>s.State=="未檢測"),"僅取像判定");
                var replay=ReplayInput.History(station.Store,record);
                for(int c=0;c<count;c++)Check(src[c].Image.Bytes.SequenceEqual(replay[c].Image.Bytes),"合圖逐像素");
                var second=new ReplaySource(station,record.Config,replay,true,"sample",run.Id);
                while(!second.Done)second.Step();Saved(station);
                Check(station.Store.Read(second.Id).Parent==run.Id,"另存回放關聯");
            }
            Console.WriteLine("PASS FLOW: 1/2/3 cameras; first 500, subsequent 550; every pixel of 6 composites and all submissions matched.");
        }
        [STAThread] static int Main(string[] args)
        {
            try
            {
                root=Path.GetFullPath(args.FirstOrDefault(a=>!a.StartsWith("--"))??Path.Combine("TestRuns",DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")));
                if(args.Any(a=>a.StartsWith("--power-"))){FieldPowerTest(args);return 0;}
                Directory.CreateDirectory(root);Console.WriteLine("Evidence "+root);
                var writer=args.FirstOrDefault(a=>a.StartsWith("--writer="));
                var timingWriter=args.FirstOrDefault(a=>a.StartsWith("--timing-writer="));
                if(timingWriter!=null){TimingWriter(timingWriter.Substring("--timing-writer=".Length));return 0;}
                if(args.Contains("--interrupted-timing")){StartLargeApplication();InterruptedTimingWindow();return 0;}
                if(args.Contains("--display")){StartLargeApplication();DisplayLayoutWindow();return 0;}
                if(args.Contains("--pages-1080")){StartLargeApplication();PageControls1080();return 0;}
                if(writer!=null){WriterChild(writer.Substring(9));return 0;}
                if(args.Contains("--reopen")){RestartAudit();return 0;}
                if(args.Contains("--soak")){StorageSoak();return 0;}
                if(args.Contains("--burst")){StartLargeApplication();BurstWindow();return 0;}
                if(args.Contains("--compare")){StartLargeApplication();ComparePulseWindow();return 0;}
                if(args.Contains("--burst-recovery")){StartLargeApplication();BurstRecoveryWindow();return 0;}
                if(args.Contains("--burst-large")){StartLargeApplication();BurstWindow(true);return 0;}
                if(args.Contains("--large-images")){LargeImages();return 0;}
                if(args.Contains("--make-dual-images")){WriteGridImages(root,2);return 0;}
                if(args.Contains("--make-triple-images")){WriteGridImages(root,3);return 0;}
                if(args.Contains("--single-full")){FullImageReplay("單機16384x20000",1);return 0;}
                if(args.Contains("--dual-full")){FullImageReplay("雙機16384x20000",2);return 0;}
                if(args.Contains("--triple-full")){FullImageReplay("三機16384x20000",3);return 0;}
                if(args.Contains("--grid-review")){GridReviewCases();return 0;}
                if(args.Contains("--large-tuning")){LargeTuning();return 0;}
                if(args.Contains("--large-equipment")){LargeEquipment();return 0;}
                if(args.Contains("--large-noise")){NoiseImages();return 0;}
                if(args.Contains("--schedule-full")){FullSizeSchedule();return 0;}
                if(args.Contains("--inspection-schedule"))
                {
                    Samples.CreateSmall(Path.Combine(root,"samples"));InspectionScheduling();StartLargeApplication();ScheduleWindow();return 0;
                }
                RoundTrip();InspectionScheduling();RetryInterruptedStep();TriggerDuringRowWrite();CrashCases();
                T01();T02();T03();T04();T05();Failures();ImageFormats();FrameResults();ReviewEvidence();MasterLogic();QuantityEvidenceGaps();OfflineRecovery();
                if(args.Contains("--windows"))WindowsFlow();
                return 0;
            }catch(Exception e)
            {
                for(var cause=e;cause!=null;cause=cause.InnerException)
                {Console.Error.WriteLine(cause.GetType().FullName);Console.Error.WriteLine(cause.Message);Console.Error.WriteLine(cause.StackTrace);}
                return 1;
            }
        }
    }
}
