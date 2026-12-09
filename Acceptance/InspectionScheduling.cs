using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        class FrameGate : GateDetector,IFrameDetector
        {
            public FrameGate(){}
            FrameGate(FrameGate owner):base(owner.Calls){}
            public override IDetector CreateWorker()=>new FrameGate(this);
        }
        static void FinishFrame(GateDetector.Call call,int trayOffset=0)
        {
            var j=call.Job;
            call.Complete.TrySetResult(new Reply {Key=j.Key,Outcome=new FrameOutcome {Grade=j.Frame==17?"NG":"OK",
                Pass=j.Frame!=17,ObjectCount=trayOffset+j.Camera*100+j.Frame}});
        }
        static void InspectionScheduling()
        {
            WorkerRetirement();
            var dll=new FrameGate();
            var station=new Station(new Archive(Fixture("schedule-two")),dll,new StationOptions{Parallelism=2});
            var group=SampleInputs(1);
            group[0]=ReplayInput.From(Lines(120,9500,1),group[0].Settings.RecipePath);
            var run=new ReplaySource(station,new Layout {Frames=19,Columns=1,Rows=1},group,false,"同機 17/18/19");
            for(int frame=1;frame<=16;frame++)
            {
                run.Step();FinishFrame(dll.Get(run.Id,1,frame));
            }
            run.Step();var held=dll.Get(run.Id,1,17);
            run.Step();var next=dll.Get(run.Id,1,18);
            run.Step();
            var q=station.Queues();
            Check(q.Running==2 && q.Queued==1 && !held.Complete.Task.IsCompleted && dll.Calls.Count==18,"第 19 幅未等空閒實例");
            FinishFrame(next);var last=dll.Get(run.Id,1,19);FinishFrame(last);
            Wait(()=>station.Queues().Jobs==1,"等候 18、19 結束");
            Check(!station.View(()=>station.Current.Slots.Single().Final),"跨幅片位提前結算");
            FinishFrame(held);Saved(station);
            var tray=station.Store.Read(run.Id);
            var spans=tray.Cameras.Single().InspectionSchedule.ToDictionary(s=>s.Frame);
            Check(spans[18].FinishedUtc<=spans[19].StartedUtc && spans[19].FinishedUtc<=spans[17].FinishedUtc &&
                tray.Cameras[0].Inspections.Single(f=>f.Verdict=="NG").Frame==17 && tray.Slots.Single().State=="未檢測","亂序歷史歸屬");
            foreach(int frame in new[]{17,18,19})Console.WriteLine("TRACE "+spans[frame]);
            Console.WriteLine("PASS SCHEDULE-ORDER: CAM1 held frame 17; 18 completed and 19 ran before 17 returned; exclusive workers, one frame NG, no slot NG.");

            var triple=new FrameGate();
            var three=new Station(new Archive(Fixture("schedule-three")),triple,new StationOptions{MaxJobs=128,InspectWarning=10});
            var inputs=SampleInputs(3).Select((r,i)=>ReplayInput.From(Lines(120,20000,i),r.Settings.RecipePath)).ToArray();
            var cfg=new Layout {Frames=40,Rows=10,Columns=9};
            var threeRun=new ReplaySource(three,cfg,inputs,false,"三機積壓");
            for(int i=0;i<3;i++)threeRun.Step();
            Wait(()=>triple.Calls.Count==9,"三機各啟動三個實例");
            Check(three.Queues().Warning=="","9 幅提早警示");
            three.Receive(threeRun.Id,1,1500,inputs[0].Image.Slice(1500,500));
            q=three.Queues();
            Check(q.Jobs==10 && q.Running==9 && q.Queued==1 && q.Warning.Contains("積壓") &&
                q.Cameras.All(c=>c.Running==3 && c.Queued==(c.Camera==1?1:0)),"9+1 警示或相機計數");
            while(!threeRun.Done)threeRun.Step();
            Check(three.Queues().Jobs==120 && triple.Calls.Count==9,"超出並行上限");
            Wait(()=>{
                foreach(var call in triple.Calls.Values)FinishFrame(call);
                return three.Queues().Jobs==0;
            },"清空三機");
            Saved(three);tray=three.Store.Read(threeRun.Id);
            foreach(var c in tray.Cameras)
            {
                Check(c.CompleteFrames==40 && c.Inspections.Count==40 && c.InspectionSchedule.Count==40 &&
                    c.Inspections.All(f=>f.RawStart==(f.Frame-1)*500 && f.Outcome.ObjectCount==c.Id*100+f.Frame) &&
                    c.Inspections.Select(f=>f.Frame).Distinct().Count()==40 &&
                    Raster.Load(three.Store.FileFor(tray.Id,c.Image)).Bytes.SequenceEqual(inputs[c.Id-1].Image.Bytes),"三機 120 幅封存或像素");
            }
            var events=File.ReadAllLines(Path.Combine(three.Store.Root,"events.jsonl"));
            Check(events.Count(l=>l.Contains("待檢幅數積壓"))==1 && events.Count(l=>l.Contains("檢測積壓恢復"))==1 &&
                three.Queues().Warning=="" && three.Queues().QueueSeconds==0,"積壓事件重複或未解除");
            Console.WriteLine("PASS SCHEDULE-120: three cameras each 3 active, alarm at 9 running + 1 queued, peak 9 running + 111 queued, 120 keyed outcomes, three TIFFs pixel-exact, one alarm and one recovery.");
            OverlappingSchedules();
            LateWorker();
        }
        static void OverlappingSchedules()
        {
            var dll=new FrameGate();
            var station=new Station(new Archive(Fixture("schedule-overlap")),dll);
            var inputs=SampleInputs(2,2500);
            var layout=new Layout{Frames=5,Columns=2,Rows=1};
            var a=new ReplaySource(station,layout,inputs,false,"A");
            while(!a.Done)
            {
                a.Step();
                if(!a.Done)FinishFrame(dll.Get(a.Id,2,a.NextFrame));
            }
            dll.Get(a.Id,1,3);dll.Get(a.Id,2,5);
            var b=new ReplaySource(station,layout,inputs,false,"B");
            b.Step();dll.Get(b.Id,2,1);
            Check(!dll.Calls.Values.Any(c=>c.Job.Frame==1 && c.Job.Camera==1 && c.Job.TrayId==b.Id) &&
                station.Previous.Id==a.Id && station.Current.Id==b.Id,"CAM1 超額或 CAM2 被上一盤阻擋");
            b.Step();
            FinishFrame(dll.Get(a.Id,1,1));
            var first=dll.Get(b.Id,1,1);
            Check(!dll.Calls.Values.Any(c=>c.Job.TrayId==a.Id && c.Job.Camera==1 && c.Job.Frame==4),"舊盤佇列搶先耗盡新盤名額");
            FinishFrame(first);dll.Get(a.Id,1,4);
            Check(!dll.Calls.Values.Any(c=>c.Job.TrayId==b.Id && c.Job.Camera==1 && c.Job.Frame==2),"新盤排程使舊盤飢餓");
            while(!b.Done)b.Step();
            Wait(()=>{foreach(var call in dll.Calls.Values)FinishFrame(call);return station.Queues().Jobs==0;},"雙盤結算");
            Saved(station);
            foreach(var run in new[]{a,b})
            {
                var tray=station.Store.Read(run.Id);
                Check(tray.Cameras.All(c=>c.CompleteFrames==5 && c.Inspections.Count==5 &&
                    c.Inspections.All(f=>f.Outcome.ObjectCount==c.Id*100+f.Frame)),"跨盤歷史歸屬");
            }
            Console.WriteLine("PASS OVERLAP: A still running, B acquired both cameras. CAM2 started immediately; saturated CAM1 granted its next slot to B1, then A4 despite queued B2. Both trays complete.");
        }
        sealed class FaultyFrameDetector:IFrameDetector,IDetectorWorkerFactory,IDisposable
        {
            readonly FaultyFrameDetector owner;
            internal int Created,Disposed;
            internal readonly TaskCompletionSource<bool> Late=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal FaultyFrameDetector(){owner=this;}
            FaultyFrameDetector(FaultyFrameDetector root){owner=root;}
            public string Version=>"retirement-fixture";
            public void ValidateRecipe(int camera,Recipe recipe){}
            public IDetector CreateWorker(){Interlocked.Increment(ref Created);return new FaultyFrameDetector(this);}
            public void Dispose(){Interlocked.Increment(ref owner.Disposed);}
            public async Task<Reply> InspectAsync(Job job,CancellationToken token)
            {
                if(job.Frame==3)throw new InvalidOperationException("test core exception");
                if(job.Frame==4)await owner.Late.Task.ConfigureAwait(false);
                return new Reply{Key=job.Frame==5?"wrong":job.Key,Outcome=new FrameOutcome{Pass=job.Frame!=2,Grade=job.Frame==2?"NG":"OK"}};
            }
        }
        static void WorkerRetirement()
        {
            var dll=new FaultyFrameDetector();
            var s=new Station(new Archive(Fixture("worker-retirement")),dll,new StationOptions{Parallelism=1,TimeoutMs=800});
            var run=new ReplaySource(s,new Layout{Frames=6,Rows=1,Columns=1},SampleInputs(1,3000),false,"檢測實例退役");
            for(int frame=1;frame<=6;frame++)
            {
                run.Step();
                if(frame==4)
                {
                    Wait(()=>s.Queues().TimedOutRunning==1,"未記錄逾時");
                    Check(dll.Created==2 && dll.Disposed==1,"仍在執行的實例提前釋放");
                    dll.Late.SetResult(true);
                }
                Wait(()=>s.Queues().Jobs==0,"檢測實例清理未完成");
            }
            Saved(s);
            var camera=s.Store.Read(run.Id).Cameras.Single();
            var spans=camera.InspectionSchedule.OrderBy(x=>x.Frame).ToArray();
            Check(dll.Created==4 && dll.Disposed==3 && spans.All(x=>x.Camera==1 && Guid.TryParse(x.InspectorId,out _)) &&
                spans.Select(x=>x.InspectorCall).SequenceEqual(new long[]{1,2,3,1,1,1}) &&
                spans.Select(x=>x.InspectorId).Distinct().Count()==4 && spans.Take(3).Select(x=>x.InspectorId).Distinct().Count()==1 &&
                spans[2].Error=="test core exception" && spans[3].Error=="檢測回傳逾時" && spans[4].Error=="識別不符" &&
                camera.Inspections.OrderBy(f=>f.Frame).Select(f=>f.Verdict).SequenceEqual(new[]{"OK","NG","NG","NG","NG","OK"}),
                "逐幅歷史、獨立序號或退役結果錯誤");
            Console.WriteLine("PASS WORKER-RETIRE: ordinary NG reused its worker; exception, late return and wrong key each retired one worker. Six archived calls traced to four IDs, no retry.");
        }
        class LateDetector:IDetector
        {
            public string Version=>"late";
            public Job First;
            public readonly TaskCompletionSource<Reply> Return=new TaskCompletionSource<Reply>();
            public void ValidateRecipe(int camera,Recipe recipe){}
            public Task<Reply> InspectAsync(Job input,CancellationToken token)
            {
                Check(Interlocked.CompareExchange(ref First,input,null)==null,"逾時仍重用實例");
                return Return.Task;
            }
        }
        static void LateWorker()
        {
            var dll=new LateDetector();
            var s=new Station(new Archive(Fixture("schedule-late")),dll,new StationOptions {Parallelism=3,MaxJobs=2,TimeoutMs=800});
            var run=new ReplaySource(s,new Layout {Frames=3,Columns=1,Rows=1},SampleInputs(1,1500),false,"逾時／容量");
            run.Step();Wait(()=>dll.First!=null,"逾時案未開始");
            run.Step();run.Step();Saved(s);
            var q=s.Queues();var camera=s.Store.Read(run.Id).Cameras[0];
            Check(q.Limit==1 && q.TimedOutRunning==1 && q.Running==1 && q.Queued==0 &&
                camera.InspectionSchedule.Select(f=>f.Error).SequenceEqual(new[]{"檢測回傳逾時","檢測排程逾時","待檢容量不足：[MaxJobs] 未完成檢測幅數 2/2"}) &&
                !camera.InspectionSchedule[2].StartedUtc.HasValue && camera.Image!=null,"逾時隔離、拒收或歷史原因");
            dll.Return.SetResult(Empty(dll.First));Wait(()=>s.Queues().Jobs==0,"逾時實例尚未釋放");
            Check(s.Store.Read(run.Id).Slots.Single().State=="檢測無效","晚到回傳改寫結算");
            Console.WriteLine("PASS SCHEDULE-LIMIT: legacy singleton limited to one, late worker retained until return, queue timeout and hard rejection archived by frame, TIFF retained.");
        }
        static void ScheduleWindow()
        {
            var dll=new FrameGate();
            string dir=Fixture("schedule-settings");
            var s=new Station(new Archive(Fixture("schedule-window")),dll,new StationOptions{SaveDelayMs=15});
            var w=new MainWindow(s,dir){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                OpenSettings(w,"檢測排程");
                var limit=Ui<TextBox>(w,"ScheduleLimit");var warning=Ui<TextBox>(w,"ScheduleWarning");
                var message=Ui<TextBlock>(w,"ScheduleMessage");
                limit.Text="0";Press(w,"SaveSchedule");Check(message.Text.Contains("失敗"),"無效值");
                limit.Text="4";Press(w,"SaveSchedule");Check(message.Text.Contains("失敗"),"每機上限不得超過三幅");
                limit.Text="2";warning.Text="3";Press(w,"SaveSchedule");
                string path=Path.Combine(dir,"station.json");var loaded=StationOptions.Load(path);
                Check(message.Text.Contains("已套用") && loaded.PerCameraParallelism==2 && loaded.InspectWarning==3 &&
                    loaded.SaveDelayMs==15 && new Station(s.Store,dll,loaded).Queues().Limit==6,"設定保存");
                var legacyPath=Path.Combine(dir,"legacy.json");
                Json.Save(legacyPath,new {Parallelism=3,MaxBytes=2L<<30,InspectWarning=16});
                var legacy=StationOptions.Load(legacyPath);
                Check(legacy.Parallelism==9 && legacy.PerCameraParallelism==3 && legacy.MaxBytes==2L<<30 && legacy.InspectWarning==16,"舊排程設定遷移");
                var run=new ReplaySource(s,new Layout{Frames=3,Rows=1,Columns=1},SampleInputs(1,1500),false,"UI 排程");
                while(!run.Done)run.Step();
                warning.Text="5";Press(w,"SaveSchedule");Check(message.Text.Contains("失敗") && Json.Load<StationOptions>(path).InspectWarning==3,"忙碌時誤套用");
                Page(w,0);var footer=Ui<TextBlock>(w,"Queues");
                Pump(()=>footer.Text.Contains("運算 2/2") && footer.Text.Contains("排隊 1") && footer.Text.Contains("積壓"),"監控顯示");
                Render(w,"UI-inspection-schedule");
                Wait(()=>{foreach(var call in dll.Calls.Values)FinishFrame(call);return s.Queues().Jobs==0;},"UI 排程清空");
                Saved(s);Page(w,2);
                var archived=s.Store.Read(run.Id).Cameras.Single().InspectionSchedule.Single(x=>x.Frame==3);
                Pump(()=>Ui<TextBox>(w,"HistorySnapshot").Text.Contains(archived.ToString()) && archived.InspectorCall>=1,
                    "歷史幅號、實例、呼叫序號與時間");
            }
            finally{w.Close();}
            Console.WriteLine("PASS WPF-SCHEDULE: settings validated, persisted and loaded; busy change blocked; monitor showed 2 running / 1 queued; history showed frame timing.");
            SensorInspectionOverlap();
        }

        static void SensorInspectionOverlap()
        {
            string dir=Fixture("sensor-inspection");
            var profile=new DeviceProfile();
            profile.TrayStart.Mode=TrayStartMode.SensorDI;
            foreach(var c in profile.Cameras)
            {
                c.Server="board"+c.Id;c.Ccf=Path.Combine(dir,c.Server+".ccf");File.WriteAllText(c.Ccf,"offline");
            }
            profile.Wheel.SetCompare=true;profile.Save(Path.Combine(dir,"devices.json"));
            string parameters=PlanFixtures(),master=Path.Combine(dir,"master.json");
            Json.Save(master,new Layout{Frames=40,Cameras=new[]{Plan(1,"全幅",parameters),Plan(2,"全幅",parameters)}});
            var dll=new FrameGate();
            var station=new Station(new Archive(Path.Combine(dir,"history")),dll);
            var rig=new BurstFixture(120);
            var w=new MainWindow(station,dir){ShowInTaskbar=false,ShowActivated=false,CreateRig=()=>rig};
            w.Show();
            try
            {
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                Page(w,0);Ui<ComboBox>(w,"CaptureSource").SelectedIndex=1;
                var mode=Ui<ComboBox>(w,"Mode");
                Check(mode.IsEnabled,"設備檢測模式無法選取");mode.SelectedIndex=1;
                Press(w,"StartDevice");Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("下一盤已就緒"),"DI 就緒");
                Action edge=()=>{rig.Sensor(false);rig.Sensor(true);};
                edge();Pump(()=>rig.WheelTriggers==1,"DI A 拍攝");
                string a=station.Current.Id;
                rig.CompareLines(1,20000);rig.CompareLines(2,20000);
                Pump(()=>station.Current.Closed && dll.Calls.Count==6,"A 拍滿、兩機各三幅仍運算");
                edge();Pump(()=>rig.WheelTriggers==2,"DI B 不等 A 結算");
                string b=station.Current.Id;
                rig.CompareLines(1,500);rig.CompareLines(2,500);
                foreach(int cam in new[]{1,2})FinishFrame(dll.Get(a,cam,1));
                foreach(int cam in new[]{1,2})dll.Get(b,cam,1);
                Check(a!=b && station.Previous.Id==a && station.Queues().Cameras.All(c=>c.Running==3),"DI 雙盤歸屬或每機名額");
                Action drain=()=>Wait(()=>{
                    foreach(var call in dll.Calls.Values)FinishFrame(call,call.Job.TrayId==b?1000:0);
                    return station.Queues().Jobs==0;
                },"DI 檢測積壓清空");
                drain();rig.CompareLines(2,19500);rig.CompareLines(1,19500);drain();Saved(station);
                foreach(var id in new[]{a,b})
                {
                    var tray=station.Store.Read(id);
                    Check(tray.FrameOnly && !tray.CaptureOnly && tray.Config.DeviceSettings.TrayStart.Mode==TrayStartMode.SensorDI &&
                        tray.Cameras.All(c=>c.CompleteFrames==40 && c.Inspections.Count==40 &&
                            c.Inspections.All(f=>f.Outcome.ObjectCount==(id==b?1000:0)+100*c.Id+f.Frame)),"DI 工作回傳串盤");
                }
                Check(rig.WheelTriggers==2 && station.Store.Search("").Count()==2,"DI 重複開盤");
                StopDeviceAndWait(w);
                Console.WriteLine("PASS SENSOR-OVERLAP: two simulated DI edges through WPF equipment mode, A={0} B={1}, 2x40 frames per tray, B1 ran on both cameras before A4. All 160 tray-coded outcomes matched.",a,b);
            }
            finally{w.Close();}
        }
        static void FullSizeSchedule()
        {
            StartLargeApplication();
            string sample=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","..","samples","三機16384x20000"));
            var files=Enumerable.Range(1,3).Select(cam=>Path.Combine(sample,"CAM"+cam+".tif")).ToArray();
            var hashes=files.Select((path,i)=>LargeHash(path,i+1,1)).ToArray();
            var dll=new FrameGate();
            var station=new Station(new Archive(Fixture("history")),dll);
            var w=new MainWindow(station,Fixture("settings")){ShowInTaskbar=false,ShowActivated=false};
            w.Show();
            try
            {
                Page(w,1);w.ChooseFiles=(filter,many)=>new[]{Path.Combine(sample,"主配方.json")};Press(w,"OpenMasterButton");
                Page(w,0);w.ChooseFiles=(filter,many)=>files;Press(w,"ImagesButton");
                Pump(()=>Ui<TextBlock>(w,"SourceStatus").Text.Contains("3 支") && Ui<Button>(w,"TriggerButton").IsEnabled,"載入三機原圖",LargeTimeout);
                Ui<ComboBox>(w,"Mode").SelectedIndex=1;Press(w,"TriggerButton");
                Pump(()=>Ui<TextBlock>(w,"Queues").Text.Contains("待檢幅數積壓"),"全尺寸監控積壓",LargeTimeout);
                var q=station.Queues();
                Check(q.Running==9 && q.Queued>=1 && q.Cameras.All(c=>c.Running==3) && q.Warning.Contains("積壓"),"全尺寸未出現三機各三幅積壓");
                Console.WriteLine("FULL monitor: running={0}, queued={1}, warning={2}",q.Running,q.Queued,q.Warning);
                Render(w,"full-size-pressure");
                int received=0;
                Action<Func<Job,bool>> finish=eligible=>{
                    foreach(var call in dll.Calls.Values.Where(c=>eligible(c.Job)))
                    {
                        var j=call.Job;
                        for(int y=0;y<j.Pixels.Height;y++)
                        {
                            int offset=y*j.Pixels.Stride+1,line=j.SendStart+y;
                            Check(j.Pixels.Bytes[offset]==(byte)line && j.Pixels.Bytes[offset+1]==(byte)(line>>8) &&
                                j.Pixels.Bytes[offset+2]==j.Camera,"逐幅送檢像素行號或相機標記錯誤");
                        }
                        GateDetector.Call removed;
                        dll.Calls.TryRemove(j.Key,out removed);FinishFrame(call);received++;
                    }
                };
                string a=station.Current.Id;
                Pump(()=>{
                    finish(j=>j.Frame<37);
                    return station.Current.Closed && dll.Calls.Count==9 && station.Queues().Queued==3 &&
                        Ui<Button>(w,"TriggerButton").IsEnabled;
                },"A 各機 37–39 幅仍在算、40 幅排隊時允許新觸發",LargeTimeout);
                Press(w,"TriggerButton");
                Pump(()=>station.Current.Id!=a && station.View(()=>station.Current.Cameras.All(c=>c.CompleteFrames>=1)),"B 三機收圖",LargeTimeout);
                string b=station.Current.Id;
                finish(j=>j.TrayId==a && j.Frame==37);
                Pump(()=>dll.Calls.Values.Count(c=>c.Job.TrayId==b && c.Job.Frame==1)==3,"B 三機首幅獲得名額",LargeTimeout);
                Check(dll.Calls.Values.Count(c=>c.Job.TrayId==a)==6 && station.Previous.Id==a &&
                    station.Queues().Cameras.All(c=>c.Running==3),"A 與 B 未同時運算或超額");
                Console.WriteLine("FULL overlap A={0}, B={1}: each camera held A38/A39, started B1 ahead of A40; 9 active total.",a,b);
                Render(w,"full-size-overlap");
                Pump(()=>{
                    finish(j=>true);
                    return station.HasSaveFailure || (station.Current.Closed && station.Unsaved.Length==0);
                },"全尺寸兩盤 240 幅回傳與保存",LargeTimeout);
                Check(!station.HasSaveFailure && received==240 && station.Queues().Jobs==0,"全尺寸送檢未完成");
                Check(station.Store.Search("").Count()==2,"兩次觸發盤數");
                foreach(var id in new[]{a,b})
                {
                    var tray=station.Store.Read(id);
                    Check(tray.Slots.Count==90 && tray.Slots.All(s=>s.State=="未檢測") && tray.Config.Columns==9 && tray.Config.Rows==10,"全尺寸逐幅結果誤套片位");
                    foreach(var c in tray.Cameras)
                    {
                        Check(c.CompleteFrames==40 && c.Inspections.Count==40 && c.InspectionSchedule.Count==40 &&
                            c.Inspections.All(f=>f.Outcome.ObjectCount==c.Id*100+f.Frame) &&
                            c.Inspections.Single(f=>f.Verdict=="NG").Frame==17,"全尺寸逐幅歸屬");
                        var hash=LargeHash(station.Store.FileFor(id,c.Image),c.Id,1);
                        Check(hash==hashes[c.Id-1],"全尺寸 TIFF 像素不同");
                        Console.WriteLine("PASS FULL-SCHEDULE {0} CAM{1}: 40/40, frame 17 NG, SHA256={2}",id,c.Id,hash);
                    }
                }
                Console.WriteLine("PASS FULL-SCHEDULE: two 9x10 trays, three 16384x20000 inputs each, 240 inspected submissions with overlap markers, six pixel-exact TIFFs.");
            }
            finally{w.Close();}
        }
    }
}
