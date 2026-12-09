using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace AoiStation
{
    public partial class Archive
    {
        internal sealed class PendingWrite : IDisposable
        {
            readonly Archive archive;
            readonly Stopwatch time=Stopwatch.StartNew();
            internal readonly string Tray,Stage;
            internal readonly int? Camera;
            internal PendingWrite(Archive archive,string tray,int? camera,string stage)
            {this.archive=archive;Tray=tray;Camera=camera;Stage=stage;}
            internal TimeSpan Elapsed=>time.Elapsed;
            internal string Location=>"盤 "+Tray+"　"+(Camera.HasValue?"CAM "+Camera:"整盤")+"　"+Stage;
            public void Dispose(){lock(archive.writeGate)archive.activeWrites.Remove(this);}
        }

        // This lock protects diagnostic state only. A blocked write never owns it.
        readonly object writeGate=new object();
        readonly List<PendingWrite> activeWrites=new List<PendingWrite>();
        internal TimeSpan WriteAlertAfter {get;set;}=TimeSpan.FromSeconds(15);
        internal bool HasActiveWrite {get{lock(writeGate)return activeWrites.Count>0;}}
        internal PendingWrite[] StalledWrites()
        {lock(writeGate)return activeWrites.Where(write=>write.Elapsed>=WriteAlertAfter).ToArray();}
        internal PendingWrite TrackWrite(string tray,int? camera,string stage)
        {
            var write=new PendingWrite(this,tray,camera,stage);
            lock(writeGate)activeWrites.Add(write);
            return write;
        }
    }
}
