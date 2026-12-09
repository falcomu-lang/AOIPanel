using System.Collections.Generic;
using System.Linq;

namespace AoiStation
{
    // Keeps stable UI items for keyboard focus. Copy changing fields under the station lock,
    // then release the lock before layout, bitmap rendering, or disk access.
    internal class MonitorSnapshot
    {
        readonly Dictionary<Tray,Tray> displayed=new Dictionary<Tray,Tray>();
        public Tray Current,Previous;
        public Dictionary<int,Preview> Previews;
        public QueueStatus Queue;
        public string Event;public string[] Events;
        public string OpeningTray;
        public long OutstandingDisk;
        public bool Accepting;
        public bool Capture(Station station,Tray pinned,System.Action<string> trace)
        {
            return station.TryView(()=>
            {
                trace?.Invoke("snapshot-enter");
                Current=Mirror(station.Current);Previous=Mirror(station.Previous);
                foreach(var pair in displayed.ToArray())
                    if(pair.Value!=Current && pair.Value!=Previous)
                    {
                        if(pair.Value==pinned)Mirror(pair.Key);else displayed.Remove(pair.Key);
                    }
                Queue=station.Queues();Accepting=station.Accepting;OpeningTray=station.OpeningTray;
                OutstandingDisk=station.OutstandingDisk;
                if(Event!=station.LastEvent){Event=station.LastEvent;Events=station.RecentEvents;}
                Previews=new Dictionary<int,Preview>(station.CameraPreviews);
            });
        }
        Tray Mirror(Tray source)
        {
            if(source==null)return null;
            Tray t;if(!displayed.TryGetValue(source,out t))
            {
                t=new Tray {Id=source.Id,Config=source.Config,CaptureOnly=source.CaptureOnly,FrameOnly=source.FrameOnly,External=source.External,Started=source.Started,
                    Parent=source.Parent,Detector=source.Detector,Cameras=source.Cameras.Select(c=>new CameraRecord {Id=c.Id,Format=c.Format,Recipe=c.Recipe,Width=c.Width}).ToList(),
                    Slots=source.Slots.Select(s=>new Slot {Camera=s.Camera,Row=s.Row,Column=s.Column,Bounds=s.Bounds}).ToList()};
                displayed.Add(source,t);
            }
            t.Timing=source.Timing;t.Closed=source.Closed;t.Incomplete=source.Incomplete;t.SaveState=source.SaveState;
            for(int i=0;i<t.Cameras.Count;i++)
            {
                var c=t.Cameras[i];var from=source.Cameras[i];c.CompleteFrames=from.CompleteFrames;c.Timing=from.Timing;
                if(from.Inspections.Count>c.Inspections.Count)c.Inspections.AddRange(from.Inspections.GetRange(c.Inspections.Count,from.Inspections.Count-c.Inspections.Count));
                if(from.Unassigned.Count>c.Unassigned.Count)c.Unassigned.AddRange(from.Unassigned.GetRange(c.Unassigned.Count,from.Unassigned.Count-c.Unassigned.Count));
                if(from.Spans.Count>c.Spans.Count)c.Spans.AddRange(from.Spans.GetRange(c.Spans.Count,from.Spans.Count-c.Spans.Count));
            }
            for(int i=0;i<t.Slots.Count;i++)
            {
                var s=t.Slots[i];var from=source.Slots[i];s.State=from.State;s.Reason=from.Reason;s.ProductSeen=from.ProductSeen;
                if(from.Final){s.Defects=from.Defects;s.Issues=from.Issues;}
            }
            return t;
        }
    }
}
