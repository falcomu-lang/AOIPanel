using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static readonly string[] TimingStages={"snap","frames","pending"};
        sealed class HeldSnapRig : BurstFixture
        {
            readonly bool hold;
            public HeldSnapRig(bool hold):base(120){this.hold=hold;}
            public override void BeginCamera(int camera,int count,Action<int,long?,long?> received)
            {
                base.BeginCamera(camera,count,received);
                if(hold && camera==2)Thread.Sleep(60000);
            }
        }
        static void TimingWriter(string stage)
        {
            string inputs=PlanFixtures(),dir=Fixture("timing-crash");
            var store=new Archive(dir);
            var station=new Station(store);
            var profile=new DeviceProfile();
            profile.TrayStart.Mode=stage=="snap"?TrayStartMode.CameraInput:TrayStartMode.SensorDI;
            profile.TrayStart.Camera=2;profile.Wheel.SetCompare=true;
            foreach(var c in profile.Cameras){c.Server="test"+c.Id;c.Ccf=Path.Combine(inputs,c.Server+".ccf");File.WriteAllText(c.Ccf,"fixture");}
            var layout=new Layout{DeviceSettings=profile,Clock="Encoder",Frames=40,FrameHeight=500,
                Cameras=new[]{Plan(1,"全幅",inputs),Plan(2,"頭尾",inputs)}};
            var rig=new HeldSnapRig(stage=="snap");
            var transport=new DeviceTransport(rig,profile);
            if(stage=="pending")store.BeforeBurstWrite=()=>Thread.Sleep(60000);
            var session=new SaperaSession(station,transport,2,()=>new TriggerSettings{Layout=layout,CaptureOnly=true,
                ExternalId=stage,Cameras=layout.Cameras.Select(c=>new InputCamera{CameraId=c.Camera,Format=PixelFormats.Gray8,Width=120}).ToArray()});
            session.Start();
            if(stage=="snap")rig.Edge(2);else{rig.Sensor(false);rig.Sensor(true);}
            Wait(()=>station.View(()=>station.Current!=null),"受理盤號");
            string id=station.Current.Id;
            if(stage!="snap")
            {
                Wait(()=>Volatile.Read(ref rig.WheelTriggers)==1,"雙機啟動完成");
                rig.CompareLines(1,stage=="frames"?20000:500);
                if(stage=="frames")rig.CompareLines(2,500);
            }
            if(stage!="pending")
            {
                string path=store.FileFor(id,"burst.json");
                Wait(()=>{
                    if(!File.Exists(path))return false;
                    try
                    {
                        using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                        using(var r=new StreamReader(f))
                        {
                            var trace=Json.Read<BurstCheckpoint>(r.ReadToEnd()).Trace;
                            return stage=="snap"?trace.Cameras[1].SnapCallMs.HasValue:
                                trace.Cameras[0].LastFrameMs.HasValue && trace.Cameras[1].FirstFrameMs.HasValue;
                        }
                    }
                    catch(FileNotFoundException){return false;}
                    catch(IOException ex) when((ex.HResult&65535)==32){return false;}
                },"等待指定時序成功保存");
            }
            HaltWriter(id,"burst-"+stage);
            GC.KeepAlive(session);
        }
        static void InterruptedTimingWindow()
        {
            var store=new Archive(Fixture("timing-crash"));
            foreach(string stage in TimingStages)
            {
                var start=TestProcess("--timing-writer="+stage);start.RedirectStandardError=true;
                using(var process=Process.Start(start))
                {
                    try
                    {
                        Wait(()=>process.HasExited || File.Exists(Receipt("burst-"+stage)),"中斷時序檢查點 "+stage,25000);
                        if(process.HasExited)throw new Exception("時序寫入程序異常退出 "+stage+"　"+process.StandardError.ReadToEnd());
                    }
                    finally{if(!process.HasExited)process.Kill();Check(process.WaitForExit(8000),"停止時序寫入程序");}
                }
            }
            var w=new MainWindow(new Station(store),Fixture("timing-crash-settings")){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                Page(w,2);
                foreach(string stage in TimingStages)
                {
                    string id=File.ReadAllText(Receipt("burst-"+stage));
                    Ui<TextBox>(w,"Query").Text=id;Press(w,"SearchButton");
                    var detail=Ui<TextBox>(w,"RecoveryDetail");
                    Pump(()=>detail.Text.StartsWith(id) && detail.Text.Contains("最後已保存的開盤時序"),"中斷盤查回已存時序 "+id);
                    var report=store.Recover(id);
                    Check(detail.Text.Replace("\r\n","\n")==report.Describe().Replace("\r\n","\n"),"歷史與中斷盤時序不符 "+id);
                    var trace=report.Burst;var a=trace.Cameras[0];var b=trace.Cameras[1];
                    Check(!report.Ready && trace.Source.Contains(stage=="snap"?"CAM 2 外部觸發":"Sensor DI") &&
                        DateTimeOffset.TryParse(trace.EdgeTime,out _) && trace.Describe().Contains("實體首行同步待上機確認"),"來源／時間或發布資格錯誤");
                    if(stage=="snap")Check(a.SnapReturnMs>=a.SnapCallMs && b.SnapCallMs.HasValue && !b.SnapReturnMs.HasValue &&
                        !a.FirstFrameMs.HasValue && !b.FirstFrameMs.HasValue,"中斷的 Snap 被當作成功");
                    else if(stage=="frames")Check(a.LastFrameMs>=a.FirstFrameMs && b.FirstFrameMs>=b.SnapCallMs &&
                        !b.LastFrameMs.HasValue && report.Cameras[0].Valid.Sum(v=>v.Count)==20000 && report.Cameras[1].Valid.Sum(v=>v.Count)==500,"首末幅或有效行歸屬不符");
                    else Check(!a.SnapCallMs.HasValue && !b.SnapCallMs.HasValue && trace.DiSample.Contains("有效邊緣 1 次") &&
                        report.Cameras[0].Valid.Sum(v=>v.Count)==500,"時序未寫入時的受理紀錄或有效行遺失");
                    File.WriteAllText(Path.Combine(root,"timing-crash-"+stage+".txt"),report.Describe());
                    Console.WriteLine("PASS INTERRUPTED TIMING "+stage+" "+id+": opened by ID in WPF; source, saved timestamps, unknown fields and valid rows verified.");
                }
                string frames=File.ReadAllText(Receipt("burst-frames")),other=File.ReadAllText(Receipt("burst-snap"));
                string current=store.FileFor(frames,"burst.json");
                var original=File.ReadAllBytes(current);
                try
                {
                    File.Copy(store.FileFor(other,"burst.json"),current,true);
                    var restored=store.Recover(frames);
                    Check(restored.TimingIssue?.Contains("前一版")==true && restored.Burst.Source.Contains("Sensor DI") &&
                        restored.Cameras[0].Valid.Sum(v=>v.Count)==20000,"異盤時序污染或影像還原失敗");
                    Console.WriteLine("PASS TIMING FALLBACK: foreign tray checkpoint rejected; previous same-tray checkpoint and 20000 CAM1 rows recovered.");
                }
                finally{File.WriteAllBytes(current,original);}
            }
            finally{w.Close();}
        }
    }
}
