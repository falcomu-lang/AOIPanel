using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void DiskWriteStallWindow(bool realThreshold=false)
        {
            var dir=Fixture("write-stall-settings");
            var profile=new DeviceProfile();
            profile.TrayStart.Mode=TrayStartMode.Manual;profile.Wheel.SetCompare=true;
            foreach(var device in profile.Cameras.Take(2))
            {
                device.Server="fixture"+device.Id;
                device.Ccf=Path.Combine(dir,device.Server+".ccf");File.WriteAllText(device.Ccf,"offline");
            }
            profile.Save(Path.Combine(dir,"devices.json"));
            var layout=new Layout{MasterName="雙機長時間寫入阻塞驗收",Frames=2,
                Cameras=Enumerable.Range(1,2).Select(camera=>Plan(camera,"全幅",PlanFixtures())).ToArray()};
            foreach(var plan in layout.Cameras)plan.Columns=plan.Rows=plan.ExpectedProducts=1;
            string recipe=Path.Combine(dir,"master.json");Json.Save(recipe,layout);
            var archive=new Archive(Fixture("write-stall-history"));
            if(!realThreshold)archive.WriteAlertAfter=TimeSpan.FromSeconds(2);
            var station=new Station(archive);
            var rig=new OwnedBurstFixture(120);
            var w=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false,CreateRig=()=>rig};
            string trayId;
            var first=StallPixels(67);var second=StallPixels(139);var other=StallPixels(211);
            var ready=Ui<TextBlock>(w,"NextReady");
            var alert=Ui<TextBlock>(w,"DiskWriteAlert");
            var start=Ui<Button>(w,"StartDevice");
            var trigger=Ui<Button>(w,"ManualTrayButton");
            var list=Ui<ComboBox>(w,"HistoryList");
            w.Show();
            try
            {
                Page(w,1);w.ChooseFiles=(filter,multi)=>new[]{recipe};Press(w,"OpenMasterButton");
                Page(w,0);Ui<ComboBox>(w,"CaptureSource").SelectedIndex=1;Press(w,"StartDevice");
                Pump(()=>trigger.IsEnabled,"等待雙機可取像");Press(w,"ManualTrayButton");
                Pump(()=>rig.WheelTriggers==1,"第一盤開盤");
                rig.CompareLines(2,1000);rig.CompareLines(1,1000);
                Pump(()=>station.Current.Closed && station.Unsaved.Length==0,"先留一盤可查詢的正常 TIFF");
                string earlier=station.Current.Id;
                Pump(()=>trigger.IsEnabled,"下一盤可取像");Press(w,"ManualTrayButton");
                Pump(()=>rig.WheelTriggers==2,"受測盤已開盤");trayId=station.Current.Id;
                rig.Pixels(1,0,first);
                Pump(()=>station.ReceivedThrough(trayId,1)==500,"CAM 1 第一幅已保存");

                using(var rowEntered=new ManualResetEventSlim())
                using(var rowRelease=new ManualResetEventSlim())
                using(var tiffEntered=new ManualResetEventSlim())
                using(var tiffRelease=new ManualResetEventSlim())
                {
                    // No time limit: the test itself releases each write after verifying responsiveness.
                    archive.BeforeRowFlush=camera=>{if(camera==2){rowEntered.Set();rowRelease.Wait();}};
                    archive.BeforeTiffWrite=camera=>{if(camera==2){tiffEntered.Set();tiffRelease.Wait();}};
                    try
                    {
                        rig.Pixels(2,0,other);
                        Pump(()=>rowEntered.IsSet,"CAM 2 寫入被扣住");
                        rig.Pixels(1,500,second);
                        Pump(()=>alert.IsVisible && alert.Text.Contains(trayId) && alert.Text.Contains("CAM 2　保存行紀錄　原圖行 0–499"),
                            "受測盤的 CAM 2 行紀錄逾時",24000);
                        var rejected=Task.Run(()=>{
                            try{station.Trigger(layout,Array.Empty<InputCamera>(),true,"DURING-STALL");return false;}
                            catch(InvalidOperationException e){return e.Message.Contains(trayId) && e.Message.Contains("CAM 2");}
                        });
                        Pump(()=>rejected.IsCompleted,"磁碟逾時應立即擋住新盤");
                        Check(rejected.GetAwaiter().GetResult(),"磁碟逾時時仍有開盤路徑");
                        Press(w,"StopDevice");
                        Page(w,2);Ui<TextBox>(w,"Query").Text=earlier;Press(w,"SearchButton");
                        Pump(()=>((string)list.SelectedItem)?.StartsWith(earlier)==true,"行寫入卡住，可查較早的盤");
                        Page(w,0);
                        long rowGap=WaitResponsive(w,()=>alert.IsVisible && ready.Text.Contains("停止取像中") &&
                            !start.IsEnabled && !trigger.IsEnabled,"行寫入卡住時監控仍可操作");
                        Check(station.ReceivedThrough(trayId,1)==500 && station.ReceivedThrough(trayId,2)==0 && rig.WheelTriggers==2 &&
                            !archive.Search(trayId).Any(),"逾時資料提前發布或未讀佇列被改寫");
                        Render(w,"write-stall-rows");
                        Console.WriteLine("PASS WRITE STALL ROWS {0}: CAM 2 rows 0–499, old tray search and Stop worked; next trigger refused; refresh gap {1} ms.",trayId,rowGap);

                        rowRelease.Set();
                        Pump(()=>tiffEntered.IsSet,"行寫入復歸後進入 TIFF 寫入",24000);
                        Pump(()=>alert.IsVisible && alert.Text.Contains(trayId) && alert.Text.Contains("CAM 2　保存影像　CAM2.tif"),
                            "同一盤 CAM 2 TIFF 寫入逾時",24000);
                        long tiffGap=WaitResponsive(w,()=>alert.IsVisible && !start.IsEnabled && !trigger.IsEnabled,
                            "TIFF 卡住時監控仍可操作");
                        Check(File.Exists(archive.FileFor(trayId,"CAM1.tif")) && !archive.Search(trayId).Any(),"CAM 2 未落盤時已發布");
                        Render(w,"write-stall-tiff");
                        Console.WriteLine("PASS WRITE STALL TIFF {0}: CAM2.tif, refresh gap {1} ms; manifest still unpublished.",trayId,tiffGap);
                    }
                    finally
                    {
                        archive.BeforeRowFlush=null;archive.BeforeTiffWrite=null;
                        rowRelease.Set();tiffRelease.Set();
                        Page(w,0);
                        if(Ui<Button>(w,"StopDevice").IsEnabled)Press(w,"StopDevice");
                        Pump(()=>station.Unsaved.Length==0 && Ui<ComboBox>(w,"CaptureSource").IsEnabled,"釋放後完成封存",24000);
                    }
                }
                Pump(()=>!alert.IsVisible && start.IsEnabled,"自動復歸後可重新備機");
                rig=new OwnedBurstFixture(120);Press(w,"StartDevice");Pump(()=>trigger.IsEnabled,"重新備機後可開新盤");
                Press(w,"ManualTrayButton");Pump(()=>rig.WheelTriggers==1,"復歸後的新盤");
                Check(station.Current.Id!=trayId,"復歸仍沿用舊盤 ID");
                rig.CompareLines(1,1000);rig.CompareLines(2,1000);
                Pump(()=>station.Unsaved.Length==0 && station.Current.Closed,"新盤正常封存");
                StopDeviceAndWait(w);
            }
            finally{w.Close();}

            var reopened=new Archive(archive.Root);var recovered=reopened.Search(trayId).Single();
            var cam1=recovered.Cameras.Single(c=>c.Id==1);var cam2=recovered.Cameras.Single(c=>c.Id==2);
            var pixels1=reopened.Original(recovered,cam1);var pixels2=reopened.Original(recovered,cam2);
            Check(recovered.Incomplete && cam1.CompleteFrames==2 && cam2.CompleteFrames==1 &&
                cam2.Spans.First().Start==0 && cam2.Spans.First().Count==500 && cam2.Spans.First().Issue==null &&
                cam2.Spans.Last().Start==500 && cam2.Spans.Last().Count==500 && cam2.Spans.Last().Issue!=null &&
                pixels1.Bytes.SequenceEqual(first.Bytes.Concat(second.Bytes)) &&
                pixels2.Bytes.Take(other.Bytes.Length).SequenceEqual(other.Bytes) && pixels2.Bytes.Skip(other.Bytes.Length).All(b=>b==0),
                "復歸後行表、已排隊像素或空行不符");
            var reader=new MainWindow(new Station(reopened),dir){ShowActivated=false,ShowInTaskbar=false};
            reader.Show();
            try
            {
                Page(reader,2);Ui<TextBox>(reader,"Query").Text=trayId;Press(reader,"SearchButton");
                Pump(()=>((string)Ui<ComboBox>(reader,"HistoryList").SelectedItem)?.StartsWith(trayId)==true,"重開依受測盤號查詢");
                Ui<ComboBox>(reader,"HistoryCamera").SelectedIndex=1;
                Pump(()=>Ui<TextBox>(reader,"HistorySnapshot").Text.Contains("幅 2　500–999"),"重開顯示 CAM 2 缺行");
                Render(reader,"write-stall-history");
            }
            finally{reader.Close();}
            Console.WriteLine("PASS WRITE STALL RECOVERY {0}: reopened, pixel-exact CAM1 1000 rows, CAM2 500 rows and a 500-line gap; subsequent tray saved; threshold {1}s.",
                trayId,archive.WriteAlertAfter.TotalSeconds);
        }

        static Raster StallPixels(int seed)
        {
            var r=new Raster(120,500,PixelFormats.Gray8);
            for(int i=0;i<r.Bytes.Length;i++)r.Bytes[i]=(byte)(1+(seed+i*7)%251);
            return r;
        }
    }
}
