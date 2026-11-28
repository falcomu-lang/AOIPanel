using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        class Stalled:IDetector
        {
            public string Version {get{return "lost-reply";}}
            public void ValidateRecipe(int camera,Recipe snapshot){}
            public Task<Reply> InspectAsync(Job j,CancellationToken cancel)
            {
                return new TaskCompletionSource<Reply>().Task;
            }
        }
        class Transport:ISaperaTransport
        {
            public event Action<TriggerBoundary[]> Triggered;
            public event Action<int,long,Raster> Lines;
            public event Action<int,long> Watermark;
            public string Clock;
            public void Arm(Layout cfg,InputCamera[] cameras){Check(cameras.All(c=>c.Archived.Hash!=null),"硬體未收到固定配方");}
            public void Start(string clock){Clock=clock;}
            public void Stop(){}
            public void Dispose(){}
            public void Edge(long y){Triggered(new[]{new TriggerBoundary{EndOld=y,StartNew=y,NewOrigin=y}});}
            public void Deliver(long y,Raster r){Lines(1,y,r);}
            public void Confirm(long y){Watermark(1,y);}
            public void Scan(Raster r)
            {
                Triggered(new[]{new TriggerBoundary{StartNew=1000,EndOld=1000,NewOrigin=1000}});
                Lines(1,1000+r.Height/2,r.Slice(r.Height/2,r.Height-r.Height/2));Lines(1,1000,r.Slice(0,r.Height/2));
                Watermark(1,1000+r.Height);
            }
        }
        static void Failures()
        {
            var inputs=SampleInputs(1,500);
            var cfg=new Layout{FrameHeight=250,Overlap=0,Frames=2,Rows=2,Columns=1,OnlyAbnormal=true};
            var dll=new Detector{Answer=j=>{
                var result=Empty(j);result.Regions.Add(RegionAt(j,"Head",0,j.RawStart,20,10));result.Regions.Add(RegionAt(j,"Tail",0,j.RawStart+220,20,10));return result;}};
            var station=new Station(new Archive(Fixture("Policy")),dll);
            var r=new ReplaySource(station,cfg,inputs,false,"正常盤");
            r.Step();Wait(()=>station.View(()=>station.Current.Slots[0].Final),"完整片應即時發布");Check(!station.Current.Closed,"提早結束");
            r.Step();Saved(station);var ok=station.Store.Read(r.Id);
            Check(ok.Slots.All(s=>s.State=="OK") && ok.Cameras[0].Image==null && ok.ImagePolicy.Contains("僅異常盤"),"正常盤保存策略");
            Check(Measure(ok,1,Stage.Tiff).Finished==0 && Measure(ok,1,Stage.DetectorCall).Finished==2,"正常盤略過 TIFF 與檢測次數");
            var acquire=new ReplaySource(station,cfg,inputs,true,"重試");
            string blocker=station.Store.FileFor(acquire.Id,"CAM1.tif.writing");Directory.CreateDirectory(blocker);
            acquire.Step();acquire.Step();Wait(()=>station.HasSaveFailure,"寫檔失敗被吞掉");
            Check(!station.Store.Search("").Any(t=>t.Id==acquire.Id) && station.Lookup(acquire.Id).SaveState.StartsWith("寫檔失敗"),"未寫完卻發布");
            Directory.Delete(blocker);station.Retry(acquire.Id);Saved(station);
            Check(station.Store.Read(acquire.Id).Cameras[0].Image!=null,"未重試成功");
            var retry=station.Store.Read(acquire.Id);
            Check(Measure(retry,1,Stage.WriterQueue).Finished==2 && Measure(retry,1,Stage.Tiff).Finished==2,"寫檔重試階段次數");
            foreach(string issue in new[]{"lost","wrong-key","unlocated","failed"})
            {
                IDetector mock=issue=="lost"?(IDetector)new Stalled():new Detector {Answer=j=>{
                    var reply=Empty(j);if(issue=="wrong-key")reply.Key="another-tray";if(issue=="unlocated")reply.Located=false;if(issue=="failed")reply.Error="受控錯誤";return reply;}};
                var s=new Station(new Archive(Fixture("Error-"+issue)),mock,new StationOptions{TimeoutMs=150});
                var run=new ReplaySource(s,cfg,inputs,false,"error");run.Step();run.Step();Saved(s);
                var failed=s.Store.Read(run.Id);
                if(issue=="lost")Check(failed.Cameras[0].Timing.DetectorTimeouts==1 && Measure(failed,1,Stage.DetectorCall).Finished==1 &&
                    Measure(failed,1,Stage.DetectorQueue).Finished==2 && failed.Cameras[0].Timing.Stages.All(v=>v.Active==0),"DLL 逾時與排程逾時混淆");
                Check(failed.Slots.All(t=>t.State=="檢測無效" && t.Reason!=null),"錯誤回傳成為產品判定");
            }
            var off=new Station(new Archive(Fixture("Transport")));var tr=new Transport();var hwCfg=Json.Copy(cfg);hwCfg.Clock="FixedRate";
            using(var session=new SaperaSession(off,tr,1,()=>new TriggerSettings {Layout=hwCfg,Cameras=inputs.Select(i=>i.Settings).ToArray(),CaptureOnly=true}))
            {session.Start();tr.Scan(inputs[0].Image);}
            Saved(off);var hw=off.Store.Read(off.Current.Id);
            Check(tr.Clock=="FixedRate" && hw.Cameras[0].LastValidLine==1499 && hw.Cameras[0].CompleteFrames==2,"取像介接器");
            Check(Raster.Load(off.Store.FileFor(hw.Id,hw.Cameras[0].Image)).Bytes.SequenceEqual(inputs[0].Image.Bytes),"回呼亂序拼圖");
            var pending=inputs[0].Settings;var prior=pending.RecipePath;
            using(var session=new SaperaSession(off,tr,1,()=>new TriggerSettings {Layout=hwCfg,Cameras=new[]{pending},CaptureOnly=true}))
            {
                session.Start();tr.Edge(2000);
                pending.RecipePath=Path.Combine(root,"missing.json");
                try{session.ArmNext();throw new Exception("裝備失敗的群組");}catch(InvalidDataException){}
                try{tr.Edge(2125);throw new Exception("未拒絕未備妥觸發");}catch(InvalidOperationException){}tr.Deliver(2000,inputs[0].Image);tr.Confirm(2500);
                pending.RecipePath=prior;
            }
            Saved(off);var interrupted=off.Store.Read(off.Current.Id);
            Check(interrupted.Incomplete && interrupted.Cameras[0].LastValidLine==2124,"遭拒觸發跨盤污染");
            off.SetAccepting(false);
            try{new ReplaySource(off,cfg,inputs,true,"paused");throw new Exception("停止接收失效");}catch(InvalidOperationException){}
            off.SetAccepting(true);
            try{new ReplaySource(off,cfg,inputs,false,"no DLL");throw new Exception("缺 DLL 仍檢測");}catch(InvalidOperationException){}
            Check(File.ReadAllText(Path.Combine(off.Store.Root,"events.jsonl")).Contains("no DLL"),"漏記觸發事件");
            Console.WriteLine("PASS FAILURES: early publication, normal-image policy, write failure and retry, lost/mismatched/failed/unlocated DLL replies, fixed-rate transport, stop and DLL interlocks.");
        }
        static void ImageFormats()
        {
            string dir=Fixture("Formats");
            foreach(var format in new[]{PixelFormats.Gray8,PixelFormats.Gray16,PixelFormats.Rgb24,PixelFormats.Bgr24,PixelFormats.Bgra32,PixelFormats.Rgb48,PixelFormats.Rgba64})
            {
                var src=new Raster(17,33,format);
                for(int i=0;i<src.Bytes.Length;i++)src.Bytes[i]=(byte)((i*123+7)%251);
                var path=Path.Combine(dir,format+".tif");src.Save(path);var loaded=Raster.Load(path,format.ToString());
                Check(loaded.Format==format && loaded.Bytes.SequenceEqual(src.Bytes),"TIFF 像素格式往返 "+format+" → "+loaded.Format);
            }
            Console.WriteLine("PASS FORMATS: odd-width Gray8/Gray16/Rgb24/Bgr24/Bgra32/Rgb48/Rgba64 TIFF pixel round trips.");
        }
    }
}
