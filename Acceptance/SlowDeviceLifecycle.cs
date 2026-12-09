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
        static void SlowDeviceLifecycleWindow()
        {
            string settings=Fixture("slow-lifecycle");
            var profile=new DeviceProfile();
            profile.TrayStart.Mode=TrayStartMode.Manual;
            var cam=profile.Cameras[0];
            cam.Server="fixture";cam.Ccf=Path.Combine(settings,"board.ccf");
            File.WriteAllText(cam.Ccf,"fixture");
            profile.Save(Path.Combine(settings,"devices.json"));
            var plan=Plan(1,"全幅",PlanFixtures());
            plan.Columns=plan.Rows=plan.ExpectedProducts=1;
            var layout=new Layout{MasterName="慢磁碟開盤及停止驗收",Frames=2,Cameras=new[]{plan}};
            string master=Path.Combine(settings,"master.json");
            Json.Save(master,layout);

            var archive=new Archive(Fixture("slow-lifecycle-history"));
            var station=new Station(archive);
            var rig=new OwnedBurstFixture(120);
            var window=new MainWindow(station,settings){ShowActivated=false,ShowInTaskbar=false,CreateRig=()=>rig};
            window.Show();
            try
            {
                Page(window,1);window.ChooseFiles=(filter,many)=>new[]{master};Press(window,"OpenMasterButton");
                Page(window,0);Ui<ComboBox>(window,"CaptureSource").SelectedIndex=1;
                Ui<TextBox>(window,"ExternalId").Text="SLOW-STOP";
                Press(window,"StartDevice");
                var ready=Ui<TextBlock>(window,"NextReady");
                var startTray=Ui<Button>(window,"ManualTrayButton");
                Pump(()=>startTray.IsEnabled,"初始化與磁碟核對");

                using(var entered=new ManualResetEventSlim())
                using(var resume=new ManualResetEventSlim())
                {
                    archive.BeforeAccept=()=>HoldDisk(entered,resume);
                    try
                    {
                        Press(window,"ManualTrayButton");
                        Pump(()=>entered.IsSet,"停在受理紀錄寫入前");
                        long maxRefresh=WaitResponsive(window,()=>ready.Text.Contains("開盤確認中") && !startTray.IsEnabled,
                            "開盤寫入等待時監控持續更新");
                        Check(station.Current==null && rig.Requests==0,"受理紀錄未寫入即開盤或啟動相機");
                        Render(window,"slow-opening");
                        Console.WriteLine("PASS SLOW OPEN: 1250 ms admission hold, max WPF refresh gap {0} ms, no Snap before acceptance.",maxRefresh);
                    }
                    finally {archive.BeforeAccept=null;resume.Set();}
                    Pump(()=>rig.Requests==1 && station.Current!=null,"已受理一盤");
                }
                string id=station.Current.Id;
                var input=new Raster(120,500,PixelFormats.Gray8);
                for(int i=0;i<input.Bytes.Length;i++)input.Bytes[i]=(byte)(i%251+1);

                using(var entered=new ManualResetEventSlim())
                using(var resume=new ManualResetEventSlim())
                {
                    archive.BeforeRowFlush=lane=>HoldDisk(entered,resume);
                    try
                    {
                        rig.Pixels(1,0,input);
                        Pump(()=>entered.IsSet,"第一幅行資料等待寫入");
                        Press(window,"StopDevice");
                        long maxRefresh=WaitResponsive(window,()=>ready.Text.Contains("停止取像中") &&
                            !Ui<Button>(window,"StartDevice").IsEnabled && !startTray.IsEnabled,
                            "慢磁碟下停止不中斷監控");
                        Check(station.ReceivedThrough(id,1)==0 && rig.Requests==1 && archive.Search("SLOW-STOP").Count()==0,
                            "等待落盤期間未保存的行或第二盤不應出現");
                        Render(window,"slow-stopping");
                        Console.WriteLine("PASS SLOW STOP: 1250 ms row hold, max WPF refresh gap {0} ms; new starts disabled during drain.",maxRefresh);
                    }
                    finally {archive.BeforeRowFlush=null;resume.Set();}
                    Pump(()=>Ui<ComboBox>(window,"CaptureSource").IsEnabled && station.Unsaved.Length==0,"停止後封存已接收的行");
                }
                var reopened=new Archive(archive.Root);
                var result=reopened.Search("SLOW-STOP").Single();
                var camera=result.Cameras.Single();
                var saved=reopened.Original(result,camera);
                Check(result.Id==id && result.Incomplete && camera.CompleteFrames==1 &&
                    camera.Spans.First().Issue==null && camera.Spans.First().Count==500 &&
                    camera.Spans.Last().Start==500 && camera.Spans.Last().Count==500 && camera.Spans.Last().Issue!=null &&
                    saved.Bytes.Take(input.Bytes.Length).SequenceEqual(input.Bytes) &&
                    saved.Bytes.Skip(input.Bytes.Length).All(b=>b==0),"停止後盤號、有效行、缺行或 TIFF 像素不符");
                Console.WriteLine("PASS SLOW STOP HISTORY: reopened {0}; all 500 received rows pixel-exact, remaining 500 preserved as a gap.",id);

                rig=new OwnedBurstFixture(120);
                Ui<TextBox>(window,"ExternalId").Text="STOP-DURING-OPEN";
                Press(window,"StartDevice");
                Pump(()=>startTray.IsEnabled,"同一視窗可重新備機");
                using(var entered=new ManualResetEventSlim())
                using(var resume=new ManualResetEventSlim())
                {
                    archive.BeforeAccept=()=>HoldDisk(entered,resume);
                    try
                    {
                        Press(window,"ManualTrayButton");
                        Pump(()=>entered.IsSet,"第二盤等待寫入受理紀錄");
                        Press(window,"StopDevice");
                        WaitResponsive(window,()=>ready.Text.Contains("停止取像中") && !startTray.IsEnabled,
                            "停止與開盤交錯時監控持續更新");
                    }
                    finally {archive.BeforeAccept=null;resume.Set();}
                    Pump(()=>Ui<ComboBox>(window,"CaptureSource").IsEnabled && station.Unsaved.Length==0,"停止中的受理盤完成封存");
                }
                var stopped=reopened.Search("STOP-DURING-OPEN").Single();
                Check(rig.Requests==0 && rig.WheelTriggers==0 && stopped.Incomplete &&
                    stopped.Cameras.Single().Spans.All(span=>span.Issue!=null),"停止後仍發出 Snap 或米輪動作，或誤把未收行當有效");
                Console.WriteLine("PASS STOP DURING OPEN: durable admitted tray retained as incomplete; zero Snap calls and wheel operations after stop.");
            }
            finally{window.Close();}
        }

        static void HoldDisk(ManualResetEventSlim entered,ManualResetEventSlim resume)
        {
            entered.Set();
            if(!resume.Wait(8000))throw new TimeoutException("等待測試放行磁碟");
        }

        static long WaitResponsive(MainWindow window,Func<bool> state,string message)
        {
            var watch=Stopwatch.StartNew();
            long last=0,longest=0;
            int refreshes=0;
            window.MonitorTrace=stage=>{
                if(stage!="refresh-done")return;
                long now=watch.ElapsedMilliseconds;
                longest=Math.Max(longest,now-last);last=now;refreshes++;
            };
            try
            {
                Pump(()=>watch.ElapsedMilliseconds>=1250 && refreshes>=3 && state(),message,3000);
                Check(longest<1250,message+"，至少一次刷新跨越整段磁碟等待");
                return longest;
            }
            finally{window.MonitorTrace=null;}
        }
    }
}
