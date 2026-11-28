using System;
using System.Diagnostics;
using System.Globalization;

namespace AoiStation
{
    public interface ISensorPollingRig
    {
        SensorPolling Polling {get;}
    }

    // One instance per DI connection. Timestamps are taken immediately after a successful ReadBit.
    public sealed class SensorPolling
    {
        readonly object gate=new object();
        SensorEdgeDetector detector;
        long first,last,interval,maximum,samples,edges;
        public bool Sample(bool active)=>Sample(active,Stopwatch.GetTimestamp());
        internal bool Sample(bool active,long tick)
        {
            lock(gate)
            {
                bool edge=false;
                if(samples==0){first=tick;detector=new SensorEdgeDetector(active);}
                else
                {
                    interval=tick-last;maximum=Math.Max(maximum,interval);
                    edge=detector.Sample(active);
                    if(edge)edges++;
                }
                last=tick;samples++;return edge;
            }
        }
        static string Ms(double ticks)=>(ticks*1000/Stopwatch.Frequency).ToString("0.###",CultureInfo.InvariantCulture)+" ms";
        public string Describe()
        {
            lock(gate)
            {
                string summary="Sensor DI 輪詢　成功讀取 "+samples+" 次　有效邊緣 "+edges+" 次";
                if(samples<2)return summary+"　等待兩次讀值";
                return summary+"　最近間隔 "+Ms(interval)+"　平均 "+Ms((double)(last-first)/(samples-1))+
                    "　最長 "+Ms(maximum)+"　距上次讀值 "+Ms(Math.Max(0,Stopwatch.GetTimestamp()-last));
            }
        }
    }
}
