using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void DiskWindow()
        {
            var archive=new Archive(Fixture("disk-window"));
            const long floor=12000;
            var station=new Station(archive,null,new StationOptions{MinFreeDiskBytes=floor});
            long free=long.MaxValue/2;
            station.FreeDiskBytes=()=>Interlocked.Read(ref free);
            var allow=new ManualResetEventSlim(false);int writing=0;
            archive.BeforeTiffWrite=cam=>{
                if(Interlocked.Increment(ref writing)==1 && !allow.Wait(20000))throw new TimeoutException("寫檔閘門");
            };
            var w=new MainWindow(station,Fixture("disk-data")){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                OpenSmallSamples(w);
                var cfg=new Layout();var inputs=SampleInputs(3).Select(i=>i.Settings).ToArray();
                long incoming=Station.TrayDiskBytes(cfg,inputs);
                var mixed=new[]{new InputCamera{Width=113,Format=PixelFormats.Gray8},new InputCamera{Width=87,Format=PixelFormats.Bgr24}};
                long gray=Station.TrayDiskBytes(cfg,mixed);mixed[1].Format=PixelFormats.Gray8;
                Check(gray>Station.TrayDiskBytes(cfg,mixed) && incoming>Station.TrayDiskBytes(cfg,inputs.Take(2).ToArray()),"格式或相機數量未納入");
                var ready=Ui<TextBlock>(w,"NextReady");var button=Ui<Button>(w,"TriggerButton");
                Interlocked.Exchange(ref free,incoming+floor-1);
                Pump(()=>!button.IsEnabled && ready.Text.Contains("尚缺 1 位元組") && Ui<TextBlock>(w,"DiskStatus").Text.Contains("合計需") && Ui<TextBlock>(w,"DiskStatus").Text.Contains("可用"),"預估少一 byte 應阻擋");
                Interlocked.Increment(ref free);Pump(()=>button.IsEnabled,"剛好能收一盤");Press(w,"TriggerButton");
                Pump(()=>Volatile.Read(ref writing)>0 && !button.IsEnabled && !Ui<Button>(w,"ReplayTrigger").IsEnabled,"前盤待寫時擋第二盤");
                long outstanding=station.NextDisk(incoming).Outstanding;
                Check(outstanding>0 && outstanding<incoming,"已寫入的行資料被重複預留");
                try{new ReplaySource(station,cfg,SampleInputs(3),true,"B-blocked");throw new Exception("第二盤不應受理");}
                catch(InvalidOperationException ex){Check(ex.Message.Contains("磁碟空間不足"),"拒絕原因 "+ex.Message);}
                string first=station.Current.Id;Render(w,"UI-storage-budget");
                Interlocked.Exchange(ref free,incoming+floor-1);allow.Set();
                Pump(()=>station.Unsaved.Length==0 && !button.IsEnabled,"第一盤完成且空間仍不足");
                Check(archive.Read(first).Cameras.Count==3 && station.NextDisk(incoming).Outstanding==0,"第一盤未完成或預留未釋放");
                Interlocked.Increment(ref free);Pump(()=>button.IsEnabled,"釋放空間後再接新盤");
                Press(w,"TriggerButton");Pump(()=>station.Current.Id!=first && station.Unsaved.Length==0,"第二盤正常封存");
                Check(archive.Search("").Count()==2,"受理盤數錯誤");
                Console.WriteLine("PASS DISK-WPF: incoming {0} bytes, floor {1}, prior outputs {2}; exact boundary, both trigger buttons, refused overlap, first saved, subsequent tray saved.",incoming,floor,outstanding);
            }
            finally{allow.Set();w.Close();}
        }

        static void DiskHardwareWindow()
        {
            var dir=Fixture("disk-rig");var profile=new DeviceProfile();var plan=PlanFixtures();
            foreach(var cam in profile.Cameras)
            {
                cam.Server="fixture"+cam.Id;cam.Ccf=Path.Combine(dir,cam.Server+".ccf");File.WriteAllText(cam.Ccf,"test");
            }
            profile.Wheel.SetCompare=true;profile.Save(Path.Combine(dir,"devices.json"));
            var cfg=new Layout{MasterName="磁碟三機",Cameras=Enumerable.Range(1,3).Select(c=>Plan(c,"全幅",plan)).ToArray()};
            string master=Path.Combine(dir,"master.json");Json.Save(master,cfg);
            var station=new Station(new Archive(Fixture("disk-rig-history")));long free=0;
            station.FreeDiskBytes=()=>Interlocked.Read(ref free);
            var rig=new FixtureRig();var w=new MainWindow(station,dir){ShowInTaskbar=false,ShowActivated=false,CreateRig=()=>rig};
            w.Show();
            try
            {
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                Page(w,0);Ui<ComboBox>(w,"CaptureSource").SelectedIndex=1;Press(w,"StartDevice");
                var ready=Ui<TextBlock>(w,"NextReady");
                Pump(()=>ready.Text.Contains("磁碟空間不足"),"實機入口空間警示");
                var inputs=SampleInputs(3);
                Action fire=()=>{
                    foreach(int c in new[]{1,2,3})rig.Edge(c);
                    for(int i=0;i<3;i++)rig.Pixels(i+1,0,inputs[i].Image);
                };
                fire();
                Check(station.Current==null && rig.WheelTriggers==0 && station.RecentEvents.Any(e=>e.Contains("觸發遭阻擋") && e.Contains("磁碟空間不足")),"低空間觸發了米輪或已開盤");
                Interlocked.Exchange(ref free,long.MaxValue/2);Pump(()=>ready.Text.Contains("下一盤已就緒"),"空間恢復後實機就緒");
                fire();Pump(()=>station.Current!=null && station.Unsaved.Length==0,"同一連線空間恢復後存盤");
                Check(rig.WheelTriggers==1 && station.Store.Search("").Single().Cameras.Count==3,"實機入口恢復後盤數或米輪次數錯誤");
                VerifyMonitorDuringWrite(w,station,rig,inputs);
                Console.WriteLine("PASS DISK-RIG: three armed cameras, low space rejected external pulse with zero wheel actions; same connection recovered and saved one tray.");
            }
            finally{w.Close();}
        }

        static void VerifyMonitorDuringWrite(MainWindow w,Station station,FixtureRig rig,ReplayInput[] inputs)
        {
            using(var entered=new ManualResetEventSlim(false))
            using(var release=new ManualResetEventSlim(false))
            {
                int refreshes=0;var timer=new Stopwatch();
                station.Store.BeforeRowFlush=cam=>{
                    if(cam!=1)return;
                    entered.Set();
                    if(!release.Wait(6000))throw new TimeoutException("監控未能在行紀錄寫完前更新");
                };
                foreach(int cam in new[]{1,2,3})rig.Edge(cam);
                string id=station.Current.Id;
                var receiving=Task.Run(()=>rig.Pixels(1,0,inputs[0].Image));
                try
                {
                    Check(entered.Wait(3000),"未進入 CAM1 行紀錄");
                    timer.Start();
                    w.MonitorTrace=name=>{if(name=="refresh-done")refreshes++;};
                    Pump(()=>refreshes>=3 && Ui<TextBlock>(w,"MonitorTiming").Text.Contains(id),"CAM1 落盤中實機監控持續刷新",2500);
                    timer.Stop();
                    Check(!receiving.IsCompleted && station.ReceivedThrough(id,1)==0,"未落盤的幅被顯示為已收");
                }
                finally
                {
                    w.MonitorTrace=null;release.Set();receiving.GetAwaiter().GetResult();
                    station.Store.BeforeRowFlush=null;
                }
                for(int cam=2;cam<=3;cam++)rig.Pixels(cam,0,inputs[cam-1].Image);
                Pump(()=>station.Unsaved.Length==0,"解除磁碟閘門後完成");
                var t=station.Store.Read(id);
                foreach(var c in t.Cameras)Check(Raster.Load(station.Store.FileFor(id,c.Image)).Bytes.SequenceEqual(inputs[c.Id-1].Image.Bytes),"閘門復歸後像素錯誤");
                Console.WriteLine("PASS LIVE MONITOR: {0} WPF refreshes in {1} ms during held CAM1 flush; committed cursor stayed zero, three saved camera images byte-matched.",refreshes,timer.ElapsedMilliseconds);
            }
        }

        const int SoakInterval=12000,SoakOffers=30;
        sealed class Offer
        {
            internal int Index;
            internal string Id,Error;
            internal long Dispatch,Decision;
            internal readonly long[] ReceiveMs=new long[3];
            internal readonly string[] Hashes=new string[3];
            internal string Tag=>"SOAK-"+Index.ToString("00");
        }
        static int SoakPhase(long ms)=>(int)Math.Min(2,ms/(SoakInterval*(SoakOffers/3)));
        static void FeedSoakCamera(Station station,Offer o,int camera,Layout cfg,int width)
        {
            var strip=new Raster(width,cfg.FrameHeight,PixelFormats.Gray8);
            using(var hash=SHA256.Create())
            {
                for(int frame=0;frame<cfg.Frames;frame++)
                {
                    int start=frame*strip.Height;
                    // Encode tray, camera and absolute row. Hash every byte actually submitted.
                    for(int y=0;y<strip.Height;y++)
                    {
                        int offset=y*strip.Stride;
                        strip.Bytes[offset]=(byte)o.Index;strip.Bytes[offset+1]=(byte)camera;
                        strip.Bytes[offset+2]=(byte)(start+y);strip.Bytes[offset+3]=(byte)((start+y)>>8);
                        strip.Bytes[offset+width-1]=(byte)(camera+o.Index+start+y);
                    }
                    hash.TransformBlock(strip.Bytes,0,strip.Bytes.Length,null,0);
                    var call=Stopwatch.StartNew();station.Receive(o.Id,camera,start,strip);
                    o.ReceiveMs[camera-1]=Math.Max(o.ReceiveMs[camera-1],call.ElapsedMilliseconds);
                }
                hash.TransformFinalBlock(new byte[0],0,0);
                o.Hashes[camera-1]=BitConverter.ToString(hash.Hash);
            }
        }
        static void StorageSoak()
        {
            StartLargeApplication();Samples.CreateSmall(Fixture("samples"));
            const int width=16384;
            var cfg=Samples.FullLayout();
            var inputs=Enumerable.Range(1,3).Select(c=>new InputCamera{Width=width,Format=PixelFormats.Gray8,CameraId=c,
                RecipePath=Path.Combine(root,"samples","CAM"+c+".json")}).ToArray();
            var store=new Archive(Fixture("soak-history"));
            var station=new Station(store,null,new StationOptions{MaxResidentTrays=2,MaxBytes=3L<<30});
            var w=new MainWindow(station,Fixture("soak-ui")){ShowInTaskbar=false,ShowActivated=false};w.Show();
            var clock=new Stopwatch();var offers=Enumerable.Range(0,SoakOffers).Select(i=>new Offer{Index=i}).ToArray();
            store.BeforeRowFlush=c=>{if(c==1 && SoakPhase(clock.ElapsedMilliseconds)==1)Thread.Sleep(60);};
            store.BeforeTiffWrite=c=>{if(SoakPhase(clock.ElapsedMilliseconds)==1)Thread.Sleep(9000);};
            var pulseGap=new long[3];var resident=new int[3];var memory=new long[3];long lastPulse=0;
            var timeline=new List<string>{"time_ms,event,resident_or_frames"};
            Action<string,int> mark=(name,value)=>timeline.Add(clock.ElapsedMilliseconds+","+name+","+value);
            var refreshGap=new long[3];var progressing=new int[3];long lastRefresh=0;
            var view=(MonitorViewModel)w.DataContext;
            w.MonitorTrace=name=>{
                int frames=-1;
                if(name=="refresh-done")
                {
                    long now=clock.ElapsedMilliseconds;int phase=SoakPhase(now);
                    refreshGap[phase]=Math.Max(refreshGap[phase],now-lastRefresh);lastRefresh=now;
                    frames=view.Cameras.Sum(c=>int.TryParse(c.Count.Split(' ')[0],out int count)?count:0);
                    if(frames>0 && frames<cfg.Frames*3)progressing[phase]++;
                }
                mark(name,frames);
            };
            var process=Process.GetCurrentProcess();
            var heartbeat=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
            heartbeat.Tick+=(s,e)=>{
                long now=clock.ElapsedMilliseconds;int phase=SoakPhase(now);
                pulseGap[phase]=Math.Max(pulseGap[phase],now-lastPulse);lastPulse=now;
                mark("heartbeat",0);
                resident[phase]=Math.Max(resident[phase],station.Unsaved.Length);
                mark("sample-done",resident[phase]);
                process.Refresh();memory[phase]=Math.Max(memory[phase],process.PrivateMemorySize64);
            };
            try
            {
                clock.Start();heartbeat.Start();
                var drive=Task.Factory.StartNew(()=>{
                    var pending=new List<Task>();
                    foreach(var offer in offers)
                    {
                        int delay=(int)(offer.Index*(long)SoakInterval-clock.ElapsedMilliseconds);
                        if(delay>0)Thread.Sleep(delay);
                        offer.Dispatch=clock.ElapsedMilliseconds;
                        pending.Add(Task.Run(()=>{
                            try{offer.Id=station.Trigger(cfg,inputs,true,offer.Tag,sealPrevious:false);}
                            catch(InvalidOperationException ex){offer.Error=ex.Message;}
                            offer.Decision=clock.ElapsedMilliseconds;
                            if(offer.Id==null)return;
                            var cameras=Enumerable.Range(1,3).Select(c=>Task.Run(()=>FeedSoakCamera(station,offer,c,cfg,width))).ToArray();
                            Task.WaitAll(cameras);station.Seal(offer.Id);
                        }));
                    }
                    Task.WaitAll(pending.ToArray());
                },TaskCreationOptions.LongRunning);
                Pump(()=>drive.IsCompleted,"固定間隔進盤",SoakInterval*SoakOffers+180000);drive.GetAwaiter().GetResult();
                Pump(()=>station.Unsaved.Length==0 || station.HasSaveFailure,"恢復並寫完受理盤",180000);heartbeat.Stop();w.MonitorTrace=null;
                File.WriteAllLines(Path.Combine(root,"soak-monitor.csv"),timeline);
                Check(!station.HasSaveFailure,"長跑寫檔失敗");
                var history=store.Search("").ToDictionary(t=>t.Id);
                var events=File.ReadAllLines(Path.Combine(store.Root,"events.jsonl")).Select(Json.Read<Dictionary<string,string>>).ToArray();
                Check(events.Count(e=>e["message"].StartsWith("收到共用觸發 "))==offers.Length &&
                    events.Count(e=>e["message"].StartsWith("觸發遭阻擋："))==offers.Count(o=>o.Id==null),"觸發或拒收事件筆數不符");
                var triggerIds=new HashSet<string>();
                var evidence=new List<string>{"phase,offer,due_ms,dispatch_ms,decision_ms,id_or_reason,cam1_max_receive_ms,cam2_max_receive_ms,cam3_max_receive_ms,max_writer_wait_ms,trigger_id"};
                var pixels=new List<string>{"offer,trigger_id,camera,width,height,complete_frames,input_sha256,decoded_tiff_sha256,archived_sha256"};
                foreach(var o in offers)
                {
                    string eventId=events.Single(e=>e["message"]=="收到共用觸發 "+o.Tag)["tray"];
                    Check(!string.IsNullOrEmpty(eventId) && triggerIds.Add(eventId),"觸發流水號遺失或重複");
                    double wait=0;
                    if(o.Id==null)
                    {
                        Check(o.Error!=null && o.Error.Contains("[MaxResidentTrays] 駐留盤數 2/2") &&
                            !history.Values.Any(t=>t.External==o.Tag),"拒絕觸發未對帳或未指出實際上限 "+o.Tag+" "+o.Error);
                        Check(events.Count(e=>e["tray"]==eventId && e["message"]=="觸發遭阻擋："+o.Error)==1,"拒絕未記錄原因");
                    }
                    else
                    {
                        var t=history[o.Id];Check(eventId==o.Id && t.External==o.Tag && t.Cameras.Count==3 && !t.Incomplete,"受理盤歸屬或缺行");
                        foreach(var c in t.Cameras)
                        {
                            Check(c.CompleteFrames==cfg.Frames && c.Spans.All(span=>span.Issue==null) && c.Spans.Sum(span=>span.Count)==cfg.TotalLines,"相機行數不符");
                            var image=Raster.Load(store.FileFor(t.Id,c.Image));
                            string decoded;
                            using(var h=SHA256.Create())decoded=BitConverter.ToString(h.ComputeHash(image.Bytes));
                            Check(image.Width==width && image.Height==cfg.TotalLines && decoded==o.Hashes[c.Id-1] &&
                                string.Equals(c.PixelSha256,decoded.Replace("-",""),StringComparison.OrdinalIgnoreCase),"存圖像素或封存指紋不符 "+o.Tag);
                            pixels.Add(string.Join(",",o.Tag,o.Id,c.Id,image.Width,image.Height,c.CompleteFrames,
                                o.Hashes[c.Id-1].Replace("-",""),decoded.Replace("-",""),c.PixelSha256));
                            wait=Math.Max(wait,c.Timing.Stages[(int)Stage.WriterQueue].Milliseconds);
                        }
                    }
                    evidence.Add(string.Join(",",SoakPhase(o.Index*(long)SoakInterval),o.Tag,o.Index*SoakInterval,o.Dispatch,o.Decision,o.Id??o.Error,
                        o.ReceiveMs[0],o.ReceiveMs[1],o.ReceiveMs[2],(long)wait,eventId));
                }
                File.WriteAllLines(Path.Combine(root,"soak-offers.csv"),evidence);
                File.WriteAllLines(Path.Combine(root,"soak-pixels.csv"),pixels);
                for(int phase=0;phase<3;phase++)
                {
                    var group=offers.Skip(phase*(SoakOffers/3)).Take(SoakOffers/3).ToArray();
                    Console.WriteLine("Monitor {0}: max completed refresh gap {1} ms, {2} updates with partial frame counts",phase,refreshGap[phase],progressing[phase]);
                    Console.WriteLine("Phase {0}: accepted {1}/{2}; max CAM1/2/3 call {3} ms; max UI pulse gap {4} ms; sampled resident {5}, private {6:F1} MiB",
                        phase,group.Count(o=>o.Id!=null),group.Length,string.Join("/",Enumerable.Range(0,3).Select(c=>group.Max(o=>o.ReceiveMs[c]))),
                        pulseGap[phase],resident[phase],memory[phase]/1048576d);
                }
                Check(refreshGap[1]<2000 && pulseGap[1]<2000 && progressing.All(n=>n>0),"慢磁碟仍有多秒監控停頓或沒有顯示收圖中進度");
                Check(history.Count==offers.Count(o=>o.Id!=null) && offers.Take(10).Any(o=>o.Id!=null) &&
                    offers.Skip(10).Take(10).Any(o=>o.Error!=null) && offers.Last().Id!=null,"正常／積壓阻擋／恢復階段未覆蓋");
                Console.WriteLine("PASS SOAK: {0} fixed-time offers, {1} accepted trays, {2} byte-verified 16384x20000 TIFFs; all rejected offers logged, queue drained.",SoakOffers,history.Count,3*history.Count);
            }
            finally{heartbeat.Stop();w.Close();process.Dispose();}
        }
    }
}
