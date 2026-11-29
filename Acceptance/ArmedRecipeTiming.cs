using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void CheckAssetLocked(string path)
        {
            try {using(File.OpenWrite(path)){}}
            catch(IOException ex) when((ex.HResult & 65535)==32){return;}
            throw new Exception("已備妥的附件仍可寫入 "+path);
        }
        static void ArmedRecipeGuards()
        {
            var archive=new Archive(Fixture("armed-guard-history"));
            var detector=new GateDetector();
            var station=new Station(archive,detector);
            var transport=new Transport();
            Func<string,TriggerSettings> settings=name=>{
                string dir=Fixture("armed-guard-"+name);
                string parameter=Path.Combine(dir,"parameters.json");
                File.WriteAllText(parameter,"{}");
                File.WriteAllText(Path.Combine(dir,"template.bin"),name);
                return new TriggerSettings{ExternalId=name,Cameras=new[]{new InputCamera{CameraId=1,Width=120,Format=PixelFormats.Gray8}},
                    Layout=new Layout{Frames=1,FrameHeight=500,Overlap=0,Cameras=new[]{new CameraPlan{Camera=1,Enabled=true,Mode="全幅",Full=parameter}}}};
            };
            var a=settings("A");
            var b=settings("B");
            var image=new Raster(120,500,PixelFormats.Gray8);
            string first,second,assetA,assetB;
            using(var session=new SaperaSession(station,transport,1,()=>a))
            {
                session.Start();
                string cache=Path.Combine(archive.Root,RecipePackages.CacheFolder);
                assetA=Directory.GetFiles(cache,"template.bin",SearchOption.AllDirectories).Single();
                CheckAssetLocked(assetA);
                string extra=Path.Combine(Path.GetDirectoryName(assetA),"unexpected.bin");
                File.WriteAllText(extra,"test");
                try {transport.Edge(0);throw new Exception("清單增加附件卻開盤");}
                catch(InvalidDataException ex) when(ex.Message.Contains("CAM 1") && ex.Message.Contains("配方資源")){}
                Check(station.Current==null && station.LastEvent.Contains("遭阻擋"),"未記錄配方異動拒收");
                File.Delete(extra);
                transport.Edge(0);
                first=station.Current.Id;
                transport.Deliver(0,image);
                transport.Confirm(500);
                var pending=detector.Get(first,1,1);
                session.ReplaceNext(b);
                assetB=Directory.GetFiles(cache,"template.bin",SearchOption.AllDirectories).Single(path=>path!=assetA);
                CheckAssetLocked(assetA);
                CheckAssetLocked(assetB);
                transport.Edge(500);
                second=station.Current.Id;
                Check(first!=second && station.Current.External=="B","A 待檢時 B 未能開盤");
                transport.Deliver(500,image);
                transport.Confirm(1000);
                var next=detector.Get(second,1,1);
                Check(!pending.Complete.Task.IsCompleted,"A 應仍在運算");
                next.Complete.SetResult(Empty(next.Job));
                pending.Complete.SetResult(Empty(pending.Job));
                Saved(station);
                using(File.OpenWrite(assetA)){}
                CheckAssetLocked(assetB);
            }
            var savedA=archive.Read(first);
            var savedB=archive.Read(second);
            foreach(var tray in new[]{savedA,savedB})
            {
                var recipe=ReplayInput.History(archive,tray)[0].Settings.Archived;
                string folder=Path.GetDirectoryName(recipe.ParameterPath(recipe.Stages.Keys.Single()));
                Check(File.ReadAllText(Path.Combine(folder,"template.bin"))==tray.External,"歷史附件版本錯盤");
            }
            File.WriteAllText(assetB,"X");
            using(var session=new SaperaSession(station,new Transport(),1,()=>b))
            {
                try {session.ArmNext();throw new Exception("損壞附件已備妥");}
                catch(InvalidDataException ex) when(ex.Message.Contains("雜湊")){}
            }
            try {ReplayInput.History(archive,savedB);throw new Exception("損壞附件仍可回放");}
            catch(InvalidDataException ex) when(ex.Message.Contains("雜湊")){}
            using(File.OpenWrite(assetB)){}
            ArmedRecipeTimeout(a);
            Console.WriteLine("PASS ARMED-GUARDS: extra file rejected, armed files write-protected, B started while A pending, both historical revisions restored, tampering blocked re-arm and replay, handles released.");
        }
        sealed class LateRecipeReader : IDetector
        {
            internal readonly System.Threading.Tasks.TaskCompletionSource<bool> Finish=new System.Threading.Tasks.TaskCompletionSource<bool>();
            public string Version=>"late-template-reader";
            public void ValidateRecipe(int camera,Recipe snapshot){}
            public async System.Threading.Tasks.Task<Reply> InspectAsync(Job job,System.Threading.CancellationToken cancel)
            {
                await Finish.Task.ConfigureAwait(false);
                return Empty(job);
            }
        }
        static void ArmedRecipeTimeout(TriggerSettings settings)
        {
            var archive=new Archive(Fixture("armed-timeout-history"));
            var detector=new LateRecipeReader();
            var station=new Station(archive,detector,new StationOptions{TimeoutMs=600});
            var transport=new Transport();
            string asset;
            using(var session=new SaperaSession(station,transport,1,()=>settings))
            {
                session.Start();
                asset=Directory.GetFiles(Path.Combine(archive.Root,RecipePackages.CacheFolder),"template.bin",SearchOption.AllDirectories).Single();
                transport.Scan(new Raster(120,500,PixelFormats.Gray8));
                Wait(()=>station.Queues().TimedOutRunning==1,"測試呼叫未逾時");
                Saved(station);
            }
            try {CheckAssetLocked(asset);}
            finally {detector.Finish.TrySetResult(true);}
            Wait(()=>{
                try {using(File.OpenWrite(asset)){} return true;}
                catch(IOException ex) when((ex.HResult & 65535)==32){return false;}
            },"遲回呼叫已退出，附件仍未釋放");
            Console.WriteLine("PASS ARMED-TIMEOUT: tray saved and session stopped with detector still running; template write denied until late return.");
        }
        static void ArmedRecipeTiming()
        {
            using(var csv=new StreamWriter(Path.Combine(root,"snap.csv"),false))
            {
                csv.WriteLine("assetMiB,tray,barcode,id,armMs,acceptedMs,cam1SnapMs,cam2SnapMs");
                foreach(int mib in new[]{0,32})
                {
                    string dir=Fixture("timing-"+mib);
                    var archive=new Archive(Path.Combine(dir,"history"));
                    var station=new Station(archive);
                    var profile=new DeviceProfile();
                    profile.TrayStart.Mode=TrayStartMode.SensorDI;
                    profile.Wheel.SetCompare=true;
                    var assets=Directory.CreateDirectory(Path.Combine(dir,"assets")).FullName;
                    string parameter=Path.Combine(assets,"full.json");
                    File.WriteAllText(parameter,"{}");
                    using(var file=File.Create(Path.Combine(assets,"sample.bin")))file.SetLength(mib*1024L*1024);
                    foreach(var camera in profile.Cameras)
                    {
                        camera.Server="board"+camera.Id;
                        camera.Ccf=Path.Combine(dir,camera.Server+".ccf");
                        File.WriteAllText(camera.Ccf,"offline");
                    }
                    var layout=new Layout{Frames=2,FrameHeight=500,DeviceSettings=profile,Cameras=new[]{1,2}.Select(id=>
                        new CameraPlan{Enabled=true,Camera=id,Columns=3,Rows=10,ExpectedProducts=30,Mode="全幅",Full=parameter}).ToArray()};
                    var settings=new TriggerSettings{Layout=layout,CaptureOnly=true,ScanEachTray=true,
                        Cameras=new[]{1,2}.Select(id=>new InputCamera{CameraId=id,Width=120,Format=PixelFormats.Gray8}).ToArray()};
                    var rig=new BurstFixture(120);
                    var transport=new DeviceTransport(rig,profile);
                    using(var session=new SaperaSession(station,transport,2,()=>settings))
                    {
                        var watch=Stopwatch.StartNew();
                        session.Start();
                        watch.Stop();
                        // Removing the live parameter also proves every trigger uses the armed revision.
                        File.Move(parameter,parameter+".moved");
                        for(int n=1;n<=7;n++)
                        {
                            string code="T-"+mib+"-"+n;
                            session.RegisterCode(code);
                            rig.Sensor(false);
                            rig.Sensor(true);
                            Wait(()=>rig.WheelTriggers==n,"DI 未啟動雙機 "+station.LastEvent);
                            rig.CompareLines(1,1000);
                            rig.CompareLines(2,1000);
                            Wait(()=>!transport.InTray,"取像未完成");
                            string id=station.Current.Id;
                            Wait(()=>File.Exists(archive.FileFor(id,"tray.json")),"封存未完成");
                            Saved(station);
                            var tray=archive.Read(id);
                            Check(tray.External==code && tray.Slots.Count==60 && tray.Cameras.Count==2 &&
                                tray.Cameras.All(c=>c.CompleteFrames==2),"盤號／盤面／收幅有誤");
                            var replay=ReplayInput.History(archive,tray);
                            for(int i=0;i<2;i++)
                            {
                                var raster=replay[i].Image;
                                Check(raster.Height==1000 && raster.Width==120,"TIFF 尺寸");
                                for(int y=0;y<1000;y++)
                                    for(int x=0;x<120;x++)
                                        Check(raster.Bytes[y*raster.Stride+x]==BurstFixture.Pixel(i+1,x,y),"TIFF 像素");
                            }
                            var trace=tray.Burst;
                            Check(trace.AcceptedMs.HasValue && trace.Cameras.All(c=>c.SnapCallMs>=trace.AcceptedMs),"啟拍時序缺漏");
                            csv.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2},{3},{4:F3},{5:F3},{6:F3},{7:F3}",
                                mib,n,code,id,watch.Elapsed.TotalMilliseconds,trace.AcceptedMs,trace.Cameras[0].SnapCallMs,trace.Cameras[1].SnapCallMs));
                            csv.Flush();
                        }
                    }
                }
            }
            Console.WriteLine("PASS ARMED-TIMING: 14 DI trays, 28 TIFFs, per-camera Snap times and archived recipe replay.");
        }
    }
}
