using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AoiStation
{
    public class StationOptions
    {
        public int InspectWarning=10, SaveWarning=2, MaxJobs=96,MaxResidentTrays=5;
        // Budget station-owned canvases, per-lane previews and queued inspection buffers.
        public long MaxBytes=3L*1024*1024*1024;
        public int AcquisitionIdleTimeoutMs;
        public long MinFreeDiskBytes;
        public int TimeoutMs=30000,Parallelism=9,PerCameraParallelism=3,ImageDelayMs,SaveDelayMs;
        public static StationOptions Load(string path)
        {
            string json=File.ReadAllText(path);
            var settings=Json.Read<StationOptions>(json);
            var fields=Json.Read<Dictionary<string,object>>(json);
            if(!fields.Keys.Any(k=>string.Equals(k,"PerCameraParallelism",StringComparison.OrdinalIgnoreCase)))
            {
                settings.PerCameraParallelism=Math.Min(3,settings.Parallelism);
                settings.Parallelism=3*settings.PerCameraParallelism;
            }
            return settings;
        }
        public void Validate()
        {
            if(MinFreeDiskBytes<0 || AcquisitionIdleTimeoutMs<0 || InspectWarning<1 || SaveWarning<1 || MaxJobs<1 || MaxResidentTrays<1 || MaxBytes<=0 || TimeoutMs<=0 ||
                Parallelism<1 || PerCameraParallelism<1 || PerCameraParallelism>3 || ImageDelayMs<0 || SaveDelayMs<0)throw new InvalidDataException("站台容量、逾時與排程設定無效");
        }
    }
    public class QueueStatus
    {
        public int Jobs,Saves,Running,Queued,Limit,CameraLimit,WarningAt,TimedOutRunning;
        public double OldestSeconds,QueueSeconds; public string Warning,Source;
        public CameraQueue[] Cameras;
    }
    public partial class Station : ILineConsumer
    {
        // Acquisition order includes the durable row write. Readers only need gate for
        // committed state. Always take acquisition before gate when both are needed.
        readonly object acquisition=new object();
        readonly object gate=new object();
        readonly Dictionary<string,Run> live=new Dictionary<string,Run>();
        readonly Dictionary<string,InspectionSpan> waiting=new Dictionary<string,InspectionSpan>();
        InspectionDispatcher dispatcher;
        readonly SemaphoreSlim writer=new SemaphoreSlim(1);
        readonly IDetector detector;
        readonly IResultSink sink;
        readonly StationOptions options;
        internal int AcquisitionIdleTimeoutMs => options.AcquisitionIdleTimeoutMs;
        public readonly Archive Store;
        public bool Accepting {get;private set;}=true;
        string masterSwitchError;
        internal string MasterSwitchError {get {lock(gate)return masterSwitchError;}}
        internal void SetMasterSwitchError(string reason)
        {
            lock(gate)
            {
                masterSwitchError=reason;
                if(reason!=null)Log(null,reason);
            }
        }
        public Tray Current {get;private set;} public Tray Previous {get;private set;}
        public Preview LastPreview {get;private set;}
        public readonly Dictionary<int,Preview> CameraPreviews=new Dictionary<int,Preview>();
        public string LastEvent {get;private set;}
        readonly Queue<string> recentEvents=new Queue<string>();
        public string[] RecentEvents {get {lock(gate)return recentEvents.Reverse().ToArray();}}
        public string DetectorVersion {get {return detector==null?null:detector.Version;} }
        public void ValidateDetectorRecipe(int camera,Recipe snapshot)
        {
            if(detector==null)throw new InvalidOperationException("正式 DLL 未載入");
            detector.ValidateRecipe(camera,snapshot.Copy());
        }
        public Station(Archive store, IDetector dll=null,StationOptions settings=null,IResultSink output=null)
        {
            Store=store; detector=dll; options=settings??new StationOptions(); sink=output;
            options.Validate();
            FreeDiskBytes=()=>ReadVolumeSpace(store.Root);
            dispatcher=new InspectionDispatcher(CameraLimit,StationLimit);
        }
        public T View<T>(Func<T> read) { lock(gate) return read(); }
        public void SetAccepting(bool value) {lock(gate) { Accepting=value; Log(null,value?"開始接收觸發":"停止接收觸發"); }}
        void Log(string id,string text)
        {
            LastEvent=(id==null?"":id+"　")+text;
            try { Store.Event(id,text); } catch(Exception e) {LastEvent+="；事件寫入失敗 "+e.Message;}
            recentEvents.Enqueue(DateTime.Now.ToString("HH:mm:ss")+"　"+LastEvent);
            if(recentEvents.Count>100)recentEvents.Dequeue();
        }
        public void Note(string id,string text) {lock(gate) Log(id,text);}
        public void Rejected(string external,string reason)
        {
            lock(gate)Log(NewId(),"收到共用觸發 "+external+"，遭阻擋："+reason);
        }
        static string NewId(){return DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N");}
        public void Boundary(string id,int camera,long? cut,long? first)
        {
            lock(gate)
            {
                Run r;if(!live.TryGetValue(id,out r) || r.Tray.Closed)return;
                var c=r.Channels.Single(channel=>channel.Record.Id==camera).Record;
                if(cut.HasValue)c.CutExclusive=cut;
                if(first.HasValue)c.FirstTrustedLine=first;
            }
        }
        long jobBytes;
        long AvailableBytes => options.MaxBytes-live.Values.Sum(r=>r.ReservedBytes)-jobBytes;
        internal Func<long> FreeDiskBytes;
        internal bool HasCapacity(long bytes)
        {
            lock(gate)return live.Count<options.MaxResidentTrays && waiting.Count<options.MaxJobs &&
                bytes<=AvailableBytes;
        }
        internal static long TrayBufferBytes(Layout layout,InputCamera[] inputs)
        {
            return inputs.Sum(i=>checked((long)i.Width*(i.Format.BitsPerPixel/8)*(layout.TotalLines+(long)layout.FrameHeight+Math.Min(layout.TotalLines,(long)layout.FrameHeight+layout.Overlap))));
        }
        internal List<Track> PrepareCamera(Layout layout,InputCamera input,int lane,int count,bool captureOnly,out Recipe recipe,bool pin=false)
        {
            int camera=layout.CameraId(lane);
            if(!captureOnly && detector is IFrameDetector && input.Format!=System.Windows.Media.PixelFormats.Gray8 && input.Format!=System.Windows.Media.PixelFormats.Bgr24)
                throw new InvalidDataException("逐幅原始影像須為 Gray8 或 Bgr24");
            if(layout.ActiveCameras()==null && input.Archived==null && input.AllowPreviewWithoutRecipe && !File.Exists(input.RecipePath))
            {
                if(!captureOnly)throw new FileNotFoundException("缺少檢測配方，請選擇配方",input.RecipePath);
                recipe=Recipe.WithoutDetector();
            }
            else recipe=input.Resolve(layout,lane);
            if(!captureOnly && recipe.IsCapturePlaceholder)throw new InvalidDataException("缺少檢測配方，原盤僅取像");
            if(pin)RecipePackages.Pin(recipe,Store.Root);
            if(!captureOnly)ValidateDetectorRecipe(camera,recipe);
            return Mapping.Build(layout,camera,count,input.Width,recipe);
        }
        internal static void ValidateCoverage(Layout config,IEnumerable<Slot> slots)
        {
            var positions=slots.Select(s=>new{s.Row,s.Column}).ToArray();
            if(positions.Length!=config.SlotCount() || positions.Distinct().Count()!=positions.Length)
                throw new InvalidDataException("整組 Recipe 未完整且唯一涵蓋盤面");
        }
        public string Trigger(Layout config,InputCamera[] inputs,bool captureOnly,string external="",string parent=null,bool sealPrevious=true)
            =>TriggerWithTrace(config,inputs,captureOnly,external,parent,sealPrevious,null);
        internal string TriggerWithTrace(Layout config,InputCamera[] inputs,bool captureOnly,string external,string parent,bool sealPrevious,BurstRecorder recorder)
        {
            lock(acquisition)
            lock(gate)
            {
                string id=NewId();
                try
                {
                    Store.Event(id,"收到共用觸發 "+external);
                    if(masterSwitchError!=null)throw new InvalidOperationException(masterSwitchError);
                    if(!Accepting) throw new InvalidOperationException("已停止接收觸發");
                    if(!captureOnly && detector==null) throw new InvalidOperationException("正式 DLL 未載入，請選僅取像");
                    config=config.ForInputs(inputs);
                    long bytes=TrayBufferBytes(config,inputs);
                    long disk=TrayDiskBytes(config,inputs);
                    var diskIssue=NextDisk(disk).Issue;if(diskIssue!=null)throw new InvalidOperationException(diskIssue);
                    if(!HasCapacity(bytes))
                    { capacityBlocked=true;blockedBytes=bytes;throw new InvalidOperationException("容量不足：待檢工作或原圖緩衝已達上限"); }
                    var t=new Tray {Clock=new CameraClock(),Id=id,Started=DateTimeOffset.Now.ToString("o"),Config=Json.Copy(config),External=external,Parent=parent,
                        CaptureOnly=captureOnly,FrameOnly=!captureOnly && detector is IFrameDetector,Detector=captureOnly?"未檢測":detector.Version};
                    var run=new Run {Tray=t,Channels=new Channel[inputs.Length],ReservedBytes=bytes};
                    for(int i=0;i<inputs.Length;i++)
                    {
                        var input=inputs[i];int camera=config.CameraId(i);
                        try
                        {
                            Recipe recipe;
                            var tracks=PrepareCamera(config,input,i,inputs.Length,captureOnly,out recipe,true);
                            var c=new CameraRecord {Clock=new CameraClock(t.Clock),Id=camera,InputPath=input.ImageSource,Width=input.Width,Format=input.Format.ToString(),TriggerLine=input.TriggerLine,Recipe=recipe};
                            t.Slots.AddRange(tracks.Select(a=>a.Slot)); t.Cameras.Add(c);
                            run.Channels[i]=new Channel {Record=c,Tracks=tracks,Canvas=new Raster(input.Width,config.TotalLines,input.Format)};
                        }
                        catch(Exception e) {throw new InvalidDataException("CAM "+camera+"："+e.Message,e);}
                    }
                    ValidateCoverage(config,t.Slots);
                    run.OutputBudget=MetadataBudget(config)+run.Channels.Sum(ch=>TiffBudget(ch.Canvas.Stride,ch.Canvas.Height));
                    // Pinning new recipe assets may have consumed space since the preliminary check.
                    diskIssue=NextDisk(disk).Issue;if(diskIssue!=null)throw new InvalidOperationException(diskIssue);
                    t.BurstRecorder=recorder;
                    run.Owner=Store.Accept(t);
                    recorder?.StartCheckpoints(trace=>Store.SaveBurstCheckpoint(id,trace),message=>Note(id,message));
                    if(sealPrevious && Current!=null && !Current.Closed) SealLocked(Current.Id,"提前換盤");
                    foreach(var ch in run.Channels)ch.Acquisition=ch.Record.Clock.Begin(Stage.Acquisition);
                    live.Add(id,run);capacityBlocked=false;Previous=Current; Current=t; LastPreview=null; CameraPreviews.Clear();
                    Log(id,"已固定整組配方並開始取像"); return id;
                }
                catch(Exception e) { Log(id,"觸發遭阻擋："+e.Message); throw; }
            }
        }
        bool capacityBlocked;
        long blockedBytes;
        bool inspectAlarm;
        string lastOtherWarning="";
        int Saves { get {return live.Values.Count(r=>r.Saving);} }
        string OtherWarning()
        {
            var reasons=new List<string>();
            if(Saves>=options.SaveWarning) reasons.Add("存圖積壓");
            if(capacityBlocked) reasons.Add("容量不足");
            return string.Join("、",reasons);
        }
        void Pressure()
        {
            if(capacityBlocked && live.Count<options.MaxResidentTrays && waiting.Count<options.MaxJobs && blockedBytes<=AvailableBytes)
            { capacityBlocked=false; Log(null,"接收容量恢復，重新核對下一次觸發"); }
            bool alarm=inspectAlarm?waiting.Count>(options.InspectWarning-1)/2:waiting.Count>=options.InspectWarning;
            if(inspectAlarm!=alarm)
            {
                inspectAlarm=alarm;
                Log(null,alarm?"待檢幅數積壓　未完成 "+waiting.Count+" 幅　"+Source():"檢測積壓恢復　未完成 "+waiting.Count+" 幅");
            }
            var w=OtherWarning(); if(w==lastOtherWarning) return;
            Log(null,w==""?"存圖或接收容量積壓恢復":w+"　"+Source()); lastOtherWarning=w;
        }
        string Source()
        {
            var oldest=waiting.Count==0?null:waiting.OrderBy(p=>p.Value.EnqueuedUtc).First().Key.Split('/');
            return (oldest==null?"":"最早 "+oldest[0]+" CAM "+oldest[1]+" 幅 "+oldest[2])+
                (Saves==0?"":"　待寫 "+string.Join("、",live.Values.Where(r=>r.Saving).Select(r=>r.Tray.Id)));
        }
        public QueueStatus Queues()
        {
            lock(gate)
            {
                var now=DateTime.UtcNow;
                var cameras=waiting.Values.GroupBy(v=>v.Camera).OrderBy(g=>g.Key).Select(g=>{
                    var queued=g.Where(v=>!v.StartedUtc.HasValue).ToArray();
                    return new CameraQueue {Camera=g.Key,Queued=queued.Length,Running=g.Count()-queued.Length,
                        WaitSeconds=queued.Length==0?0:Math.Max(0,(now-queued.Min(v=>v.EnqueuedUtc)).TotalSeconds)};
                }).ToArray();
                return new QueueStatus {Jobs=waiting.Count,Running=cameras.Sum(c=>c.Running),Queued=cameras.Sum(c=>c.Queued),
                    Cameras=cameras,CameraLimit=CameraLimit,Limit=DisplayLimit(cameras),WarningAt=options.InspectWarning,
                    TimedOutRunning=waiting.Values.Count(v=>v.FinishedUtc.HasValue),
                    Saves=Saves,Warning=string.Join("、",new[]{inspectAlarm?"待檢幅數積壓":"",OtherWarning()}.Where(w=>w.Length>0)),Source=Source(),
                    QueueSeconds=cameras.Select(c=>c.WaitSeconds).DefaultIfEmpty().Max(),
                    OldestSeconds=waiting.Count==0?0:Math.Max(0,(now-waiting.Values.Min(v=>v.EnqueuedUtc)).TotalSeconds)};
            }
        }
        public void Receive(string id,int camera,int start,Raster pixels)
        {
            ReceiveRows(id,camera,start,pixels,0,pixels.Height);
        }
        internal int ReceivedThrough(string id,int camera)
        {
            lock(gate)return live[id].Channels.Single(ch=>ch.Record.Id==camera).Cursor;
        }
        internal void ReceiveRows(string id,int camera,int start,Raster pixels,int firstRow,int count)
        {
            lock(acquisition)
            {
                Run run;
                Channel ch;
                lock(gate)
                {
                    if(!live.TryGetValue(id,out run) || run.Tray.Closed)throw new InvalidOperationException("盤已結束 "+id);
                    ch=run.Channels.Single(channel=>channel.Record.Id==camera);
                    if(count<1 || firstRow<0 || (long)firstRow+count>pixels.Height || start<ch.Cursor || start<0 ||
                        (long)start+count>run.Tray.Config.TotalLines || pixels.Width!=ch.Record.Width || pixels.Format!=ch.Canvas.Format)
                        throw new InvalidDataException("來幅亂序、重複、尺寸或行範圍錯誤："+id+"/CAM"+camera);
                }
                Store.RecordRows(id,camera,start,pixels,firstRow,count);
                lock(gate)CommitRows(run,ch,start,pixels,firstRow,count);
            }
        }
        void CommitRows(Run run,Channel ch,int start,Raster pixels,int firstRow,int count)
        {
            var cfg=run.Tray.Config;
            if(start+count==cfg.TotalLines)ch.Acquisition.Dispose();
            if(start>ch.Cursor) GapLocked(run,ch,start,"漏收");
            int offset=0;
            while(offset<count)
            {
                int y=start+offset,n=Math.Min(count-offset,cfg.FrameHeight-y%cfg.FrameHeight);
                ch.Canvas.Put(pixels,firstRow+offset,y,n);
                ch.Record.Spans.Add(new SpanRecord {Frame=y/cfg.FrameHeight+1,Start=y,Count=n});
                ch.Cursor=y+n;
                if(ch.Record.TriggerLine.HasValue) ch.Record.LastValidLine=ch.Record.TriggerLine+y+n-1;
                // Buffer fragments of one valid interval until frame boundary, gap, or end-of-tray.
                if(ch.LastValidEnd!=y || ch.LastSpanFrame!=y/cfg.FrameHeight) ch.LastValidStart=y;
                ch.LastValidEnd=ch.Cursor; ch.LastSpanFrame=y/cfg.FrameHeight;
                if(ch.Cursor%cfg.FrameHeight==0)
                {
                    if(ch.LastValidStart%cfg.FrameHeight==0) ch.Record.CompleteFrames++;
                    Flush(run,ch);
                }
                offset+=n;
            }
            Progress(run,ch);
        }
        void Flush(Run run,Channel ch)
        {
            if(ch.LastSpanFrame<0) return;
            int start=ch.LastValidStart, end=ch.LastValidEnd;
            var cfg=run.Tray.Config;
            int overlap=0;
            if(start>0 && start%cfg.FrameHeight==0)
            {
                int cursor=start;
                for(int i=ch.Record.Spans.Count-1;i>=0 && start-cursor<cfg.Overlap;i--)
                {
                    var rows=ch.Record.Spans[i]; if(rows.Start>=start) continue;
                    if(rows.Issue!=null || rows.Start+rows.Count!=cursor) break;
                    cursor=rows.Start;
                }
                overlap=Math.Min(cfg.Overlap,start-cursor);
            }
            int send=start-overlap;
            var job=new Job {TrayId=run.Tray.Id,Camera=ch.Record.Id,Frame=start/cfg.FrameHeight+1,RawStart=start,
                FrameStart=start-start%cfg.FrameHeight,SendStart=send,Overlap=overlap,Recipe=ch.Record.Recipe,Pixels=ch.Canvas.Slice(send,end-send)};
            ch.LastSpanFrame=-1;
            if(Current==run.Tray)
            {
                LastPreview=new Preview { Job=job };
                CameraPreviews[ch.Record.Id]=LastPreview;
            }
            var tracks=Relevant(ch,send,end);
            foreach(var t in tracks) if(!t.Slot.Final) t.Slot.State="檢測中";
            if(run.Tray.CaptureOnly && options.ImageDelayMs==0)return;
            var span=new InspectionSpan {Camera=job.Camera,Frame=job.Frame,RawStart=start,RawEnd=end,EnqueuedUtc=DateTime.UtcNow};
            if(!run.Tray.CaptureOnly)ch.Record.InspectionSchedule.Add(span);
            // Hold both the submission and the detector-owned copy, including after a timeout.
            long bufferBytes=job.Pixels.Bytes.LongLength*(run.Tray.CaptureOnly?1:2);
            if(waiting.Count>=options.MaxJobs || bufferBytes>AvailableBytes)
            {
                if(run.Tray.FrameOnly)ch.Record.Inspections.Add(FrameInspection.From(job,null,"待檢容量不足"));
                else if(!run.Tray.CaptureOnly) foreach(var t in tracks) t.Failure="待檢容量不足";
                span.Error="待檢容量不足";span.FinishedUtc=DateTime.UtcNow;
                Log(run.Tray.Id,"CAM "+ch.Record.Id+" 幅 "+job.Frame+" 待檢容量不足，原圖已保留 "+start+"–"+(end-1));
                return;
            }
            jobBytes+=bufferBytes;
            foreach(var t in tracks) t.Pending++;
            var timing=run.Tray.CaptureOnly?null:ch.Record.Clock.Begin(Stage.DetectorQueue);
            waiting.Add(job.Key,span); run.Pending++; Pressure();
            var permit=dispatcher.Acquire(job.TrayId,job.Camera,options.TimeoutMs);
            Task.Run(()=>Work(run,ch,job,tracks,bufferBytes,timing,permit,span));
        }
        static Track[] Relevant(Channel ch,int start,int end)
        {
            int m=ch.Record.Recipe.Parameters.RegistrationMargin;
            return ch.Tracks.Where(t=>(long)t.Slot.Bounds.Y-m<end && (long)t.Slot.Bounds.End+m>start).ToArray();
        }
        async Task Work(Run run,Channel ch,Job job,Track[] tracks,long bufferBytes,CameraClock.Span timing,Task<bool> permit,InspectionSpan span)
        {
            Reply result=null; string failure=null;
            bool release=false;
            IDetector worker=null;
            Task lateWork=null;
            CancellationTokenSource cancel=null;
            long retained=0;
            try
            {
                release=await permit.ConfigureAwait(false);
                if(!release)throw new TimeoutException("檢測排程逾時");
                lock(gate)span.StartedUtc=DateTime.UtcNow;
                if(options.ImageDelayMs>0) await Task.Delay(options.ImageDelayMs).ConfigureAwait(false);
                if(!run.Tray.CaptureOnly)
                {
                    cancel=new CancellationTokenSource();
                    using(var deadline=new CancellationTokenSource())
                    {
                        var input=new Job {TrayId=job.TrayId,Camera=job.Camera,Frame=job.Frame,FrameStart=job.FrameStart,RawStart=job.RawStart,SendStart=job.SendStart,
                            Overlap=job.Overlap,Recipe=job.Recipe.Copy(),Pixels=job.Pixels.Slice(0,job.Pixels.Height)};
                        var token=cancel.Token;
                        var work=Task.Run(async ()=>{
                            token.ThrowIfCancellationRequested();
                            timing.Move(Stage.DetectorCall);
                            try
                            {
                                worker=RentWorker();
                                token.ThrowIfCancellationRequested();
                                return await worker.InspectAsync(input,token).ConfigureAwait(false);
                            }
                            finally{timing.Dispose();}
                        });
                        if(await Task.WhenAny(work,Task.Delay(options.TimeoutMs,deadline.Token))!=work && !work.IsCompleted)
                        {
                            timing.End(true);
                            lateWork=Task.WhenAll(work,Task.Run(()=>cancel.Cancel()));
                            retained=bufferBytes;
                            throw new TimeoutException("檢測回傳逾時");
                        }
                        deadline.Cancel();
                        result=await work;
                        if(result==null || result.Key!=job.Key)throw new InvalidDataException(result==null?"無回傳":"識別不符");
                        if(!string.IsNullOrEmpty(result.Error))throw new InvalidDataException(result.Error);
                        if(!run.Tray.FrameOnly && !result.Located)throw new InvalidDataException("盤面定位失敗");
                    }
                }
            }
            catch(Exception e) {failure=e.Message;}
            finally {timing?.Dispose();if(lateWork==null)cancel?.Dispose();}
            lock(gate)
            {
                if(run.Tray.FrameOnly)
                {
                    var record=FrameInspection.From(job,result?.Outcome,failure);
                    ch.Record.Inspections.Add(record);
                    failure=record.Outcome.Error;
                }
                else if(result!=null && failure==null)
                {
                    try {Apply(ch,job,result,tracks);} catch(Exception e){failure=e.Message;}
                }
                if(!string.IsNullOrEmpty(failure)) Log(job.TrayId,job.Key+" "+failure);
                foreach(var t in tracks) {t.Pending--; if(!run.Tray.FrameOnly && failure!=null) t.Failure=failure;}
                jobBytes-=bufferBytes-retained;
                span.FinishedUtc=DateTime.UtcNow;span.Error=failure;
                if(lateWork==null)
                {
                    waiting.Remove(job.Key);
                    if(release)ReturnWorker(worker,job);
                }
                else
                {
                    // A timed-out native call still owns its pixels and exclusive worker.
                    _=lateWork.ContinueWith(done=>{
                        var observed=done.Exception;
                        cancel.Dispose();
                        lock(gate){waiting.Remove(job.Key);jobBytes-=retained;ReturnWorker(worker,job);Pressure();}
                    },TaskScheduler.Default);
                }
                run.Pending--; Progress(run,ch); TrySave(run); Pressure();
            }
        }
        static void Apply(Channel ch,Job job,Reply r,Track[] tracks)
        {
            int margin=ch.Record.Recipe.Parameters.RegistrationMargin;
            if(Math.Abs((long)r.OffsetY)>margin) throw new InvalidDataException("定位偏移超過 Recipe 容差");
            var mapped=new List<KeyValuePair<Track,Region>>();
            var mode=job.CameraPlan?.Mode;
            foreach(var region in r.Regions)
            {
                if(region.Bounds==null || !region.Bounds.Inside(job.Pixels.Width,job.Pixels.Height) ||
                    !(mode=="全幅" ? region.Stage=="Full" : region.Stage=="Head" || region.Stage=="Tail" || (region.Stage=="Middle" && mode!="頭尾"))) throw new InvalidDataException("產品段別或範圍無效");
                var box=region.Bounds.Shift(-r.OffsetX,job.SendStart-r.OffsetY);
                int x=box.X+box.W/2,y=box.Y+box.H/2;
                var owner=tracks.SingleOrDefault(t=>t.Slot.Bounds.X<=x && t.Slot.Bounds.Right>x && t.Slot.Bounds.Y<=y && t.Slot.Bounds.End>y);
                if(owner==null || region.Defects.Any(d=>string.IsNullOrWhiteSpace(d.Kind) || d.Bounds==null || !d.Bounds.Inside(job.Pixels.Width,job.Pixels.Height) || !d.Bounds.Touches(region.Bounds)))
                    throw new InvalidDataException("缺陷座標或片位歸屬無效");
                mapped.Add(new KeyValuePair<Track,Region>(owner,region));
            }
            foreach(var pair in mapped) pair.Key.Apply(job,pair.Value);
        }
        public void Gap(string id,int camera,int end,string reason)
        {
            lock(acquisition)
            lock(gate) { var run=live[id]; var ch=run.Channels.Single(channel=>channel.Record.Id==camera); GapLocked(run,ch,end,reason); Progress(run,ch); }
        }
        void GapLocked(Run run,Channel ch,int end,string reason)
        {
            int start=ch.Cursor;
            if(start==end) return;
            if(run.Tray.Closed || end<start || end>run.Tray.Config.TotalLines || string.IsNullOrWhiteSpace(reason)) throw new InvalidDataException("缺口行範圍錯誤");
            Flush(run,ch);
            foreach(var t in Relevant(ch,start,end)) t.Failure=reason+" ["+start+", "+end+")";
            if(end==run.Tray.Config.TotalLines)ch.Acquisition.Dispose();
            int h=run.Tray.Config.FrameHeight;
            while(ch.Cursor<end)
            {
                int n=Math.Min(end-ch.Cursor,h-ch.Cursor%h);
                ch.Record.Spans.Add(new SpanRecord {Frame=ch.Cursor/h+1,Start=ch.Cursor,Count=n,Issue=reason}); ch.Cursor+=n;
            }
            ch.LastValidEnd=-1; run.Tray.Incomplete=true;
            Log(run.Tray.Id,"CAM "+ch.Record.Id+" "+reason+" "+start+"–"+(end-1));
        }
        void Progress(Run run,Channel ch)
        {
            int boundary=ch.Cursor==run.Tray.Config.TotalLines?int.MaxValue:
                (ch.Cursor/run.Tray.Config.FrameHeight)*run.Tray.Config.FrameHeight-run.Tray.Config.Overlap;
            foreach(var t in ch.Tracks.Where(t=>!t.Slot.Final && t.Pending==0 && (long)t.Slot.Bounds.End+ch.Record.Recipe.Parameters.RegistrationMargin<=boundary))
            {
                t.Finish(run.Tray.CaptureOnly || run.Tray.FrameOnly);
                if(sink!=null && !run.Tray.FrameOnly) try {sink.Publish(run.Tray.Id,Json.Copy(t.Slot));} catch(Exception e){Log(run.Tray.Id,"結果輸出失敗 "+e.Message);}
            }
        }
        public void Seal(string id,string reason="未取得剩餘掃描行")
        {
            lock(acquisition)
            lock(gate)SealLocked(id,reason);
        }
        void SealLocked(string id,string reason)
        {
            Run run;if(!live.TryGetValue(id,out run) || run.Tray.Closed)return;
            foreach(var ch in run.Channels)
            { GapLocked(run,ch,run.Tray.Config.TotalLines,reason); Flush(run,ch); Progress(run,ch); }
            run.Tray.Closed=true;run.Tray.SaveState="等待結算";TrySave(run);
        }
        void TrySave(Run run)
        {
            if(!run.Tray.Closed || run.Pending!=0 || run.Saving || run.Tray.SaveState.StartsWith("寫檔失敗")) return;
            foreach(var ch in run.Channels)ch.WriterWait=ch.Record.Clock.Begin(Stage.WriterQueue);
            run.Saving=true; run.Tray.SaveState="待存圖"; Pressure();
            Task.Run(async ()=>
            {
                await writer.WaitAsync().ConfigureAwait(false);
                string error=null;long retryBudget=run.OutputBudget;
                try
                {
                    if(options.SaveDelayMs>0)await Task.Delay(options.SaveDelayMs);
                    Store.Save(run,outputs=>{
                        lock(gate)
                        {
                            retryBudget=run.OutputBudget=checked(MetadataBudget(run.Tray.Config)+outputs);
                            string issue=CheckSpace(run.OutputBudget,0).Issue;
                            if(issue!=null)throw new IOException(issue);
                        }
                    },written=>{lock(gate)run.OutputBudget-=written;});
                }
                catch(Exception e) {error=e.Message;}
                finally {foreach(var ch in run.Channels)ch.WriterWait.Dispose();writer.Release();}
                lock(gate)
                {
                    if(error!=null)run.OutputBudget=retryBudget;
                    run.Saving=false;
                    run.Tray.SaveState=error==null?"已保存":"寫檔失敗："+error;
                    Log(run.Tray.Id,run.Tray.SaveState);
                    if(error==null) live.Remove(run.Tray.Id);
                    Pressure();
                }
            });
        }
        public void Retry(string id)
        {
            lock(gate)
            {
                Run r; if(!live.TryGetValue(id,out r) || !r.Tray.SaveState.StartsWith("寫檔失敗")) return;
                r.Tray.SaveState="重試"; TrySave(r);
            }
        }
        public string[] Unsaved { get { lock(gate) return live.Keys.ToArray(); } }
        public Raster Thumbnail(string id,int camera,Box box)
        {
            lock(gate){Run run;return live.TryGetValue(id,out run)?run.Channels.Single(channel=>channel.Record.Id==camera).Canvas.Thumbnail(box):null;}
        }
        internal Raster ReviewPixels(string id,int camera,Box box)
        {
            lock(gate)
            {
                Run run;
                if(live.TryGetValue(id,out run))
                    return run.Channels.Single(c=>c.Record.Id==camera).Canvas.Sample(box,box.W,box.H);
            }
            var tray=Store.Read(id);
            var record=tray.Cameras.Single(c=>c.Id==camera);
            return Store.Original(tray,record).Sample(box,box.W,box.H);
        }
        public Tray Lookup(string id)
        {
            lock(gate){Run r;if(live.TryGetValue(id,out r))return Json.Copy(r.Tray);}
            return Store.Read(id);
        }
        internal List<HistoryRow> HistoryRows(string query,Action<string,string> issue)
        {
            Dictionary<string,HistoryRow> active;
            lock(gate)active=live.Values.Select(r=>new HistoryRow{Id=r.Tray.Id,External=r.Tray.External}).ToDictionary(r=>r.Id);
            var rows=Store.Rows(query,(id,reason)=>{if(!active.ContainsKey(id))issue?.Invoke(id,reason);});
            return rows.Concat(active.Values.Where(r=>HistoryRow.Matches(r.Id,r.External,query))).GroupBy(r=>r.Id)
                .Select(g=>g.First()).OrderByDescending(r=>r.Id).ToList();
        }
        public List<Tray> History(string query,Action<string,string> issue=null)
        {
            List<Tray> pending;
            lock(gate)pending=live.Values.Select(r=>r.Tray).Where(t=>string.IsNullOrEmpty(query) ||
                t.Id.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 || (t.External??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).Select(Json.Copy).ToList();
            var inFlight=new HashSet<string>(Unsaved);
            return Store.Search(query,(id,reason)=>{if(!inFlight.Contains(id))issue?.Invoke(id,reason);}).Concat(pending).GroupBy(t=>t.Id).Select(g=>g.First()).OrderByDescending(t=>t.Id).ToList();
        }
        public bool HasSaveFailure {get {lock(gate) return live.Values.Any(r=>r.Tray.SaveState.StartsWith("寫檔失敗"));}}
    }
}
