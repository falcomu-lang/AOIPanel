using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        sealed class OwnedFixtureRig : FixtureRig, IOwnedCaptureStrips {}
        static void HandoffCases()
        {
            CallbackHandoff(true);
            InboxLimits();
            HandoffFaultHistory();
            AdmissionReasons();
        }
        sealed class OwnedBurstFixture : BurstFixture, IOwnedCaptureStrips
        {
            internal OwnedBurstFixture(int width):base(width){}
        }

        static void AdmissionReasons()
        {
            Samples.CreateSmall(Fixture("samples"));
            var inputs=SampleInputs(1,500);
            var cfg=new Layout{Frames=1,Columns=1,Rows=1};
            long bytes=Station.TrayBufferBytes(cfg,inputs.Select(i=>i.Settings).ToArray());
            const string trays="[MaxResidentTrays]",jobs="[MaxJobs]",memory="[MaxBytes]";
            foreach(var limits in new[]{new[]{trays},new[]{jobs},new[]{memory},new[]{trays,jobs,memory}})
            {
                var dll=new GateDetector();
                var settings=new StationOptions{MaxResidentTrays=limits.Contains(trays)?1:2,
                    MaxJobs=limits.Contains(jobs)?1:2,MaxBytes=limits.Contains(memory)?2*bytes:3*bytes};
                var station=new Station(new Archive(Fixture("capacity-"+string.Join("-",limits).Replace("[","").Replace("]",""))),dll,settings);
                var a=new ReplaySource(station,cfg,inputs,false,"A");a.Step();dll.Get(a.Id,1,1);
                string issue=station.CapacityIssue(bytes);
                Check(issue!=null && new[]{trays,jobs,memory}.Where(issue.Contains).SequenceEqual(limits),"容量歸因 "+issue);
                if(limits.Contains(trays))Check(issue.Contains("駐留盤數 1/1"),issue);
                if(limits.Contains(jobs))Check(issue.Contains("未完成檢測幅數 1/1"),issue);
                if(limits.Contains(memory))Check(issue.Contains((bytes+2*inputs[0].Image.Bytes.LongLength)+"/"+settings.MaxBytes+"，本次需要 "+bytes),issue);
                try{new ReplaySource(station,cfg,inputs,true,"拒收測試");throw new Exception("容量滿載時仍開盤");}
                catch(InvalidOperationException ex){Check(ex.Message==issue,"顯示與觸發當下拒收原因不同");}
                var events=File.ReadAllLines(Path.Combine(station.Store.Root,"events.jsonl")).Select(Json.Read<Dictionary<string,string>>).ToArray();
                string rejected=events.Single(e=>e["message"]=="收到共用觸發 拒收測試")["tray"];
                Check(events.Count(e=>e["tray"]==rejected && e["message"]=="觸發遭阻擋："+issue)==1,"無法依觸發 ID 對帳");
                dll.Drain(station);Saved(station);Check(station.CapacityIssue(bytes)==null,"釋放後容量未復歸");
                var b=new ReplaySource(station,cfg,inputs,true,"B");b.Step();Saved(station);
                Console.WriteLine("PASS LIMIT "+rejected+" "+issue);
            }
        }

        static void InboxLimits()
        {
            foreach(bool limitBytes in new[]{false,true})
            using(var held=new ManualResetEventSlim())
            using(var resume=new ManualResetEventSlim())
            {
                string failure=null;var delivered=new List<int>();
                using(var inbox=new CaptureInbox(new long[]{limitBytes?6:100,10,10},new[]{limitBytes?4:2,2,2},s=>failure=s))
                {
                    inbox.Post(1,4,"0",()=>{held.Set();resume.Wait();delivered.Add(0);});
                    try
                    {
                        Check(held.Wait(3000),"交圖執行緒未啟動");
                        inbox.Post(1,2,"4",()=>delivered.Add(1));
                        inbox.Post(2,4,"0",()=>delivered.Add(2));
                        inbox.Post(1,1,"6",()=>delivered.Add(3));
                        Check(failure!=null && failure.Contains(limitBytes?"[CaptureBytes] 6/6":"[CaptureEntries] 2/2"),"交接無滿載原因 "+failure);
                    }
                    finally{resume.Set();}
                }
                Check(delivered.SequenceEqual(new[]{0,1,2}),"停止時漏交、插隊或交付已拒絕的項目");
                Console.WriteLine("PASS INBOX "+failure);
            }
        }

        static void HandoffFaultHistory()
        {
            var dir=PlanFixtures();var profile=new DeviceProfile();var rig=new OwnedFixtureRig();
            profile.Wheel.SetCompare=true;
            foreach(var cam in profile.Cameras)
            {
                cam.Server="fixture"+cam.Id;cam.Ccf=Path.Combine(dir,cam.Server+".ccf");File.WriteAllText(cam.Ccf,"fixture");
            }
            var layout=new Layout{Frames=1,Cameras=profile.Cameras.Select(c=>Plan(c.Id,"全幅",dir)).ToArray()};
            var inputs=profile.Cameras.Select(c=>new InputCamera{CameraId=c.Id,Width=120,Format=PixelFormats.Gray8}).ToArray();
            var station=new Station(new Archive(Fixture("overflow-history")));
            var transport=new DeviceTransport(rig,profile);
            string id,reason;
            using(var entered=new ManualResetEventSlim())
            using(var resume=new ManualResetEventSlim())
            using(var session=new SaperaSession(station,transport,3,()=>new TriggerSettings{Layout=layout,Cameras=inputs,CaptureOnly=true}))
            {
                station.Store.BeforeRowFlush=c=>{if(c==1){entered.Set();if(!resume.Wait(5000))throw new TimeoutException("CAM1");}};
                session.Start();
                for(int c=1;c<=3;c++)rig.Edge(c);
                rig.Pixels(1,0,Lines(120,250,9));
                try
                {
                    Check(entered.Wait(5000),"CAM1 寫盤閘門未啟動");id=station.Current.Id;
                    for(int y=0;y<129;y++)rig.Pixels(2,y,Lines(120,1,y));
                    reason=transport.Fault;
                    Check(reason!=null && reason.Contains("CAM 2 起行 128") && reason.Contains("[CaptureEntries] 128/128"),"未記錄交接拒收位置 "+reason);
                }
                finally{resume.Set();}
            }
            Saved(station);
            var record=station.Store.Read(id);
            Check(record.Incomplete && record.Cameras.Single(c=>c.Id==2).Spans.All(s=>s.Issue==reason) &&
                File.ReadAllLines(Path.Combine(station.Store.Root,"events.jsonl")).Any(l=>l.Contains(id) && l.Contains(reason)),
                "交接滿載未保留缺行與故障原因");
            Console.WriteLine("PASS INBOX HISTORY "+id+" "+reason);
            // A producer can now discover overflow while the shared edge is still being accepted.
            // No wheel preset may be issued for that already-faulted capture.
            var pendingRig=new OwnedFixtureRig();
            using(var pending=new DeviceTransport(pendingRig,profile))
            using(var accepting=new ManualResetEventSlim())
            using(var release=new ManualResetEventSlim())
            {
                pending.Triggered+=b=>{accepting.Set();if(!release.Wait(5000))throw new TimeoutException("blocked trigger");};
                pending.Arm(layout,inputs);pending.Start(layout.Clock);pendingRig.Edge(1);
                try
                {
                    Check(accepting.Wait(5000),"共用開盤未進入");
                    for(int y=0;y<128;y++)pendingRig.Pixels(1,y,Lines(120,1,y));
                    Check(pending.Fault?.Contains("[CaptureEntries] 128/128")==true,"開盤時未偵測交接滿載");
                }
                finally{release.Set();pending.Stop();}
                Check(pendingRig.WheelTriggers==0,"交接已滿載仍寫入米輪");
            }
            Console.WriteLine("PASS INBOX EDGE: overflow during shared edge admission, zero wheel presets.");
        }

        static void CallbackHandoff(bool buffered)
        {
            const int width=16384, height=500, pitch=width+16;
            string dir=PlanFixtures();
            var profile=new DeviceProfile();
            foreach(var cam in profile.Cameras)
            {
                cam.Server="fixture"+cam.Id;cam.Ccf=Path.Combine(dir,cam.Server+".ccf");File.WriteAllText(cam.Ccf,"fixture");
            }
            var layout=new Layout{Frames=1,FrameHeight=height,Cameras=Enumerable.Range(1,3).Select(c=>Plan(c,"全幅",dir)).ToArray()};
            var inputs=profile.Cameras.Select(c=>new InputCamera{CameraId=c.Id,Format=PixelFormats.Gray8,Width=width}).ToArray();
            var station=new Station(new Archive(Fixture("callback-history")));
            var rig=buffered?new OwnedFixtureRig():new FixtureRig();
            var transport=new DeviceTransport(rig,profile);
            var originals=Enumerable.Range(1,3).Select(c=>Lines(width,height,c*37)).ToArray();
            using(var session=new SaperaSession(station,transport,3,()=>new TriggerSettings{Layout=layout,Cameras=inputs,CaptureOnly=true}))
            using(var csv=new StreamWriter(Path.Combine(root,"callback-times.csv")))
            {
                csv.WriteLine("trial,camera,width,height,native_pitch,release_ms,callback_ms,returned_while_cam1_held");
                session.Start();
                for(int trial=1;trial<=3;trial++)
                using(var held=new ManualResetEventSlim())
                using(var resume=new ManualResetEventSlim())
                using(var others=new CountdownEvent(2))
                {
                    station.Store.BeforeRowFlush=c=>{if(c==1){held.Set();if(!resume.Wait(10000))throw new TimeoutException("CAM1 journal");}};
                    for(int c=1;c<=3;c++)rig.Edge(c);
                    Wait(()=>station.View(()=>station.Current!=null && !station.Current.Closed),"open callback test tray");
                    string id=station.Current.Id;
                    var releaseMs=new double[3];var returnMs=new double[3];var early=new bool[3];
                    Func<int,Task> notify=camera=>Task.Factory.StartNew(()=>{
                        int lane=camera-1;
                        var native=new byte[height*pitch];
                        for(int y=0;y<height;y++)Buffer.BlockCopy(originals[lane].Bytes,y*width,native,y*pitch,width);
                        var pin=GCHandle.Alloc(native,GCHandleType.Pinned);
                        var sw=Stopwatch.StartNew();
                        try
                        {
                            if(camera!=1)others.Signal();
                            Raster.DeliverMono8(pin.AddrOfPinnedObject(),width,height,pitch,0,(offset,pixels)=>rig.Pixels(camera,offset,pixels));
                        }
                        finally{pin.Free();releaseMs[lane]=sw.Elapsed.TotalMilliseconds;}
                        returnMs[lane]=sw.Elapsed.TotalMilliseconds;early[lane]=!resume.IsSet;
                        Array.Clear(native,0,native.Length);
                    },TaskCreationOptions.LongRunning);
                    var first=notify(1);
                    Task[] rest=null;
                    try
                    {
                        Check(held.Wait(5000),"CAM1 never entered journal");
                        rest=new[]{notify(2),notify(3)};
                        Check(others.Wait(5000),"CAM2/3 did not start");
                        Thread.Sleep(1200);
                    }
                    finally{resume.Set();first.GetAwaiter().GetResult();if(rest!=null)Task.WaitAll(rest);}
                    Saved(station);
                    var tray=station.Store.Read(id);
                    Check(!tray.Incomplete && tray.Cameras.Count==3,"交接測試缺少相機或掃描行");
                    foreach(var cam in tray.Cameras)
                    {
                        int i=cam.Id-1;
                        Check(Raster.Load(station.Store.FileFor(id,cam.Image)).Bytes.SequenceEqual(originals[i].Bytes),"reused buffer corrupted CAM "+cam.Id);
                        csv.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2},{3},{4},{5:F3},{6:F3},{7}",trial,cam.Id,width,height,pitch,releaseMs[i],returnMs[i],early[i]));
                        if(cam.Id>1)Check(early[i]==buffered && (buffered?returnMs[i]<1000:returnMs[i]>=1100),"CAM "+cam.Id+" unexpected callback latency "+returnMs[i]);
                    }
                    Console.WriteLine("CAM1 journal held 1200 ms; CAM2/3 callback return {0:F3}/{1:F3} ms; three TIFFs matched.",returnMs[1],returnMs[2]);
                }
            }
            Console.WriteLine("PASS CALLBACK: three trials; native buffers overwritten after each callback, nine TIFFs compared.");
        }
    }
}
