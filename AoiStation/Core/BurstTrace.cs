using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AoiStation
{
    public sealed class BurstCameraTrace
    {
        public int Camera {get;set;}
        public double? SnapCallMs {get;set;}
        public double? SnapReturnMs {get;set;}
        public double? FirstFrameMs {get;set;}
        public double? LastFrameMs {get;set;}
        public long? FirstCompare {get;set;}
        public long? LastCompare {get;set;}
        public string SnapError {get;set;}
        public double? CameraTriggerMs {get;set;}
        internal BurstCameraTrace Copy()=>(BurstCameraTrace)MemberwiseClone();
    }

    public sealed class BurstTrace
    {
        public string Source {get;set;}
        public string EdgeTime {get;set;}
        public bool Simulated {get;set;}
        public bool SharedFrame {get;set;}
        public string WheelSample {get;set;}
        public string DiSample {get;set;}
        public int TargetFrames {get;set;}
        public double? AcceptedMs {get;set;}
        public string WheelAction {get;set;}
        public string Failure {get;set;}
        public string StopOutcome {get;set;}
        public double? WheelReturnMs {get;set;}
        public BurstCameraTrace[] Cameras {get;set;}

        internal BurstTrace Copy()
        {
            var copy=(BurstTrace)MemberwiseClone();copy.Cameras=Cameras.Select(c=>c.Copy()).ToArray();return copy;
        }
        static string Ms(double? value)=>value.HasValue?value.Value.ToString("+0.000;-0.000;0.000")+" ms":"未觀測";
        public string Describe()=>Describe(false);
        internal string Describe(bool interrupted)
        {
            var text=new StringBuilder();
            text.AppendLine(Source+"　主機收到開盤訊號 "+EdgeTime);
            string wheel=interrupted && WheelAction=="未寫入 Compare／Encoder"?"尚無 Compare／Encoder 寫入紀錄":WheelAction;
            text.AppendLine("相對開盤訊號　受理 "+Ms(AcceptedMs)+"　"+wheel+
                (WheelReturnMs.HasValue?"　"+Ms(WheelReturnMs):""));
            if(WheelSample!=null)text.AppendLine(WheelSample);
            if(DiSample!=null)text.AppendLine(DiSample);
            if(Failure!=null)text.AppendLine("取像異常　"+Failure);
            if(StopOutcome!=null)text.AppendLine("故障停機　"+StopOutcome);
            foreach(var c in Cameras)
            {
                string start=SharedFrame?"盤觸發通知 "+Ms(c.CameraTriggerMs):
                    "Snap 呼叫 "+Ms(c.SnapCallMs)+"　返回 "+Ms(c.SnapReturnMs);
                string first=SharedFrame?"整盤影格首批交付":"首幅回呼";
                string last=SharedFrame?"整盤影格末批交付":"末幅回呼（第 "+TargetFrames+" 幅）";
                text.AppendLine("CAM "+c.Camera+"　"+start+
                    (c.SnapError==null?"":"　失敗 "+c.SnapError)+"　"+first+" "+Ms(c.FirstFrameMs)+
                    "　"+last+" "+Ms(c.LastFrameMs));
                if(Simulated)text.AppendLine("　模擬 Compare 首行 #"+(c.FirstCompare?.ToString()??"—")+"　末行 #"+(c.LastCompare?.ToString()??"—"));
            }
            if(Simulated && Cameras.Length>1 && Cameras.All(c=>c.FirstCompare.HasValue))
            {
                var first=Cameras.OrderBy(c=>c.FirstCompare.Value).First();
                var delta=Cameras.Max(c=>c.FirstCompare.Value)-first.FirstCompare.Value;
                text.AppendLine(delta==0?"模擬首行一致（差 0 行）":"模擬首行錯位　"+string.Join("、",Cameras.Where(c=>c.FirstCompare>first.FirstCompare)
                    .Select(c=>"CAM "+c.Camera+" 比 CAM "+first.Camera+" 晚 "+(c.FirstCompare-first.FirstCompare)+" 行")));
            }
            return text.Append("實體首行同步待上機確認").ToString();
        }
    }

    // One recorder per accepted edge. SDK callbacks retain only their own tray's recorder.
    internal sealed class BurstRecorder
    {
        readonly object gate=new object();
        readonly long zero;
        readonly BurstTrace trace;
        internal BurstRecorder(string source,bool simulated,int frames,int[] active,string wheelSample,long edgeTick,DateTimeOffset edgeTime,bool shared=false,string diSample=null)
        {
            zero=edgeTick;
            trace=new BurstTrace{Source=source,EdgeTime=edgeTime.ToString("o"),Simulated=simulated,
                TargetFrames=frames,WheelAction="未寫入 Compare／Encoder",WheelSample=wheelSample,SharedFrame=shared,DiSample=diSample,
                Cameras=active.Select(id=>new BurstCameraTrace{Camera=id}).ToArray()};
        }
        double Relative(long tick)=>(tick-zero)*1000.0/Stopwatch.Frequency;
        double Elapsed()=>Relative(Stopwatch.GetTimestamp());
        internal BurstTrace Snapshot(){lock(gate)return trace.Copy();}
        internal void SharedObservation(int camera,long? trigger,long? first,long? last)
        {
            lock(gate)
            {
                var c=trace.Cameras.Single(row=>row.Camera==camera);
                if(trigger.HasValue)c.CameraTriggerMs=Relative(trigger.Value);
                if(first.HasValue)c.FirstFrameMs=Relative(first.Value);
                if(last.HasValue)c.LastFrameMs=Relative(last.Value);
                Changed();
            }
        }
        Action<BurstTrace> save;
        Action<string> reportError;
        Task writer;
        bool dirty,finished;
        internal void StartCheckpoints(Action<BurstTrace> write,Action<string> error)
        {
            lock(gate){save=write;reportError=error;trace.AcceptedMs=Elapsed();Changed();}
        }
        // Latest cumulative snapshot wins. No disk access between camera Snap calls.
        void Changed()
        {
            if(save==null || finished)return;
            dirty=true;
            if(writer==null)writer=Task.Run(WriteChanges);
        }
        void WriteChanges()
        {
            while(true)
            {
                BurstTrace snapshot;Action<BurstTrace> write;
                lock(gate)
                {
                    if(!dirty){writer=null;return;}
                    dirty=false;snapshot=trace.Copy();write=save;
                }
                try{write(snapshot);}
                catch(Exception ex){reportError("開盤時序暫存失敗　"+ex.Message);}
            }
        }
        internal void FinishCheckpoints()
        {
            Task pending;
            lock(gate){finished=true;pending=writer;}
            pending?.GetAwaiter().GetResult();
            lock(gate){save=null;}
        }
        internal void Failed(string reason){lock(gate){trace.Failure=reason;Changed();}}
        internal void Stopped(string outcome){lock(gate){trace.StopOutcome=outcome;Changed();}}
        internal void Wheel(string description,bool returned)
        {
            lock(gate){trace.WheelAction=description;if(returned)trace.WheelReturnMs=Elapsed();Changed();}
        }
        internal void Snap(int camera,Action submit)
        {
            var c=trace.Cameras.Single(row=>row.Camera==camera);
            lock(gate){c.SnapCallMs=Elapsed();Changed();}
            try{submit();}
            catch(Exception ex){lock(gate)c.SnapError=ex.GetBaseException().Message;throw;}
            finally{lock(gate){c.SnapReturnMs=Elapsed();Changed();}}
        }
        internal void Frame(int camera,int frame,long? firstPulse,long? lastPulse)
        {
            if(frame!=1 && frame!=trace.TargetFrames)return;
            lock(gate)
            {
                if(trace.Failure!=null || trace.StopOutcome!=null)return;
                var c=trace.Cameras.Single(row=>row.Camera==camera);
                double time=Elapsed();
                if(frame==1){c.FirstFrameMs=time;if(trace.Simulated)c.FirstCompare=firstPulse;}
                if(frame==trace.TargetFrames){c.LastFrameMs=time;if(trace.Simulated)c.LastCompare=lastPulse;}
                Changed();
            }
        }
    }
}
