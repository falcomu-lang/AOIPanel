using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;

namespace AoiStation
{
    internal class HistoryRow
    {
        public string Id,External,Parent,Label;
        public override string ToString()=>Label+"　"+Id;
        public bool HasFrames;
        internal static bool Matches(string id,string external,string query) =>
            string.IsNullOrEmpty(query) || id.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 ||
            (external??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
    }
    public partial class Archive
    {
        public readonly string Root;
        readonly object eventLock=new object();
        public Archive(string root)
        {
            Root=Path.GetFullPath(root);Directory.CreateDirectory(Root);
            if(Directory.Exists(PendingFolder))ScheduleEventRetry();
        }
        public string FileFor(string id,string name)
        {
            if(string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id) || new[]{id,name}.Any(p=>p=="." || p==".." || Path.GetFileName(p)!=p || p.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
                throw new InvalidDataException("紀錄路徑無效");
            return Path.Combine(Root,id,name);
        }
        readonly Dictionary<string,Tuple<long,long,HistoryRow>> index=new Dictionary<string,Tuple<long,long,HistoryRow>>();
        public Tray Read(string id)
        {
            var t=Json.Load<Tray>(FileFor(id,"tray.json"));
            if(t==null || t.Id!=id)throw new InvalidDataException("流水號不符");
            if(t.Config==null || t.Cameras==null || t.Cameras.Count<1 || t.Cameras.Count>3 || t.Slots==null ||
                t.Config.Cameras?.Any(p=>p==null)==true ||
                t.Cameras.Any(c=>c==null || c.Recipe?.Parameters==null || c.Recipe.Hash?.Length!=64 || c.Recipe.Original==null ||
                    c.Spans==null || c.Spans.Any(span=>span==null) || c.Inspections==null || c.Unassigned==null ||
                    c.Unassigned.Any(o=>o?.Source?.LocalBounds==null || o.Camera!=c.Id || o.Bounds==null || !o.Bounds.Inside(c.Width,t.Config.TotalLines)) ||
                    c.Inspections.Any(f=>f?.Outcome?.Defects==null || f.Outcome.Defects.Any(InvalidBox))) ||
                t.Slots.Any(s=>s?.Bounds==null || s.Defects==null || s.Defects.Any(InvalidBox)))
                throw new InvalidDataException("盤紀錄欄位不完整");
            foreach(var c in t.Cameras)c.Recipe.GetCameraPlan()?.Validate();
            return t;
        }
        static bool InvalidBox(Defect d) => d?.Bounds==null || d.Frames==null || d.AmbiguousObservations?.Any(o=>o?.Bounds==null)==true ||
            d.Sources?.Any(s=>s?.LocalBounds==null || string.IsNullOrEmpty(s.JobKey) || s.Frame<1 || s.Height<1)==true;
        HistoryRow ReadRow(string id,FileInfo manifest)
        {
            lock(index)
                if(index.TryGetValue(id,out var old) && old.Item1==manifest.Length && old.Item2==manifest.LastWriteTimeUtc.Ticks)
                    return old.Item3;
            var tray=Read(id);
            var row=new HistoryRow{Id=id,External=tray.External,Parent=tray.Parent,HasFrames=tray.FrameOnly && !tray.CaptureOnly,Label=(tray.CaptureOnly?"僅取像":tray.External)+" "+tray.Config.MasterName+" "+string.Join("／",tray.Cameras.Select(c=>c.Recipe.Version))};
            lock(index)index[id]=Tuple.Create(manifest.Length,manifest.LastWriteTimeUtc.Ticks,row);
            return row;
        }
        IEnumerable<T> Scan<T>(Func<string,FileInfo,T> read,Action<string,string> issue)
        {
            foreach(var d in Directory.GetDirectories(Root).OrderByDescending(Path.GetFileName))
            {
                string id=Path.GetFileName(d);
                if(id==RecipePackages.CacheFolder || id==PendingEvents)continue;
                T result;
                try
                {
                    var file=new FileInfo(FileFor(id,"tray.json"));
                    if(!file.Exists){if(!File.Exists(FileFor(id,"accepted.json")))issue?.Invoke(id,"尚無完成紀錄");continue;}
                    result=read(id,file);
                }
                catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                    ex is InvalidOperationException || ex is InvalidDataException || ex is FormatException || ex is OverflowException)
                {issue?.Invoke(id,ex.GetBaseException().Message);continue;}
                yield return result;
            }
        }
        internal IEnumerable<HistoryRow> Rows(string query,Action<string,string> issue) =>
            Scan(ReadRow,issue).Where(t=>HistoryRow.Matches(t.Id,t.External,query));
        public IEnumerable<Tray> Search(string query,Action<string,string> issue=null) =>
            Scan((id,file)=>Read(id),issue).Where(t=>HistoryRow.Matches(t.Id,t.External,query));
        public void Event(string tray,string message)
        {
            lock(eventLock)using(var log=OpenEvents())
            {
                PositionForAppend(log);
                var bytes=System.Text.Encoding.UTF8.GetBytes(Json.Write(new {at=DateTimeOffset.Now.ToString("o"),tray,message})+"\n");
                log.Write(bytes,0,bytes.Length);
            }
        }
        internal Action<int> BeforeTiffWrite;
        internal void Save(Run run,Action<long> checkOutputs,Action<long> outputWritten)
        {
            var t=Json.Copy(run.Tray);
            string dir=Path.Combine(Root,t.Id);
            Directory.CreateDirectory(dir);
            var quantities=t.Counts=ProductCounts.For(t);
            bool images=quantities.Missing>0 || quantities.Unexpected>0 || t.CaptureOnly || !t.Config.OnlyAbnormal || t.Cameras.Any(c=>c.Inspections.Any(f=>f.Verdict=="NG")) ||
                t.Cameras.Any(c=>c.InspectionSchedule.Any(f=>!string.IsNullOrEmpty(f.Error))) ||
                t.Incomplete || t.Cameras.Any(c=>c.Unassigned.Count>0) || t.Slots.Any(s=>s.State=="NG" || s.State=="缺片" || s.State=="檢測無效");
            t.ImagePolicy=images?"已保存原圖":"僅異常盤：本盤正常，未保存原圖";
            t.RequiresImageFingerprint=true;
            long outputBytes=0;
            foreach(var ch in run.Channels)
            {
                if(images)outputBytes=checked(outputBytes+Station.TiffBudget(ch.Canvas.Stride,ch.Canvas.Height));
                foreach(var defect in t.Slots.Where(s=>s.Camera==ch.Record.Id).SelectMany(s=>s.Defects))
                    outputBytes=checked(outputBytes+Station.TiffBudget((long)defect.Bounds.W*(ch.Canvas.Format.BitsPerPixel/8),defect.Bounds.H));
            }
            checkOutputs(outputBytes);
            foreach(var c in t.Cameras)
            {
                c.Counts=ProductCounts.For(t,c.Id);
                var chan=run.Channels.Single(ch=>ch.Record.Id==c.Id);
                chan.WriterWait.Dispose();
                var b=chan.Canvas.Bitmap();
                if(images || t.Parent!=null)c.PixelSha256=PixelHash(chan.Canvas);
                var defectSlots=t.Slots.Where(s=>s.Camera==c.Id && s.Defects.Count>0).ToArray();
                using(images || defectSlots.Length>0?chan.Record.Clock.Begin(Stage.Tiff):null)
                {
                    if(images)
                    {
                        BeforeTiffWrite?.Invoke(c.Id);
                        c.Image="CAM"+c.Id+".tif"; SaveTiff(b,FileFor(t.Id,c.Image));
                        outputWritten(Station.TiffBudget(chan.Canvas.Stride,chan.Canvas.Height));
                    }
                    foreach(var slot in defectSlots)
                        for(int i=0;i<slot.Defects.Count;i++)
                        {
                            var d=slot.Defects[i]; var q=d.Bounds;
                            d.Crop=string.Format("R{0}C{1}-{2}.tif",slot.Row,slot.Column,i+1);
                            SaveTiff(new CroppedBitmap(b,new Int32Rect(q.X,q.Y,q.W,q.H)),FileFor(t.Id,d.Crop));
                            outputWritten(Station.TiffBudget((long)q.W*(chan.Canvas.Format.BitsPerPixel/8),q.H));
                        }
                }
                c.Timing=chan.Record.Timing;
            }
            t.Timing=run.Tray.Timing;t.SaveState="已保存";
            run.Tray.BurstRecorder?.FinishCheckpoints();
            t.Burst=run.Tray.Burst;
            // Publish manifest last. Partial output never appears as a completed tray.
            PreparePublish(t);
            CleanupJournal(t.Id);run.Owner.Dispose();
        }
    }
}
