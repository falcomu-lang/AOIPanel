using System;
using System.Collections.Generic;
using System.Linq;

namespace AoiStation
{
    public sealed partial class DeviceTransport
    {
        sealed class Observation
        {
            internal long Time,Sequence;
            internal string Message;
            public override string ToString()=>Time.ToString("+0;-0;0")+" ms　"+Message;
        }
        readonly Queue<Observation> signals=new Queue<Observation>(),wheelSamples=new Queue<Observation>();
        readonly Observation[] lastLines=new Observation[3];
        long clockZero,sequence,cycle,edgeCount,sampledEdges;
        int? sampledEncoder;
        int? latestCompare;
        string encoderAt,compareAt;
        string WheelSample(bool simulated)
        {
            if(!encoderClock)return null;
            return (simulated?"模擬暫存器":"開盤前最近硬體讀回")+"　Encoder "+(encoderAt==null?"未取樣":sampledEncoder+" @ "+encoderAt)+
                "　Compare "+(compareAt==null?"未取樣":latestCompare+" @ "+compareAt);
        }
        public int Compare()
        {
            int value=rig.Compare();
            lock(gate){latestCompare=value;compareAt=DateTimeOffset.Now.ToString("HH:mm:ss.fff zzz");}
            return value;
        }
        string sessionStart;
        Observation At(long now,string message)=>new Observation{Time=now-clockZero,Sequence=++sequence,Message=message};
        static void Keep(Queue<Observation> queue,Observation entry,int limit)
        {
            queue.Enqueue(entry);if(queue.Count>limit)queue.Dequeue();
        }
        void Signal(long now,string message)=>Keep(signals,At(now,message),128);
        string CycleLabel=>"觸發組 "+cycle+"　";
        void ObserveEdge(int camera,long now)
        {
            if(!active.Any(id=>edges[id-1]))cycle++;
            edgeCount++;
            Signal(now,CycleLabel+"CAM "+camera+" 收到盤觸發");
        }
        void ObserveRows(int camera,int offset,int count,long now)
        {
            if(offset==0)Signal(now,CycleLabel+"CAM "+camera+" 首筆影像　行 0–"+(count-1));
            int i=camera-1;
            lastLines[i]=At(now,CycleLabel+"CAM "+camera+" 最後有效行 "+(received[i]-1)+"（盤內）");
            if(received[i]==height)CommitLine(i);
        }
        void CommitLine(int i)
        {
            if(lastLines[i]==null)return;
            Keep(signals,lastLines[i],128);lastLines[i]=null;
        }
        internal void IdentifyTray(string trayId)
        {
            lock(gate)Signal(Milliseconds(),CycleLabel+"受理盤 "+trayId);
        }
        internal string DiagnosticText()
        {
            Observation[] events;string header;
            lock(gate)
            {
                events=signals.Concat(wheelSamples).Concat(lastLines.Where(v=>v!=null)).ToArray();
                header="取像工作階段 "+sessionStart+"　｜　"+(encoderClock?"共用米輪計數取樣":"固定行頻")+"　｜　最近事件（盤內行號從 0 起）";
            }
            var polling=profile.TrayStart.Mode==TrayStartMode.SensorDI?(rig as ISensorPollingRig)?.Polling:null;
            return header+(polling==null?"":"\n"+polling.Describe())+"\n"+string.Join("\n",events.OrderBy(e=>e.Time).ThenBy(e=>e.Sequence));
        }
        public int Encoder()
        {
            // Camera callbacks must not wait for the hardware counter read.
            long before;
            lock(gate)before=edgeCount;
            int value=rig.Encoder();
            lock(gate)
            {
                if(running && encoderClock && value!=sampledEncoder)
                {
                    string observation=sampledEncoder.HasValue && before==edgeCount && before==sampledEdges && !active.Any(id=>edges[id-1])
                        ?"　計數變動，兩次取樣間未見盤觸發":"";
                    Keep(wheelSamples,At(Milliseconds(),"共用米輪計數 "+value+observation),32);
                }
                sampledEncoder=value;encoderAt=DateTimeOffset.Now.ToString("HH:mm:ss.fff zzz");sampledEdges=before;return value;
            }
        }
    }
}
