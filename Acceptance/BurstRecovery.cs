using System;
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
        sealed class EncoderFailure : WheelRegisters
        {
            public override void SetEncoder(int v){throw new IOException("測試寫入失敗");}
        }
        sealed class InterruptedStartRig : BurstFixture
        {
            internal readonly EncoderFailure Registers=new EncoderFailure();
            internal readonly bool FailSnap;
            internal int Armed,StoppedCameras,StopCalls;
            internal Action<int,long?,long?> LateFrame;
            internal InterruptedStartRig(bool failSnap):base(120){FailSnap=failSnap;}
            public override void BeginCamera(int camera,int count,Action<int,long?,long?> frame)
            {
                if(camera==2 && FailSnap)throw new IOException("測試啟動失敗");
                base.BeginCamera(camera,count,frame);Armed++;
                if(camera==1)
                {
                    LateFrame=frame;
                    if(FailSnap)CompareLines(1,500);
                }
            }
            public override void TriggerWheel(WheelDevice w,Action<string> written=null)
            {WheelTriggers++;w.ApplyPreset(Registers,written);}
            public override void Stop()
            {
                StoppedCameras=Armed;Armed=0;
                Interlocked.Increment(ref StopCalls);
            }
        }
        static void BurstRecoveryWindow()
        {
            var dir=Fixture("burst-recovery");
            var paths=PlanFixtures();
            var profile=new DeviceProfile();
            foreach(var c in profile.Cameras){c.Server="test"+c.Id;c.Ccf=Path.Combine(dir,c.Server+".ccf");File.WriteAllText(c.Ccf,"offline");}
            profile.TrayStart.Mode=TrayStartMode.Manual;
            profile.Wheel.SetCompare=true;profile.Wheel.SetEncoder=true;
            profile.Wheel.Compare=127;profile.Wheel.Encoder=33;profile.Save(Path.Combine(dir,"devices.json"));
            var cfg=new Layout{MasterName="雙機開盤復原",FrameHeight=500,Frames=40,Clock="Encoder",
                Cameras=new[]{Plan(1,"頭尾",paths),Plan(2,"全幅",paths)}};
            string master=Path.Combine(dir,"master.json");Json.Save(master,cfg);
            var station=new Station(new Archive(Path.Combine(dir,"history")));
            var w=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                Page(w,0);Ui<ComboBox>(w,"CaptureSource").SelectedIndex=1;
                foreach(bool failSnap in new[]{true,false})
                {
                    var broken=new InterruptedStartRig(failSnap);
                    w.CreateRig=()=>broken;Press(w,"StartDevice");
                    Pump(()=>Ui<Button>(w,"ManualTrayButton").IsEnabled,"故障案例已備機");
                    var late=broken.PendingDelivery();Press(w,"ManualTrayButton");
                    // No Dispatcher pump: startup rollback must work without a monitor tick.
                    Check(SpinWait.SpinUntil(()=>Volatile.Read(ref broken.StopCalls)>0,5000),"未自主停拍");
                    Pump(()=>broken.Disposed && station.Current.Closed && station.Unsaved.Length==0,"故障盤封存與釋放");
                    var tray=station.Store.Read(station.Current.Id);var trace=tray.Burst;
                    string reason=failSnap?"CAM 2 啟動 Snap 失敗":"Encoder=33 寫入失敗";
                    Check(broken.StopCalls==1 && broken.StoppedCameras==(failSnap?1:2) && broken.Armed==0,"部分啟動停機數量");
                    Check(tray.Incomplete && trace.Failure.Contains(reason) && trace.StopOutcome.Contains("停止呼叫完成") &&
                        Ui<TextBlock>(w,"NextReady").Text.Contains(reason),"取像錯誤未保留");
                    foreach(var c in tray.Cameras)
                    {
                        int valid=failSnap && c.Id==1?500:0;
                        Check(c.CompleteFrames==valid/500 && c.Spans.Where(s=>s.Issue==null).Sum(s=>s.Count)==valid &&
                            c.Spans.Where(s=>s.Issue!=null && s.Issue.Contains(reason)).Sum(s=>s.Count)==20000-valid,"故障盤有效行與缺行不符");
                        if(valid>0)
                        {
                            var partial=Raster.Load(station.Store.FileFor(tray.Id,c.Image));
                            for(int y=0;y<valid;y++)for(int x=0;x<120;x++)
                                if(partial.Bytes[y*partial.Stride+x]!=BurstFixture.Pixel(c.Id,x,y))throw new Exception("故障前已交付的影像改變");
                        }
                    }
                    Check(failSnap?broken.WheelTriggers==0 && trace.Cameras[1].SnapError!=null:
                        broken.Registers.Writes.SequenceEqual(new[]{"C 127"}) && trace.Cameras.All(c=>c.SnapError==null) &&
                        trace.WheelAction.Contains("Compare=127 呼叫成功") && trace.WheelAction.Contains(reason),"未正確歸屬設備失敗");
                    Page(w,2);Ui<TextBox>(w,"Query").Text=tray.Id;Press(w,"SearchButton");
                    Pump(()=>Ui<TextBox>(w,"HistoryBurst").Text==trace.Describe(),"故障盤歷史原因");
                    Page(w,0);var good=new BurstFixture(120);w.CreateRig=()=>good;Press(w,"StartDevice");
                    Pump(()=>Ui<Button>(w,"ManualTrayButton").IsEnabled,"故障後重新備機");Press(w,"ManualTrayButton");
                    Pump(()=>good.WheelTriggers==1,"復原盤啟動");
                    var recoveryId=station.Current.Id;Check(recoveryId!=tray.Id,"復原盤號重複");
                    broken.LateFrame(1,null,null);late(1,0,new Raster(120,500,PixelFormats.Gray8));
                    good.CompareLines(1,20000);good.CompareLines(2,20000);
                    Pump(()=>station.Current.Closed && station.Unsaved.Length==0,"復原盤封存");
                    var recovered=station.Store.Read(recoveryId);
                    Check(!recovered.Incomplete && recovered.Cameras.All(c=>c.CompleteFrames==40) && recovered.Slots.Count==60,"復原盤完整性");
                    foreach(var c in recovered.Cameras)
                    {
                        var image=Raster.Load(station.Store.FileFor(recoveryId,c.Image));
                        for(int y=0;y<20000;y++)for(int x=0;x<120;x++)
                            if(image.Bytes[y*image.Stride+x]!=BurstFixture.Pixel(c.Id,x,y))throw new Exception("延遲像素混入復原盤");
                    }
                    File.WriteAllText(Path.Combine(dir,tray.Id+".txt"),tray.Id+Environment.NewLine+trace.Describe());
                    Console.WriteLine("PASS START RECOVERY "+reason+" "+tray.Id+" -> "+recoveryId+
                        ": stopped "+broken.StoppedCameras+" armed cameras once; valid rows CAM1/CAM2 "+
                        (failSnap?"500/0":"0/0")+", missing rows "+(failSnap?"19500/20000":"20000/20000")+"; 2 x 40 recovery frames pixel-exact.");
                    StopDeviceAndWait(w);
                }
            }
            finally{w.Close();}
        }
    }
}
