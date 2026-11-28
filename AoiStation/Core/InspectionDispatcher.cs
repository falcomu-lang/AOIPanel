using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AoiStation
{
    // FIFO within a tray/camera. When trays overlap, give the least recently served
    // eligible tray/camera the next permit. A permit outlives an uncancelled native call.
    internal sealed class InspectionDispatcher
    {
        sealed class Waiter
        {
            internal readonly TaskCompletionSource<bool> Grant=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly Stopwatch Age=Stopwatch.StartNew();
            internal int TimeoutMs;
            internal Timer Timer;
        }
        sealed class Lane
        {
            internal string Tray;
            internal int Camera,Active;
            internal long LastTurn;
            internal readonly List<Waiter> Queue=new List<Waiter>();
        }
        readonly object gate=new object();
        readonly List<Lane> lanes=new List<Lane>();
        readonly int[] running=new int[4]; // Physical camera IDs 1..3.
        readonly int perCamera,totalLimit;
        int active;
        long turn;

        internal InspectionDispatcher(int perCamera,int totalLimit)
        {
            this.perCamera=perCamera;this.totalLimit=totalLimit;
        }
        internal Task<bool> Acquire(string tray,int camera,int timeoutMs)
        {
            lock(gate)
            {
                var lane=lanes.SingleOrDefault(l=>l.Tray==tray && l.Camera==camera);
                if(lane==null){lane=new Lane{Tray=tray,Camera=camera};lanes.Add(lane);}
                var waiter=new Waiter{TimeoutMs=timeoutMs};
                lane.Queue.Add(waiter);
                Dispatch();
                if(!waiter.Grant.Task.IsCompleted)
                    waiter.Timer=new Timer(_=>{lock(gate)Expire(lane,waiter);},null,timeoutMs,Timeout.Infinite);
                return waiter.Grant.Task;
            }
        }
        internal void Release(string tray,int camera)
        {
            lock(gate)
            {
                var lane=lanes.Single(l=>l.Tray==tray && l.Camera==camera);
                lane.Active--;running[camera]--;active--;
                RemoveIfIdle(lane);
                Dispatch();
            }
        }
        void Dispatch()
        {
            while(active<totalLimit)
            {
                var next=lanes.Where(l=>l.Queue.Count>0 && running[l.Camera]<perCamera)
                    .OrderBy(l=>l.LastTurn).FirstOrDefault();
                if(next==null)return;
                var waiter=next.Queue[0];
                if(waiter.Age.ElapsedMilliseconds>=waiter.TimeoutMs){Expire(next,waiter);continue;}
                next.Queue.RemoveAt(0);waiter.Timer?.Dispose();
                next.LastTurn=++turn;next.Active++;running[next.Camera]++;active++;
                waiter.Grant.SetResult(true);
            }
        }
        void Expire(Lane lane,Waiter waiter)
        {
            if(!lane.Queue.Remove(waiter))return;
            waiter.Timer?.Dispose();
            waiter.Grant.SetResult(false);
            RemoveIfIdle(lane);
        }
        void RemoveIfIdle(Lane lane)
        {
            if(lane.Active==0 && lane.Queue.Count==0)lanes.Remove(lane);
        }
    }
}
