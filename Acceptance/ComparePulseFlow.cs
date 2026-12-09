using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void ComparePulseWindow()
        {
            var dir=Fixture("compare-pulses");
            var inputs=PlanFixtures();
            var cfg=new Layout{MasterName="雙機 Compare 首行",Clock="Encoder",FrameHeight=500,Frames=40,
                Cameras=new[]{Plan(1,"頭尾",inputs),Plan(2,"全幅",inputs)}};
            var master=Path.Combine(dir,"master.json");Json.Save(master,cfg);
            var store=new Archive(Path.Combine(dir,"history"));
            var results=new Dictionary<string,string>();
            var profile=new DeviceProfile();
            profile.Wheel.SetCompare=true;profile.Wheel.SetEncoder=true;
            profile.Save(Path.Combine(dir,"devices.json"));
            var station=new Station(store);
            var w=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false};
            w.CreateRig=()=>{throw new Exception("模擬器意外開啟硬體");};
            w.Show();
            try
            {
                Pump(()=>w.IsLoaded,"Compare 視窗");
                Page(w,1);w.ChooseFiles=(filter,multiple)=>new[]{master};Press(w,"OpenMasterButton");
                foreach(var mode in new[]{TrayStartMode.SensorDI,TrayStartMode.CameraInput})
                {
                    OpenSettings(w,"相機設定");
                    Ui<ComboBox>(w,"TrayStartSource").SelectedIndex=(int)mode;
                    Ui<ComboBox>(w,"StartCamera").SelectedIndex=1;Press(w,"SaveDevices");
                    Page(w,0);Ui<ComboBox>(w,"CaptureSource").SelectedIndex=2;
                    Press(w,"StartDevice");
                    long next=127;
                    foreach(bool late in new[]{false,true})
                    {
                        Pump(()=>Ui<Button>(w,"ManualTrayButton").IsEnabled && Ui<CheckBox>(w,"LateCameraTwo").IsEnabled,"Compare 備機");
                        Ui<CheckBox>(w,"LateCameraTwo").IsChecked=late;
                        string prior=station.Current?.Id;
                        Press(w,"ManualTrayButton");
                        Pump(()=>station.Current!=null && station.Current.Id!=prior && station.Current.Closed && station.Unsaved.Length==0,"Compare 封存");
                        var tray=store.Read(station.Current.Id);var trace=tray.Burst;
                        Check(!tray.Incomplete && tray.Config.Columns==6 && tray.Config.Rows==10 && tray.Slots.Count==60 &&
                            tray.Cameras.All(c=>c.CompleteFrames==40) && trace?.Cameras.Length==2 && trace.Simulated,"40/40 盤快照");
                        Check(trace.Source.Contains(mode==TrayStartMode.SensorDI?"Sensor DI":"CAM 2 外部觸發") &&
                            DateTimeOffset.TryParse(trace.EdgeTime,out var edge) && trace.AcceptedMs>=0 &&
                            trace.WheelReturnMs.HasValue && trace.WheelAction.Contains("Compare=") && trace.WheelAction.Contains("Encoder="),"開盤或米輪時間");
                        foreach(var camera in trace.Cameras)
                        {
                            long first=next+(late && camera.Camera==2?1:0);
                            Check(camera.FirstCompare==first && camera.LastCompare==first+19999 &&
                                camera.SnapCallMs>=trace.AcceptedMs && camera.SnapReturnMs>=camera.SnapCallMs &&
                                camera.FirstFrameMs>=camera.SnapCallMs && camera.LastFrameMs>=camera.FirstFrameMs,"逐機回呼或脈波序號");
                            var file=tray.Cameras.Single(c=>c.Id==camera.Camera).Image;
                            var image=Raster.Load(store.FileFor(tray.Id,file));
                            Check(image.Height==20000 && image.Width==120,"測試圖尺寸");
                            for(int y=0;y<image.Height;y++)
                            {
                                int offset=y*image.Stride;
                                Check(BitConverter.ToInt64(image.Bytes,offset)==first+y && image.Bytes[offset+8]==camera.Camera,"TIFF 行與實際 Compare 不符 "+y);
                            }
                        }
                        string verdict=late?"CAM 2 比 CAM 1 晚 1 行":"模擬首行一致（差 0 行）";
                        Check(trace.Describe().Contains(verdict),"模擬判定");
                        results.Add(tray.Id,verdict);
                        File.WriteAllText(Path.Combine(dir,tray.Id+".txt"),tray.Id+Environment.NewLine+trace.Describe());
                        Console.WriteLine("PASS COMPARE "+mode+" "+tray.Id+": 40+40 frames, first pulses "+
                            trace.Cameras[0].FirstCompare+"/"+trace.Cameras[1].FirstCompare+", 40000 decoded row markers, "+verdict);
                        next+=late?20001:20000;
                    }
                    StopDeviceAndWait(w);
                }
            }
            finally{w.Close();}
            var reopened=new MainWindow(new Station(new Archive(store.Root)),dir){ShowActivated=false,ShowInTaskbar=false};
            reopened.Show();
            try
            {
                Page(reopened,2);
                foreach(var item in results)
                {
                    Ui<TextBox>(reopened,"Query").Text=item.Key;Press(reopened,"SearchButton");
                    var trace=store.Read(item.Key).Burst;
                    Pump(()=>Ui<TextBox>(reopened,"HistoryBurst").Text==trace.Describe(),"重開後依盤號查時序 "+item.Key);
                    Check(trace.Describe().Contains(item.Value) && trace.Describe().Contains("實體首行同步待上機確認"),"實體同步標示");
                }
                Console.WriteLine("PASS COMPARE HISTORY: all four tray IDs reopened and queried in WPF.");
            }
            finally{reopened.Close();}
        }
    }
}
