using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AoiStation
{
    // Implement this on adapters that can create independent native inspection contexts.
    // InspectAsync must use the recipe snapshot on the submitted Job.
    public interface IDetectorWorkerFactory
    {
        IDetector CreateWorker();
    }

    public sealed class InspectionSpan
    {
        public int Camera,Frame,RawStart,RawEnd;
        public DateTime EnqueuedUtc;
        public DateTime? StartedUtc,FinishedUtc;
        public string Error;
        public override string ToString()
        {
            return string.Format("CAM {0} 幅 {1}　行 {2}–{3}　入列 {4:HH:mm:ss.fff}　開始 {5}　結束 {6}　{7}",
                Camera,Frame,RawStart,RawEnd-1,EnqueuedUtc.ToLocalTime(),Time(StartedUtc),Time(FinishedUtc),Error??"");
        }
        static string Time(DateTime? utc)=>utc?.ToLocalTime().ToString("HH:mm:ss.fff")??"—";
    }

    public sealed class CameraQueue
    {
        public int Camera,Running,Queued;
        public double WaitSeconds;
    }

    public partial class Station
    {
        readonly Stack<IDetector> idleWorkers=new Stack<IDetector>();
        readonly List<IDetector> workers=new List<IDetector>();
        readonly object factoryGate=new object();
        int EffectiveLimit(int requested)=>detector==null || detector is IDetectorWorkerFactory?requested:1;
        int StationLimit=>EffectiveLimit(Math.Min(options.MaxJobs,Math.Min(options.Parallelism,3*options.PerCameraParallelism)));
        int CameraLimit=>Math.Min(StationLimit,options.PerCameraParallelism);
        int DisplayLimit(CameraQueue[] queued)
        {
            var current=Current?.Cameras.Select(c=>c.Id)??Enumerable.Empty<int>();
            int cameras=current.Union(queued.Select(c=>c.Camera)).Count();
            return cameras==0?StationLimit:Math.Min(StationLimit,cameras*CameraLimit);
        }
        internal StationOptions ScheduleOptions {get {lock(gate)return Json.Copy(options);}}
        internal void ConfigureSchedule(int parallelism,int warning,string path)
        {
            lock(gate)
            {
                if(live.Count!=0 || waiting.Count!=0)throw new InvalidOperationException("請等本盤、待檢及存圖工作完成後再套用");
                if(parallelism<1 || parallelism>3 || parallelism>options.MaxJobs)
                    throw new InvalidDataException("每機上限須介於 1 和 "+Math.Min(3,options.MaxJobs)+" 幅之間");
                if(warning<1 || warning>options.MaxJobs)
                    throw new InvalidDataException("全站警示門檻須介於 1 和 "+options.MaxJobs+" 幅之間");
                if(parallelism!=EffectiveLimit(parallelism))throw new InvalidOperationException("此介接器只提供單一檢測實例，並行上限為 1");
                var next=Json.Copy(options);
                next.PerCameraParallelism=parallelism;next.Parallelism=3*parallelism;next.InspectWarning=warning;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    Json.Save(tmp,next);
                    if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
                }
                finally {if(File.Exists(tmp))File.Delete(tmp);}
                options.PerCameraParallelism=parallelism;options.Parallelism=next.Parallelism;options.InspectWarning=warning;
                dispatcher=new InspectionDispatcher(CameraLimit,StationLimit);
                lock(workers)
                {
                    while(idleWorkers.Count>StationLimit)
                    {
                        var retired=idleWorkers.Pop();workers.Remove(retired);
                        if(!ReferenceEquals(retired,detector))
                            try {(retired as IDisposable)?.Dispose();} catch(Exception ex){Log(null,"釋放檢測實例失敗 "+ex.Message);}
                    }
                }
            }
        }
        IDetector RentWorker()
        {
            lock(workers)
                if(idleWorkers.Count>0)return idleWorkers.Pop();
            var factory=detector as IDetectorWorkerFactory;
            IDetector worker;
            lock(factoryGate)worker=factory==null?detector:factory.CreateWorker();
            lock(workers)
            {
                if(worker==null || (factory!=null && ReferenceEquals(worker,detector)) ||
                    workers.Any(w=>ReferenceEquals(w,worker)) || (worker is IFrameDetector)!=(detector is IFrameDetector) ||
                    worker.Version!=detector.Version)
                    throw new InvalidOperationException("介接器未提供獨立且相容的檢測實例");
                workers.Add(worker);return worker;
            }
        }
        void ReturnWorker(IDetector worker,Job job)
        {
            if(worker!=null)lock(workers)idleWorkers.Push(worker);
            dispatcher.Release(job.TrayId,job.Camera);
        }
    }
}
