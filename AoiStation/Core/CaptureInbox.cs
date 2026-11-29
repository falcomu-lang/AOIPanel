using System;
using System.Collections.Generic;
using System.Threading;

namespace AoiStation
{
    // The adapter sends private, immutable Raster copies. No SDK address enters the queue.
    public interface IOwnedCaptureStrips : ICaptureRig {}

    internal sealed class CaptureInbox : IDisposable
    {
        sealed class Entry
        {
            internal int Lane;
            internal long Bytes;
            internal Action Deliver;
        }

        readonly object gate=new object();
        readonly Queue<Entry> queue=new Queue<Entry>();
        readonly long[] byteLimits,used=new long[3];
        readonly int[] entryLimits,counts=new int[3];
        readonly Action<string> fault;
        readonly Thread worker;
        bool closed;

        internal CaptureInbox(long[] byteLimits,int[] entryLimits,Action<string> fault)
        {
            this.byteLimits=byteLimits;this.entryLimits=entryLimits;this.fault=fault;
            worker=new Thread(Drain){IsBackground=true,Name="AOI 取像交圖"};
            worker.Start();
        }

        internal bool Busy {get {lock(gate)return counts[0]+counts[1]+counts[2]>0;}}

        // Edges and strips share FIFO order. Reservations include the item in the writer.
        internal void Post(int camera,long bytes,string location,Action deliver)
        {
            int i=camera-1;
            lock(gate)
            {
                if(closed)return;
                if(counts[i]>=entryLimits[i] || bytes>byteLimits[i]-used[i])
                {
                    closed=true;
                    // Invalidate before waking the consumer. The rest of this session
                    // cannot establish a trusted row boundary after a lost notification.
                    var causes=new List<string>();
                    if(counts[i]>=entryLimits[i])causes.Add("[CaptureEntries] "+counts[i]+"/"+entryLimits[i]+"，本次 +1");
                    if(bytes>byteLimits[i]-used[i])causes.Add("[CaptureBytes] "+used[i]+"/"+byteLimits[i]+"，本次需要 "+bytes);
                    try{fault("CAM "+camera+" "+location+" 取像交接容量不足："+string.Join("；",causes));}
                    finally{Monitor.PulseAll(gate);}
                    return;
                }
                counts[i]++;used[i]+=bytes;
                queue.Enqueue(new Entry{Lane=i,Bytes=bytes,Deliver=deliver});
                Monitor.Pulse(gate);
            }
        }

        void Drain()
        {
            while(true)
            {
                Entry next;
                lock(gate)
                {
                    while(queue.Count==0 && !closed)Monitor.Wait(gate);
                    if(queue.Count==0)return;
                    next=queue.Dequeue();
                }
                try{next.Deliver();}
                catch(Exception ex){fault("CAM "+(next.Lane+1)+" 取像交圖失敗　"+ex.Message);}
                finally{lock(gate){counts[next.Lane]--;used[next.Lane]-=next.Bytes;}}
            }
        }

        public void Dispose()
        {
            lock(gate){closed=true;Monitor.PulseAll(gate);}
            if(Thread.CurrentThread!=worker)worker.Join();
        }
    }
}
