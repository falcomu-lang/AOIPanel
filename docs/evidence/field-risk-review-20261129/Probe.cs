using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Media;
using AoiStation;

class Probe {
    static void Wait(Func<bool> f){if(!SpinWait.SpinUntil(f,10000))throw new Exception("wait failed");}
    [STAThread] static void Main(string[] args) {
        string root=Path.GetFullPath(args[0]);Directory.CreateDirectory(root);
        var archive=new Archive(Path.Combine(root,"history"));var station=new Station(archive);
        var profile=new DeviceProfile();profile.TrayStart.Mode=TrayStartMode.SensorDI;profile.Wheel.SetCompare=true;
        var cfg=new Layout{Frames=2,FrameHeight=500,DeviceSettings=profile};
        var assets=Directory.CreateDirectory(Path.Combine(root,"assets")).FullName;
        string param=Path.Combine(assets,"full.json");File.WriteAllText(param,"{}");
        if(args.Length>1)using(var stream=File.Create(Path.Combine(assets,"sample.bin")))stream.SetLength(1024L*1024*int.Parse(args[1]));
        cfg.Cameras=new[]{1,2}.Select(id=>new CameraPlan{Enabled=true,Camera=id,Columns=3,Rows=10,ExpectedProducts=30,Mode="全幅",Full=param}).ToArray();
        foreach(var cam in profile.Cameras){cam.Server="board"+cam.Id;cam.Ccf=Path.Combine(root,cam.Server+".ccf");File.WriteAllText(cam.Ccf,"test");}
        var inputs=new[]{1,2}.Select(id=>new InputCamera{CameraId=id,Width=120,Format=PixelFormats.Gray8}).ToArray();
        var fixture=Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Acceptance.exe")).GetType("Acceptance.Program+BurstFixture",true);
        var rig=(ICaptureRig)Activator.CreateInstance(fixture,new object[]{120});
        var transport=new DeviceTransport(rig,profile);
        using(var session=new SaperaSession(station,transport,2,()=>new TriggerSettings{Layout=cfg,Cameras=inputs,CaptureOnly=true,ScanEachTray=true})){
            session.Start();
            Action<string> scan=code=>typeof(SaperaSession).GetMethod("RegisterCode",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(session,new object[]{code});
            Action di=()=>{foreach(var level in new[]{false,true})fixture.GetMethod("Sensor").Invoke(rig,new object[]{level});};
            Action finish=()=>{foreach(var cam in new[]{1,2})fixture.GetMethod("CompareLines").Invoke(rig,new object[]{cam,1000});};
            scan("A");di();Wait(()=>(int)fixture.GetField("WheelTriggers").GetValue(rig)==1);
            scan("B");di();Console.WriteLine("busy event: "+station.LastEvent);
            finish();Wait(()=>!transport.InTray);
            di();Wait(()=>(int)fixture.GetField("WheelTriggers").GetValue(rig)==2);Console.WriteLine("third DI without scan: "+station.Current.External);
            finish(); Wait(()=>File.Exists(archive.FileFor(station.Current.Id,"tray.json")));
            foreach(var id in new[]{station.Previous.Id,station.Current.Id}){
                var tr=archive.Read(id);
                Console.WriteLine("assetsMiB="+(args.Length>1?args[1]:"0")+" tray "+tr.External+" edge to CAM1 Snap ms="+tr.Burst.Cameras[0].SnapCallMs);
            }
        }
        string log=Path.Combine(archive.Root,"events.jsonl");
        using(var held=new FileStream(log,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
            station.Rejected("REFUSED-WHILE-LOG-LOCKED","test-only"); Console.WriteLine("memory after reject: "+station.LastEvent);
        }
        Console.WriteLine("persistent reject found after release: "+File.ReadAllText(log).Contains("REFUSED-WHILE-LOG-LOCKED"));
        var f=(FrameInspection)typeof(FrameInspection).GetMethod("From",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{new Job{Frame=1,Pixels=new Raster(120,500,PixelFormats.Gray8)},new FrameOutcome{Pass=true,Grade="NG",Error=""},null});
        Console.WriteLine("Pass=true Grade=NG Error=empty -> "+f.Verdict);
    }
}
