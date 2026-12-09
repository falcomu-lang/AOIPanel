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
        internal bool DetectorSimulationOnly => DetectorDeployment.IsSimulationOnly(detector);
        internal string EquipmentInspectionIssue(bool simulated)
        {
            if(detector==null)return "正式 DLL 未載入，請選僅取像";
            return !simulated && DetectorSimulationOnly ? "模擬檢測 DLL 只可離線使用，實機請選僅取像" : null;
        }
        readonly Dictionary<int,KeyValuePair<string,string[]>> areaCatalogs=new Dictionary<int,KeyValuePair<string,string[]>>();
        string[] RequiredAreas(int camera,Recipe snapshot)
        {
            lock(areaCatalogs)
            {
                if(snapshot.Hash!=null && areaCatalogs.TryGetValue(camera,out var cached) && cached.Key==snapshot.Hash)
                    return (string[])cached.Value.Clone();
                var areas=InspectionCoverage.Read(detector,camera,snapshot);
                areaCatalogs[camera]=new KeyValuePair<string,string[]>(snapshot.Hash,areas);
                return (string[])areas.Clone();
            }
        }
        public void ValidateDetectorRecipe(int camera,Recipe snapshot)=>ValidateDetectorRecipe(camera,snapshot,false);
        internal void ValidateDetectorRecipe(int camera,Recipe snapshot,bool checkAreas)
        {
            if(detector==null)throw new InvalidOperationException("正式 DLL 未載入");
            if(detector is IFrameDetector && snapshot.GetCameraPlan()?.SeamReviewLines>0)
                throw new InvalidDataException("頭尾跨幅補判需要能回傳產品位置與段別的檢測介接器");
            detector.ValidateRecipe(camera,snapshot.Copy());
            if(checkAreas && !(detector is IFrameDetector))RequiredAreas(camera,snapshot);
        }
        public Station(Archive store, IDetector dll=null,StationOptions settings=null,IResultSink output=null)
        {
            Store=store; detector=dll; options=settings??new StationOptions(); sink=output;
            options.Validate();
            FreeDiskBytes=()=>ReadVolumeSpace(store.Root);
            dispatcher=new InspectionDispatcher(CameraLimit,StationLimit);
        }
        public T View<T>(Func<T> read) { lock(gate) return read(); }
        internal bool TryView(Action read)
        {
            if(!Monitor.TryEnter(gate))return false;
            try{read();return true;}
            finally{Monitor.Exit(gate);}
        }
        public void SetAccepting(bool value)
        {
            lock(gate)Accepting=value;
            Log(null,value?"開始接收觸發":"停止接收觸發");
        }
        void Log(string id,string text,bool rejected=false,string external=null)
        {
            string message=(id==null?"":id+"　")+text;
            try
            {
                if(!rejected)Store.Event(id,text);
                else if(!Store.RecordRejection(id,external,text))message+="；拒收紀錄已暫存，將自動補寫";
            }
            catch(Exception e) {message+="；事件寫入失敗 "+e.Message;}
            lock(gate)
            {
                LastEvent=message;
                recentEvents.Enqueue(DateTime.Now.ToString("HH:mm:ss")+"　"+message);
                if(recentEvents.Count>100)recentEvents.Dequeue();
            }
        }
        public void Note(string id,string text) => Log(id,text);
        public void Rejected(string external,string reason)
        {
            Log(NewId(),"收到共用觸發 "+external+"，遭阻擋："+reason,true,external);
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
        long openingBytes;
        internal string OpeningTray {get;private set;}
        long AvailableBytes => options.MaxBytes-live.Values.Sum(r=>r.ReservedBytes)-jobBytes-openingBytes;
        internal Func<long> FreeDiskBytes;
        internal string CapacityIssue(long bytes,bool newTray=true)
        {
            lock(gate)
            {
                long free=AvailableBytes;
                if((!newTray || live.Count<options.MaxResidentTrays) && waiting.Count<options.MaxJobs && bytes<=free)return null;
                var reasons=new List<string>();
                if(newTray && live.Count>=options.MaxResidentTrays)
                    reasons.Add("[MaxResidentTrays] 駐留盤數 "+live.Count+"/"+options.MaxResidentTrays+"，新盤 +1");
                if(waiting.Count>=options.MaxJobs)
                    reasons.Add("[MaxJobs] 未完成檢測幅數 "+waiting.Count+"/"+options.MaxJobs);
                if(bytes>free)
                    reasons.Add("[MaxBytes] 影像位元組 "+(options.MaxBytes-free)+"/"+options.MaxBytes+"，本次需要 "+bytes);
                return "容量不足："+string.Join("；",reasons);
            }
        }
        internal static long TrayBufferBytes(Layout layout,InputCamera[] inputs)
        {
            return inputs.Sum(i=>checked((long)i.Width*(i.Format.BitsPerPixel/8)*(layout.TotalLines+(long)layout.FrameHeight+Math.Min(layout.TotalLines,(long)layout.FrameHeight+layout.Overlap))));
        }
        internal List<Track> PrepareCamera(Layout layout,InputCamera input,int lane,int count,bool captureOnly,out Recipe recipe,bool pin=false,RecipePackages.ArmedRecipes armed=null)
        {
            int camera=layout.CameraId(lane);
            if(!captureOnly && detector is IFrameDetector && input.Format!=System.Windows.Media.PixelFormats.Gray8 && input.Format!=System.Windows.Media.PixelFormats.Bgr24)
                throw new InvalidDataException("逐幅原始影像須為 Gray8 或 Bgr24");
            if(armed!=null)recipe=armed.Snapshot(camera);
            else if(layout.ActiveCameras()==null && input.Archived==null && input.AllowPreviewWithoutRecipe && !File.Exists(input.RecipePath))
            {
                if(!captureOnly)throw new FileNotFoundException("缺少檢測配方，請選擇配方",input.RecipePath);
                recipe=Recipe.WithoutDetector();
            }
            else recipe=input.Resolve(layout,lane);
            if(!captureOnly && recipe.IsCapturePlaceholder)throw new InvalidDataException("缺少檢測配方，原盤僅取像");
            if(armed==null)
            {
                if(pin)RecipePackages.Pin(recipe,Store.Root);
                if(!captureOnly)ValidateDetectorRecipe(camera,recipe,layout.ProductRules?.Enabled==true);
            }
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
        internal string TriggerWithTrace(Layout config,InputCamera[] inputs,bool captureOnly,string external,string parent,bool sealPrevious,BurstRecorder recorder,RecipePackages.ArmedRecipes armed=null)
        {
            string blocked=WriteStallIssue();
            if(blocked!=null)
            {
                string rejected=NewId();
                Task.Run(()=>Log(rejected,"觸發遭阻擋："+blocked,true,external));
                throw new InvalidOperationException(blocked);
            }
            lock(acquisition)
            {
                string id=NewId();
                lock(gate)OpeningTray=id;
                try
                {
                    try{using(Store.TrackWrite(id,null,"保存觸發紀錄"))Store.Event(id,"收到共用觸發 "+external);}
                    catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException)
                    {throw new InvalidOperationException("無法寫入開盤事件　"+ex.Message,ex);}
                    lock(gate)CheckOpeningAllowed();
                    if(!captureOnly && detector==null) throw new InvalidOperationException("正式 DLL 未載入，請選僅取像");
                    config=config.ForInputs(inputs);
                    long bytes=TrayBufferBytes(config,inputs);
                    long disk=TrayDiskBytes(config,inputs);
                    var diskIssue=NextDisk(disk).Issue;if(diskIssue!=null)throw new InvalidOperationException(diskIssue);
                    lock(gate)
                    {
                        CheckOpeningAllowed();
                        string capacity=CapacityIssue(bytes);
                        if(capacity!=null)
                        { capacityBlocked=true;blockedBytes=bytes;throw new InvalidOperationException(capacity); }
                        openingBytes=bytes;
                    }
                    var t=new Tray {Clock=new CameraClock(),Id=id,Started=DateTimeOffset.Now.ToString("o"),Config=Json.Copy(config),External=external,Parent=parent,
                        CaptureOnly=captureOnly,FrameOnly=!captureOnly && detector is IFrameDetector,Detector=captureOnly?"未檢測":detector.Version};
                    var run=new Run {Tray=t,Channels=new Channel[inputs.Length],ReservedBytes=bytes};
                    armed?.CheckFolders();
                    for(int i=0;i<inputs.Length;i++)
                    {
                        var input=inputs[i];int camera=config.CameraId(i);
                        try
                        {
                            Recipe recipe;
                            var tracks=PrepareCamera(config,input,i,inputs.Length,captureOnly,out recipe,true,armed);
                            var c=new CameraRecord {Clock=new CameraClock(t.Clock),Id=camera,InputPath=input.ImageSource,Width=input.Width,Format=input.Format.ToString(),TriggerLine=input.TriggerLine,Recipe=recipe};
                            if(config.ProductRules?.Enabled==true && !captureOnly && !t.FrameOnly)
                                c.RequiredAreas=RequiredAreas(camera,recipe);
                            t.Slots.AddRange(tracks.Select(a=>a.Slot)); t.Cameras.Add(c);
                            run.Channels[i]=new Channel {Record=c,Tracks=tracks,Canvas=new Raster(input.Width,config.TotalLines,input.Format),
                                SeamPairs=captureOnly?null:PlanSeams(config,config.ActiveCameras()?[i],tracks)};
                        }
                        catch(Exception e) {throw new InvalidDataException("CAM "+camera+"："+e.Message,e);}
                    }
                    ValidateCoverage(config,t.Slots);
                    run.OutputBudget=checked(MetadataBudget(config)+ImageOutputBudget(config,inputs));
                    // Pinning new recipe assets may have consumed space since the preliminary check.
                    diskIssue=NextDisk(disk).Issue;if(diskIssue!=null)throw new InvalidOperationException(diskIssue);
                    // After this decision, a concurrent stop drains this admission as an accepted tray.
                    lock(gate)CheckOpeningAllowed();
                    t.BurstRecorder=recorder;
                    run.Owner=Store.Accept(t);
                    lock(gate)
                    {
                        recorder?.StartCheckpoints(trace=>Store.SaveBurstCheckpoint(id,trace),message=>Note(id,message));
                        if(sealPrevious && Current!=null && !Current.Closed) SealLocked(Current.Id,"提前換盤");
                        foreach(var ch in run.Channels)ch.Acquisition=ch.Record.Clock.Begin(Stage.Acquisition);
                        openingBytes=0;
                        live.Add(id,run);capacityBlocked=false;Previous=Current; Current=t; LastPreview=null; CameraPreviews.Clear();
                        run.ArmedRecipes=armed?.Retain();
                    }
                    Log(id,"已固定整組配方並開始取像"); return id;
                }
                catch(Exception e) { Log(id,"觸發遭阻擋："+e.Message,true,external); throw; }
                finally {lock(gate){openingBytes=0;OpeningTray=null;}}
            }
        }
        void CheckOpeningAllowed()
        {
            string blocked=WriteStallIssue();
            if(blocked!=null)throw new InvalidOperationException(blocked);
            if(masterSwitchError!=null)throw new InvalidOperationException(masterSwitchError);
            if(!Accepting)throw new InvalidOperationException("已停止接收觸發");
        }
        string WriteStallIssue()
        {
            var write=Store.StalledWrites().FirstOrDefault();
            return write==null?null:"歷史磁碟寫入逾時　"+write.Location;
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
            if(capacityBlocked && CapacityIssue(blockedBytes)==null)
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
                    TimedOutRunning=waiting.Values.Count(v=>v.CallTimedOut),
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
            EnqueueInspection(run,ch,job,tracks,end,null);
        }
        void EnqueueInspection(Run run,Channel ch,Job job,Track[] tracks,int end,SeamPair pair)
        {
            int start=job.RawStart;
            var span=new InspectionSpan {Camera=job.Camera,Frame=job.Frame,RawStart=start,RawEnd=end,EnqueuedUtc=DateTime.UtcNow,
                SeamTargets=pair==null?null:string.Join("、",pair.Requested.Select(t=>t.Position))};
            if(ch.Record.RequiredAreas!=null)
                span.RequestedCells=tracks.Select(t=>new InspectionCell{Row=t.Slot.Row,Column=t.Slot.Column}).ToArray();
            if(!run.Tray.CaptureOnly)ch.Record.InspectionSchedule.Add(span);
            // Hold both the submission and the detector-owned copy, including after a timeout.
            long bufferBytes=(long)ch.Canvas.Stride*(end-job.SendStart)*(run.Tray.CaptureOnly?1:2);
            string jobIssue=CapacityIssue(bufferBytes,false);
            if(jobIssue!=null)
            {
                string reason="待檢"+jobIssue;
                if(pair!=null)pair.Complete(reason);
                else if(run.Tray.FrameOnly)ch.Record.Inspections.Add(FrameInspection.From(job,null,reason));
                else if(!run.Tray.CaptureOnly) foreach(var t in tracks) t.AddIssue(SlotIssue.FromJob(job,reason));
                span.Error=reason;span.FinishedUtc=DateTime.UtcNow;
                Log(run.Tray.Id,"CAM "+ch.Record.Id+" 幅 "+job.Frame+" "+reason+"，原圖已保留 "+start+"–"+(end-1));
                return;
            }
            if(pair!=null)
            {
                try {job.Pixels=ch.Canvas.Slice(start,end-start);}
                catch(Exception e)
                {
                    span.Error="建立跨幅影像失敗　"+e.Message;span.FinishedUtc=DateTime.UtcNow;
                    pair.Complete(span.Error);Log(job.TrayId,job.Key+" "+span.Error);return;
                }
            }
            jobBytes+=bufferBytes;
            foreach(var t in tracks) t.Pending++;
            var timing=run.Tray.CaptureOnly?null:ch.Record.Clock.Begin(Stage.DetectorQueue);
            waiting.Add(job.Key,span); run.Pending++; Pressure();
            var permit=dispatcher.Acquire(job.TrayId,job.Camera,options.TimeoutMs);
            Task.Run(()=>Work(run,ch,job,tracks,bufferBytes,timing,permit,span,pair));
        }
        static Track[] Relevant(Channel ch,int start,int end)
        {
            int m=ch.Record.Recipe.Parameters.RegistrationMargin;
            return ch.Tracks.Where(t=>(long)t.Slot.Bounds.Y-m<end && (long)t.Slot.Bounds.End+m>start).ToArray();
        }
        async Task Work(Run run,Channel ch,Job job,Track[] tracks,long bufferBytes,CameraClock.Span timing,Task<bool> permit,InspectionSpan span,SeamPair pair)
        {
            Reply result=null; string failure=null;
            ContourSubmission contours=null;
            bool release=false;
            WorkerLease worker=null;
            bool retire=false;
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
                            InspectionCells=ch.Record.RequiredAreas==null?null:tracks.Select(t=>new InspectionCell{Row=t.Slot.Row,Column=t.Slot.Column}).ToArray(),
                            IsSeamReview=job.IsSeamReview,Overlap=job.Overlap,Recipe=job.Recipe.Copy(),Pixels=job.Pixels.Slice(0,job.Pixels.Height)};
                        var token=cancel.Token;
                        var work=Task.Run(async ()=>{
                            token.ThrowIfCancellationRequested();
                            timing.Move(Stage.DetectorCall);
                            try
                            {
                                worker=RentWorker();
                                lock(gate)
                                {
                                    token.ThrowIfCancellationRequested();
                                    if(span.FinishedUtc.HasValue)throw new OperationCanceledException();
                                    span.InspectorId=worker.Id;
                                    span.InspectorCall=++worker.Calls;
                                }
                                try {return await worker.Detector.InspectAsync(input,token).ConfigureAwait(false);}
                                catch {retire=true;throw;}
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
                        if(result==null || result.Key!=job.Key)
                        {
                            retire=true;
                            throw new InvalidDataException(result==null?"無回傳":"識別不符");
                        }
                        contours=ContourSubmission.Capture(job,result.Contours);
                        if(run.Tray.FrameOnly && !string.IsNullOrEmpty(result.Error))throw new InvalidDataException(result.Error);
                    }
                }
            }
            catch(Exception e) {failure=e.Message;}
            finally {timing?.Dispose();}
            // An adapter can release native resources slowly. Keep its permit until cleanup
            // finishes, and keep external Dispose off the station lock and the UI thread.
            bool timedOut=lateWork!=null;
            bool discard=detector is IDetectorWorkerFactory && (timedOut || retire);
            if(discard && (lateWork!=null || worker?.Detector is IDisposable))
            {
                var pending=lateWork??Task.CompletedTask;
                lateWork=pending.ContinueWith(done=>{
                    var observed=done.Exception;
                    try {(worker?.Detector as IDisposable)?.Dispose();}
                    catch(Exception ex){lock(gate)Log(job.TrayId,"釋放檢測實例失敗 "+ex.Message);}
                },TaskScheduler.Default);
            }
            if(lateWork==null)cancel?.Dispose();
            lock(gate)
            {
                if(contours!=null)
                {
                    if(ch.Record.ContourSubmissions==null)ch.Record.ContourSubmissions=new List<ContourSubmission>();
                    ch.Record.ContourSubmissions.Add(contours);
                    if(contours.Error!=null)Log(job.TrayId,job.Key+" "+contours.Error);
                }
                if(run.Tray.FrameOnly)
                {
                    var record=FrameInspection.From(job,result?.Outcome,failure);
                    ch.Record.Inspections.Add(record);
                    failure=record.Outcome.Error;
                }
                else if(result!=null && failure==null)
                {
                    span.OffsetX=result.OffsetX;span.OffsetY=result.OffsetY;
                    try
                    {
                        if(ch.Record.RequiredAreas!=null)
                            InspectionCoverage.Verify(job,ch.Record.RequiredAreas,tracks,result.AreaReceipts,span);
                        Apply(ch,job,result,pair==null?tracks:Relevant(ch,job.SendStart,job.SendStart+job.Pixels.Height),pair,contours);
                    }
                    catch(Exception e){failure=e.Message;}
                }
                pair?.Complete(failure);
                if(!string.IsNullOrEmpty(failure)) Log(job.TrayId,job.Key+" "+failure);
                foreach(var t in tracks) {t.Pending--; if(pair==null && !run.Tray.FrameOnly && failure!=null) t.AddIssue(SlotIssue.FromJob(job,failure));}
                jobBytes-=bufferBytes-retained;
                span.FinishedUtc=DateTime.UtcNow;span.Error=failure;span.CallTimedOut=timedOut;
                if(lateWork==null)
                {
                    waiting.Remove(job.Key);
                    if(release)ReturnWorker(worker,job,discard);
                }
                else
                {
                    // A timed-out native call may still read its template after the tray is saved.
                    var lateRecipes=run.ArmedRecipes?.Retain();
                    _=lateWork.ContinueWith(done=>{
                        var observed=done.Exception;
                        try
                        {
                            cancel.Dispose();
                            lock(gate){waiting.Remove(job.Key);jobBytes-=retained;ReturnWorker(worker,job,discard);Pressure();}
                        }
                        finally {lateRecipes?.Dispose();}
                    },TaskScheduler.Default);
                }
                run.Pending--; Progress(run,ch); TrySave(run); Pressure();
            }
        }
        static void Apply(Channel ch,Job job,Reply r,Track[] tracks,SeamPair pair,ContourSubmission contours)
        {
            int margin=ch.Record.Recipe.Parameters.RegistrationMargin;
            string registrationIssue=!string.IsNullOrEmpty(r.Error)?r.Error:!r.Located?"盤面定位失敗":null;
            if(registrationIssue==null && (Math.Abs((long)r.OffsetX)>margin || Math.Abs((long)r.OffsetY)>margin))
                registrationIssue="定位偏移超過 Recipe 容差 ±"+margin+" px（X="+r.OffsetX+"，Y="+r.OffsetY+"）";
            var mode=job.CameraPlan?.Mode;
            if(registrationIssue==null)
            {
                if(r.Regions==null)registrationIssue="缺少產品區域清單";
                else foreach(var region in r.Regions)
                {
                    if(region?.Bounds==null || !region.Bounds.Inside(job.Pixels.Width,job.Pixels.Height) ||
                        !(mode=="全幅" ? region.Stage=="Full" : region.Stage=="Head" || region.Stage=="Tail" || (region.Stage=="Middle" && mode!="頭尾")))
                        {registrationIssue="產品段別或範圍無效";break;}
                    if(region.Defects==null || region.Defects.Any(d=>string.IsNullOrWhiteSpace(d?.Kind) || d.Bounds==null || !d.Bounds.Inside(job.Pixels.Width,job.Pixels.Height) || !d.Bounds.Touches(region.Bounds)))
                        {registrationIssue="缺陷座標或片位歸屬無效";break;}
                }
            }
            if(registrationIssue!=null)
            {
                string reason="歸屬待複核　"+registrationIssue;
                foreach(var region in r.Regions??new List<Region>())
                    foreach(var defect in region?.Defects??new List<Defect>())
                        if(defect?.Bounds?.Inside(job.Pixels.Width,job.Pixels.Height)==true)
                            KeepUnassigned(ch,job,r,region,defect,reason);
                throw new InvalidDataException(reason);
            }
            foreach(var region in r.Regions)
            {
                var candidates=IntersectedSlots(tracks,job,r,region.Bounds);
                var owner=candidates.Length==1?candidates[0]:null;
                long x=(long)region.Bounds.X+region.Bounds.W/2-r.OffsetX;
                long y=(long)job.SendStart+region.Bounds.Y+region.Bounds.H/2-r.OffsetY;
                var cell=owner?.Slot.Bounds;
                if(cell==null || x<cell.X || x>=cell.Right || y<cell.Y || y>=cell.End)
                {
                    string reason="歸屬待複核　產品區域"+(candidates.Length>1?"跨越格線":"未定位到唯一片位");
                    bool affected=FlagUncertain(candidates,job,pair,region.Stage,reason);
                    if(candidates.Length==0 || pair==null || affected)
                        foreach(var defect in region.Defects)KeepUnassigned(ch,job,r,region,defect,reason);
                    continue;
                }
                if(pair!=null && !pair.Requested.Any(s=>s.Track==owner && s.Stage==region.Stage))continue;
                var confirmed=new Region{Stage=region.Stage,Bounds=region.Bounds,Pose=region.Pose,
                    ObjectIndex=region.ObjectIndex,RegionIndex=region.RegionIndex};
                foreach(var defect in region.Defects)
                {
                    var positions=IntersectedSlots(tracks,job,r,defect.Bounds);
                    if(positions.Length==1 && positions[0]==owner)confirmed.Defects.Add(defect);
                    else
                    {
                        const string reason="歸屬待複核　缺陷框與產品片位不唯一";
                        if(positions.Length>0)FlagUncertain(positions.Concat(new[]{owner}),job,pair,region.Stage,reason);
                        KeepUnassigned(ch,job,r,region,defect,reason);
                    }
                }
                owner.Apply(job,confirmed,ch.Record.RequiredAreas==null?null:contours);
            }
        }
        static Track[] IntersectedSlots(Track[] tracks,Job job,Reply reply,Box local)
        {
            long left=(long)local.X-reply.OffsetX,top=(long)job.SendStart+local.Y-reply.OffsetY;
            return tracks.Where(t=>left<t.Slot.Bounds.Right && left+local.W>t.Slot.Bounds.X &&
                top<t.Slot.Bounds.End && top+local.H>t.Slot.Bounds.Y).ToArray();
        }
        static bool FlagUncertain(IEnumerable<Track> candidates,Job job,SeamPair pair,string stage,string reason)
        {
            bool affected=false;
            foreach(var t in candidates.Where(t=>!t.Slot.Final && (pair==null || pair.Requested.Any(s=>s.Track==t && s.Stage==stage))))
            { t.AddIssue(SlotIssue.FromJob(job,reason));affected=true; }
            return affected;
        }
        static void KeepUnassigned(Channel ch,Job job,Reply r,Region region,Defect defect,string reason)
        {
            ch.Record.Unassigned.Add(new UnassignedObservation{Camera=job.Camera,Stage=region.Stage,Kind=defect.Kind,
                Bounds=defect.Bounds.Shift(0,job.SendStart),Source=DefectSource.From(job,defect.Bounds),
                OffsetX=r.OffsetX,OffsetY=r.OffsetY,Reason=reason});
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
            if(end==run.Tray.Config.TotalLines)ch.Acquisition.Dispose();
            int h=run.Tray.Config.FrameHeight;
            int margin=ch.Record.Recipe.Parameters.RegistrationMargin;
            foreach(var t in Relevant(ch,start,end))
            {
                int first=(int)Math.Max(start,(long)t.Slot.Bounds.Y-margin);
                int after=(int)Math.Min(end,(long)t.Slot.Bounds.End+margin);
                t.AddIssue(new SlotIssue{FirstFrame=first/h+1,LastFrame=(after-1)/h+1,
                    Start=first,End=after,Source="取像缺行",Reason=reason});
            }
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
            long boundary=ch.Cursor==run.Tray.Config.TotalLines?long.MaxValue:
                (ch.Cursor/run.Tray.Config.FrameHeight)*run.Tray.Config.FrameHeight-run.Tray.Config.Overlap;
            ReviewSeams(run,ch,boundary);
            foreach(var t in ch.Tracks.Where(t=>!t.Slot.Final && t.Pending==0 && t.SeamTargets.All(s=>s.Completed)
                && (long)t.Slot.Bounds.End+ch.Record.Recipe.Parameters.RegistrationMargin<=boundary))
            {
                t.Finish(run.Tray.CaptureOnly || run.Tray.FrameOnly,ch.Record.RequiredAreas!=null);
                if(run.Tray.Config.ProductRules?.Enabled==true && (t.Slot.State=="OK" || t.Slot.State=="NG"))
                    run.Tray.Config.ProductRules.Evaluate(t.Slot,ch.Record.Width,run.Tray.Config.TotalLines);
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
            run.ArmedRecipes?.Dispose();
            run.ArmedRecipes=null;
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
                            retryBudget=run.OutputBudget=checked(MetadataBudget(run.Tray.Config)+outputs);
                        using(Store.TrackWrite(run.Tray.Id,null,"核對存圖空間"))
                        {
                            string issue=CheckSpace(retryBudget,0).Issue;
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
