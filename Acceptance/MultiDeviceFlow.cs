using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using AoiStation;
using CameraCaptureApp.Models;
using CameraCaptureApp.Services;

namespace Acceptance
{
    partial class Program
    {
        static void MultiDeviceWindow()
        {
            string dir=Fixture("multi-devices"),source=PlanFixtures();
            var profile=new DeviceProfile();
            // Upgrade a real two-entry structure without forcing CAM3 configuration for older recipes.
            profile.Cameras=profile.Cameras.Take(2).ToArray();
            profile.Cameras[0].Gain=3;
            profile.Save(Path.Combine(dir,"devices.json"));
            var station=new Station(new Archive(Fixture("multi-history")));
            var w=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                Pump(()=>w.IsLoaded,"三機視窗");
                OpenSettings(w,"相機設定");
                var editors=new[]{Ui<DeviceEditor>(w,"DeviceOne"),Ui<DeviceEditor>(w,"DeviceTwo"),Ui<DeviceEditor>(w,"DeviceThree")};
                Check(editors[0].Read().Gain==3 && editors[2].Read().Id==3,"舊設備設定升級");
                foreach(var editor in editors)
                {
                    var c=editor.Read();c.Server="Board"+c.Id;c.Ccf=Path.Combine(dir,c.Server+".ccf");File.WriteAllText(c.Ccf,"fixture");
                    editor.Show(c);
                }
                // Import the same file in the camera and wheel entry points independently.
                var ini=CameraSettings.CreateDefault();ini.CameraName="驗收相機三";ini.ServerName="board3";ini.ServerIndex=2;ini.ResourceIndex=1;
                ini.DeviceFeatureServerName="feature3";ini.DeviceFeatureResourceIndex=5;ini.ConfigFilePath="Board3.ccf";
                ini.Gain=2;ini.ExposureTime=875;ini.Length=5000;ini.TriggerMode=TriggerMode.ExternalTrigger;ini.ExternalFrameTriggerOneFrame=true;
                ini.ExternalFrameTriggerOneFrameCompareFromEncoder=true;ini.MeterWheelCardId=3;ini.MeterWheelMultipleRate=2;
                ini.MeterWheelExtensionCompareMask=128;ini.MeterWheelExtensionCompareOffsets="-5,1,2,3,4,5,6,-7";
                ini.MeterWheelExtensionComparePulseWidths="0,1,2,3,4,5,6,65535";ini.MeterWheelExtensionCompareOutputStates=1;
                string path=Path.Combine(dir,"settings.ini");new SettingsService(path).Save(ini);
                w.ChooseFiles=(f,m)=>new[]{path};((TabItem)editors[2].Parent).IsSelected=true;
                ((Button)editors[2].FindName("ImportIni")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                Check(Ui<TextBox>(w,"WheelCard").Text=="0","匯入相機改動共用米輪");
                Press(w,"SaveDevices");OpenSettings(w,"米輪設定");Press(w,"ImportWheelButton");
                var saved=Json.Load<DeviceProfile>(Path.Combine(dir,"devices.json"));var cam=saved.Cameras[2];var cc=cam.Parameters();
                Check(cam.Id==3 && cc.Length==5000 && cc.Gain==2 && cc.DeviceFeatureResourceIndex==5 && !cam.FollowMasterTrigger &&
                    cam.Ccf==Path.Combine(dir,"Board3.ccf") && saved.Wheel.Card==3 && saved.Wheel.Width==0 && saved.Wheel.Channels()[7].Masked &&
                    saved.Wheel.Channels()[7].PulseWidth==65535 && saved.Wheel.Channels()[0].OffsetCompare==-5,"原 INI 欄位或 CMP 通道");
                WheelControlsWindow(w,dir);
                Render(w,"Equipment-three-settings");
                var clicks=new List<string>{"page,tray,column,row,camera,localColumn,x,y,pixel"};
                var images=Enumerable.Range(1,3).ToDictionary(i=>i,i=>Raster.Load(Path.Combine(source,"CAM"+i+".tif")));
                int count=0;
                foreach(var ids in new[]{new[]{1},new[]{2},new[]{3},new[]{1,2},new[]{1,3},new[]{2,3},new[]{1,2,3}})
                {
                    var cfg=new Layout{MasterName="CAM "+string.Join("+",ids),Cameras=ids.Select(i=>Plan(i,"全幅",source)).ToArray()};
                    string master=Path.Combine(dir,"master.json");Json.Save(master,cfg);
                    if(ids.Length==3)
                    {
                        var sample=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","..","samples","三機3列10行"));
                        master=Path.Combine(sample,"主配方.json");
                        foreach(int id in ids)images[id]=Raster.Load(Path.Combine(sample,"CAM"+id+".tif"));
                    }
                    Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");Page(w,0);
                    Ui<ComboBox>(w,"CaptureSource").SelectedIndex=1;
                    var rig=new FixtureRig();w.CreateRig=()=>rig;
                    Press(w,"StartDevice");Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("下一盤已就緒"),"備機 "+cfg.MasterName);
                    Check(rig.Connected.SequenceEqual(ids) && rig.WheelOpens==1,"連到未啟用相機");
                    string previous=station.Current?.Id;
                    foreach(int inactive in Enumerable.Range(1,3).Except(ids))rig.Edge(inactive);
                    foreach(int id in ids.Reverse().Where(i=>i!=ids[0]))
                    {
                        rig.Edge(id);
                        rig.Pixels(id,0,images[id].Slice(0,777));
                    }
                    Check(station.Current?.Id==previous,"從機或未啟用相機開盤");
                    rig.Edge(ids[0]);
                    foreach(int id in ids.Reverse())
                    {
                        int start=id==ids[0]?0:777;
                        rig.Pixels(id,start,images[id].Slice(start,images[id].Height-start));
                    }
                    Pump(()=>station.Current!=null && station.Current.Id!=previous && station.Current.Closed && station.Unsaved.Length==0,"封存 "+cfg.MasterName);
                    var tray=station.Store.Read(station.Current.Id);
                    Check(tray.Config.Rows==10 && tray.Config.Columns==3*ids.Length && tray.Slots.Count==30*ids.Length &&
                        tray.Config.DeviceReadings.Select(r=>r.Camera).SequenceEqual(ids) && rig.WheelTriggers==1 &&
                        station.Store.Search("").Count()==++count,"盤面或觸發次數");
                    foreach(int id in ids)
                    {
                        var record=tray.Cameras.Single(c=>c.Id==id);
                        Check(record.CompleteFrames==10 && Raster.Load(station.Store.FileFor(tray.Id,record.Image)).Bytes.SequenceEqual(images[id].Bytes),"原圖 CAM "+id);
                    }
                    VerifyButtons(w,tray,false,clicks,ids);
                    if(ids.Length==3)Render(w,"Equipment-nine-live");
                    Page(w,2);Ui<TextBox>(w,"Query").Text=tray.Id;Press(w,"SearchButton");
                    Pump(()=>((TextBlock)Ui<TrayView>(w,"HistoricalCard").FindName("Number")).Text.Contains(tray.Id),"選取歷史盤");
                    VerifyButtons(w,tray,true,clicks,ids);
                    if(ids.Length==3)Render(w,"Equipment-nine-history");
                    Page(w,0);Press(w,"StopDevice");
                    Console.WriteLine("PASS ACTIVE-CAM "+string.Join("+",ids)+" -> one "+tray.Config.Columns+"x10 tray "+tray.Id);
                }
                File.WriteAllLines(Path.Combine(root,"Equipment-mapping.csv"),clicks);
                Check(clicks.Count==721,"七種組合應有 720 次選片");
                Console.WriteLine("PASS MULTI-EQUIPMENT: seven camera subsets, 720 monitored and historical slot/pixel checks, archived TIFF bytes, one wheel action per tray; legacy migration and reference INI.");
            }
            finally{w.Close();}
        }
    }
}
