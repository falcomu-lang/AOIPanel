using System;
using System.Diagnostics;
using System.Linq;

namespace AoiStation
{
    public sealed class StageValue
    {
        public int Finished {get;set;}
        public int Active {get;set;}
        public double Milliseconds {get;set;}
        internal string Display() => Finished+Active==0?"—":(Milliseconds>0 && Milliseconds<1?"<1":Milliseconds.ToString("0"))+" ms"+
            (Active>0?"（進行中 "+Active+"）":"（"+Finished+" 次）");
    }
    public sealed class CameraTiming
    {
        public StageValue[] Stages {get;set;}
        public int DetectorTimeouts {get;set;}
        internal static string Backlog(Tray tray)
        {
            var stages=tray.Cameras.Select(c=>c.Timing?.Stages).Where(s=>s?.Length==5).ToArray();
            int jobs=stages.Sum(s=>s[(int)Stage.DetectorQueue].Active),writes=stages.Sum(s=>s[(int)Stage.WriterQueue].Active);
            return (jobs==0?"":"　檢測排隊 "+jobs+" 幅")+(writes==0?"":"　等待寫檔 "+writes+" 路");
        }
        internal static string Describe(CameraRecord c)=>Describe("CAM "+c.Id,c.Timing);
        internal static string DescribeTray(Tray tray)=>Describe("全盤（同段並行只計一次）",tray.Timing);
        static string Describe(string label,CameraTiming t)
        {
            if(t?.Stages?.Length!=5 || t.Stages.Any(v=>v==null))return label+"　無分段耗時紀錄";
            return label+"　"+string.Join("　",t.Stages.Select((v,i)=>CameraClock.Labels[i]+" "+v.Display()))+
                (t.DetectorTimeouts>0?"　DLL 逾時截斷 "+t.DetectorTimeouts+" 次":"");
        }
    }
    internal enum Stage { Acquisition, DetectorQueue, DetectorCall, WriterQueue, Tiff }
    internal sealed class CameraClock
    {
        internal static readonly string[] Labels={"收圖","等候檢測","呼叫 DLL","等候寫檔","TIFF 寫入"};
        sealed class Bucket
        {
            internal int Active,Finished;
            internal double Total,Starts;
        }
        readonly Bucket[] buckets=Enumerable.Range(0,5).Select(i=>new Bucket()).ToArray();
        readonly CameraClock trayClock;
        readonly object gate;
        internal CameraClock(CameraClock trayClock=null)
        {
            this.trayClock=trayClock;gate=trayClock?.gate??new object();
        }
        int timeouts;
        internal sealed class Span : IDisposable
        {
            readonly CameraClock owner;
            Stage stage;
            long started;
            bool ended;
            internal Span(CameraClock clock,Stage first)
            {
                owner=clock;lock(owner.gate)Start(first,Stopwatch.GetTimestamp());
            }
            void Start(Stage next,long now)
            {
                stage=next;started=now;
                var b=owner.buckets[(int)stage];b.Active++;b.Starts+=now;
                var all=owner.trayClock.buckets[(int)stage];
                if(all.Active++==0)all.Starts=now;
            }
            void Finish(long now)
            {
                var b=owner.buckets[(int)stage];b.Active--;b.Finished++;
                b.Starts-=started;b.Total+=now-started;
                var all=owner.trayClock.buckets[(int)stage];all.Finished++;
                if(--all.Active==0){all.Total+=now-all.Starts;all.Starts=0;}
            }
            internal void Move(Stage next)
            {
                lock(owner.gate)
                {
                    if(ended)return;
                    long now=Stopwatch.GetTimestamp();Finish(now);Start(next,now);
                }
            }
            internal void End(bool timedOut)
            {
                lock(owner.gate)
                {
                    if(ended)return;
                    if(timedOut && stage==Stage.DetectorCall){owner.timeouts++;owner.trayClock.timeouts++;}
                    Finish(Stopwatch.GetTimestamp());ended=true;
                }
            }
            public void Dispose()=>End(false);
        }
        internal Span Begin(Stage stage)=>new Span(this,stage);
        // Tray intervals use elapsed wall time while at least one lane is in the stage.
        // A camera instead adds the service time of each submitted job.
        double PendingTicks(Bucket b,long now)=>b.Active==0?0:trayClock==null?now-b.Starts:(double)b.Active*now-b.Starts;
        internal CameraTiming Snapshot()
        {
            lock(gate)
            {
                long now=Stopwatch.GetTimestamp();
                return new CameraTiming{DetectorTimeouts=timeouts,Stages=buckets.Select(b=>new StageValue{
                    Finished=b.Finished,Active=b.Active,Milliseconds=(b.Total+PendingTicks(b,now))*1000/Stopwatch.Frequency}).ToArray()};
            }
        }
    }
}
