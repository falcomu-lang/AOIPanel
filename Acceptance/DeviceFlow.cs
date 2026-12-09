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
        class FixtureRig : ICaptureRig
        {
            public event Action<int> FrameTrigger;
            public event Action<int,int,Raster> Strip;
            public event Action<string> Fault;
            public readonly List<int> Connected=new List<int>();
            public bool MissingSecond,Disposed;
            public int ImageWidth=120;
            public int WheelOpens,WheelTriggers;
            public DeviceReading Connect(CameraDevice c,Layout layout)
            {
                Connected.Add(c.Id);
                if(c.Id==2 && MissingSecond)throw new IOException("CAM 2 無訊號");
                return new DeviceReading{Camera=c.Id,Width=ImageWidth,Features="曝光 "+c.Exposure+"　增益 "+c.Gain};
            }
            public void OpenWheel(WheelDevice w){WheelOpens++;}
            public int Compare(){return 6789;}
            public int EncoderValue=12345;
            public int Encoder(){return EncoderValue;}
            public virtual void TriggerWheel(WheelDevice w,Action<string> written=null){written?.Invoke("Compare="+w.Compare);if(w.SetEncoder)written?.Invoke("Encoder="+w.Encoder);WheelTriggers++;}
            public void Start(){}
            public virtual void Stop(){}
            public void Dispose(){Disposed=true;}
            public void Edge(int cam){FrameTrigger(cam);}
            public Action<int,int,Raster> PendingDelivery(){return Strip;}
            public void Pixels(int cam,int y,Raster data){Strip(cam,y,data);}
            public void LoseSignal(){Fault("CAM 2 無訊號");}
        }
        static void DeviceWindow()
        {
            var bytes=new byte[]{1,2,3,255,4,5,6,255,7,8,9,255};
            var pinned=System.Runtime.InteropServices.GCHandle.Alloc(bytes,System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                var copy=Raster.CopyMono8(pinned.AddrOfPinnedObject(),3,3,4,1,2);
                Array.Clear(bytes,0,bytes.Length);
                Check(copy.Bytes.SequenceEqual(new byte[]{4,5,6,7,8,9}),"SDK 緩衝列距、起行及所有權");
            }finally{pinned.Free();}
            string dir=Fixture("equipment"),inputs=PlanFixtures();
            var profile=new DeviceProfile();
            foreach(var cam in profile.Cameras)
            {
                cam.Ccf=Path.Combine(dir,"board"+cam.Id+".ccf");
                cam.Server="board"+cam.Id;File.WriteAllText(cam.Ccf,"fixture only");
            }
            profile.Wheel.SetCompare=true;profile.Save(Path.Combine(dir,"devices.json"));
            var cfg=new Layout{MasterName="雙機實機驗收",Cameras=new[]{Plan(1,"頭尾",inputs),Plan(2,"全幅",inputs)}};
            string master=Path.Combine(dir,"master.json");Json.Save(master,cfg);
            var station=new Station(new Archive(Fixture("equipment-history")),null,new StationOptions{AcquisitionIdleTimeoutMs=1200});
            var w=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false};
            var rig=new FixtureRig();
            w.CreateRig=()=>rig;
            w.Show();
            try
            {
                Pump(()=>w.IsLoaded,"設備頁啟動");OpenSettings(w,"相機設定");
                var two=Ui<DeviceEditor>(w,"DeviceTwo");
                ((TabItem)two.Parent).IsSelected=true;
                ((TextBox)two.FindName("Exposure")).Text="987";
                ((ComboBox)two.FindName("TriggerInput")).SelectedIndex=1;
                Press(w,"SaveDevices");
                var saved=Json.Load<DeviceProfile>(Path.Combine(dir,"devices.json"));
                Check(saved.Cameras[0].Exposure==1200 && saved.Cameras[1].Exposure==987 &&
                    saved.Cameras[0].TriggerInput==1 && saved.Cameras[1].TriggerInput==2,"雙機設定混用");
                ((Button)two.FindName("ApplyCamera")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                Pump(()=>rig.Disposed && ((TextBlock)two.FindName("Readback")).Text.Contains("987"),"CAM 2 讀回");
                Check(rig.Connected.SequenceEqual(new[]{2}),"套用 CAM 2 寫到其他相機");
                Render(w,"Device-settings");
                rig=new FixtureRig{MissingSecond=true};
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                Page(w,0);Ui<ComboBox>(w,"CaptureSource").SelectedIndex=1;Press(w,"StartDevice");
                Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("CAM 2 無訊號"),"缺一機阻擋");
                Check(rig.Disposed && station.Current==null && rig.WheelOpens==0,"部分連線後未復原");
                rig=new FixtureRig();Press(w,"StartDevice");
                Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("下一盤已就緒"),"雙機米輪就緒");
                Check(!Ui<Button>(w,"WheelControl").IsEnabled && rig.WheelOpens==1 && Ui<TextBlock>(w,"WheelState").Text.Contains("12345"),"共用米輪或讀數");
                Render(w,"Device-ready");
                Ui<Expander>(w,"TriggerDiagnosticsPanel").IsExpanded=true;
                var timeline=Ui<TextBox>(w,"DiagnosticTimeline");
                rig.EncoderValue+=17;
                Pump(()=>timeline.Text.Contains("12362") && timeline.Text.Contains("兩次取樣間未見盤觸發"),"米輪移動缺盤觸發診斷");
                Check(station.Current==null && rig.WheelTriggers==0,"唯讀監看誤開盤或寫入米輪");
                File.WriteAllText(Path.Combine(root,"diagnostic-wheel.txt"),timeline.Text);
                rig.Edge(2);Check(station.Current==null,"從機重複開盤");rig.Edge(1);
                var images=new[]{1,2}.Select(i=>Raster.Load(Path.Combine(inputs,"CAM"+i+".tif"))).ToArray();
                for(int y=0;y<5000;y+=250)
                    for(int cam=2;cam>=1;cam--)rig.Pixels(cam,y,images[cam-1].Slice(y,250));
                Pump(()=>station.Current!=null && station.Current.Closed && station.Unsaved.Length==0,"雙機實機流程封存");
                var tray=station.Store.Read(station.Current.Id);
                Check(tray.Burst.SharedFrame && tray.Burst.Cameras[0].CameraTriggerMs==0 &&
                    tray.Burst.Cameras[1].CameraTriggerMs<=0 && tray.Burst.Cameras.All(c=>c.FirstFrameMs.HasValue &&
                    c.LastFrameMs>=c.FirstFrameMs && !c.FirstCompare.HasValue) &&
                    tray.Burst.WheelSample.Contains("12362") && tray.Burst.WheelSample.Contains("6789"),"整盤影格、先到從機與米輪讀回時序");
                Check(station.Store.Search("").Count()==1 && tray.Slots.Count==60 && tray.CaptureOnly &&
                    tray.Slots.All(s=>s.State=="未檢測") && tray.Config.DeviceSettings.Cameras[1].Exposure==987 &&
                    tray.Config.DeviceReadings.Length==2 && rig.WheelTriggers==1,"盤號、米輪動作或設備快照");
                foreach(var c in tray.Cameras)Check(Raster.Load(station.Store.FileFor(tray.Id,c.Image)).Bytes.SequenceEqual(images[c.Id-1].Bytes),"實機整盤像素 CAM "+c.Id);
                var clicks=new List<string>{"page,tray,column,row,camera,localColumn,x,y,pixel"};
                VerifyButtons(w,tray,false,clicks);Page(w,2);VerifyButtons(w,tray,true,clicks);
                File.WriteAllLines(Path.Combine(root,"Device-clicks.csv"),clicks);
                var broken=Json.Copy(cfg);broken.MasterName="B";broken.Cameras[0].Tail=null;
                string failedMaster=Path.Combine(dir,"missing-tail.json");Json.Save(failedMaster,broken);
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{failedMaster};Press(w,"OpenMasterButton");
                Page(w,0);Check(Ui<TextBlock>(w,"NextReady").Text.Contains("B 套用失敗"),"實機禁止沿用舊配方");
                rig.Edge(1);rig.Edge(2);
                for(int cam=1;cam<=2;cam++)rig.Pixels(cam,0,images[cam-1]);
                Check(station.Current.Id==tray.Id && station.Store.Search("").Count()==1 && rig.WheelTriggers==1,"實機拒絕觸發時開盤或操作米輪");
                Press(w,"ReselectMasterButton");Check(Ui<TextBlock>(w,"NextReady").Text.Contains("下一盤已就緒"),"實機重新選用原配方");
                var newer=Json.Copy(cfg);newer.MasterName="整組 B";newer.Cameras[0].ExpectedProducts=29;
                string goodMaster=Path.Combine(dir,"revision.json");Json.Save(goodMaster,newer);
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{goodMaster};Press(w,"OpenMasterButton");Page(w,0);
                rig.Edge(1);rig.Edge(2);rig.Pixels(2,0,images[1]);rig.Pixels(1,0,images[0]);
                Pump(()=>station.Current.Id!=tray.Id && station.Current.Closed && station.Unsaved.Length==0,"實機下一盤整組更新");
                Check(station.Store.Read(station.Current.Id).Config.MasterName=="整組 B" && rig.WheelTriggers==2,"實機仍使用舊的備機快照");
                rig.LoseSignal();
                Pump(()=>rig.Disposed && Ui<TextBlock>(w,"NextReady").Text.Contains("CAM 2 無訊號"),"取像中斷復歸");
                Pump(()=>station.RecentEvents.Any(item=>item.Contains("實機取像異常　CAM 2 無訊號")),"背景停止保留站台事件");
                rig=new FixtureRig();Press(w,"StartDevice");
                Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("下一盤已就緒"),"中斷後重新備機");
                rig.Edge(1);rig.Edge(2);rig.Pixels(1,0,images[0].Slice(0,250));rig.Edge(1);
                Pump(()=>rig.Disposed && station.Current.Closed && station.Unsaved.Length==0 && Ui<TextBlock>(w,"NextReady").Text.Contains("行界待確認"),"提前觸發隔離並封存未完成盤");
                Check(station.Store.Search("").Count()==3 && station.Current.Cameras.All(c=>c.CompleteFrames<cfg.Frames),"未知行界冒用下一盤完整影像");
                Ui<CheckBox>(w,"PerTrayCode").IsChecked=true;
                rig=new FixtureRig();Press(w,"StartDevice");
                Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("等待登錄"),"掃碼備機");
                Action pulse=()=>{rig.Edge(2);rig.Pixels(2,0,images[1]);rig.Edge(1);rig.Pixels(1,0,images[0]);};
                Action<string> register=code=>{
                    Pump(()=>Ui<Button>(w,"RegisterCodeButton").IsEnabled,"等待盤號輸入");
                    Ui<TextBox>(w,"ExternalId").Text=code;Press(w,"RegisterCodeButton");
                    Check(!Ui<Button>(w,"RegisterCodeButton").IsEnabled,"盤號可被覆蓋");
                };
                pulse();Check(station.Store.Search("").Count()==3 && rig.WheelTriggers==0,"無碼觸發");
                register("LOT-R");rig.Edge(1);rig.Pixels(1,0,images[0]);rig.Edge(2);rig.Pixels(2,0,images[1].Slice(0,731));
                var late=rig.PendingDelivery();
                Pump(()=>rig.Disposed && station.Unsaved.Length==0 && Ui<TextBlock>(w,"NextReady").Text.Contains("取像逾時"),"副機半途靜默");
                var partial=station.Store.Read(station.Current.Id);
                Pump(()=>timeline.Text.Contains("CAM 2 交圖中斷，最後有效行 730") && timeline.Text.Contains("觸發組 2　CAM 2 首筆影像") &&
                    timeline.Text.Contains(partial.Id),"部分影像停止，保留最後診斷");
                File.WriteAllText(Path.Combine(root,"diagnostic-partial.txt"),timeline.Text);
                var lost=partial.Cameras[1].Spans.Where(span=>span.Issue!=null).ToArray();
                Check(partial.External=="LOT-R" && partial.Incomplete && partial.Cameras[0].CompleteFrames==10 &&
                    lost.First().Start==731 && lost.Sum(span=>span.Count)==4269,"逾時盤缺行錯位");
                rig=new FixtureRig();Press(w,"StartDevice");
                Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("等待登錄"),"逾時後備機");
                foreach(var code in new[]{"LOT-R","LOT-N"})
                {
                    register(code);rig.Edge(2);rig.Pixels(2,0,images[1]);rig.Edge(1);
                    late(2,731,images[1].Slice(731,4269));rig.Pixels(1,0,images[0]);
                    Pump(()=>station.Unsaved.Length==0 && station.Current.Closed,"重新備機後整盤");
                    var archived=station.Store.Read(station.Current.Id);
                    Check(archived.External==code && !archived.Incomplete && archived.Slots.Count==60 &&
                        Raster.Load(station.Store.FileFor(archived.Id,archived.Cameras[1].Image)).Bytes.SequenceEqual(images[1].Bytes),"舊回呼或盤號污染");
                }
                Check(station.Store.Search("LOT-R").Count()==2 && rig.WheelTriggers==2,"重測流水號");
                StopDeviceAndWait(w);
                rig=new FixtureRig();Press(w,"StartDevice");Pump(()=>Ui<Button>(w,"RegisterCodeButton").IsEnabled,"未交圖案例啟動");
                register("DIAG-EMPTY");rig.Edge(2);rig.Edge(1);rig.Pixels(1,0,images[0]);
                Pump(()=>rig.Disposed && station.Unsaved.Length==0 && timeline.Text.Contains("CAM 2 已觸發，未交影像"),"有觸發未交圖診斷");
                Check(timeline.Text.Contains("CAM 2 收到盤觸發") && !timeline.Text.Contains("CAM 2 首筆影像") &&
                    timeline.Text.Contains("CAM 1 最後有效行 4999") && rig.WheelTriggers==1,"診斷事件或米輪控制次數不符");
                File.WriteAllText(Path.Combine(root,"diagnostic-no-image.txt"),timeline.Text);
                timeline.BringIntoView();Render(w,"UI-trigger-diagnostics");
                Console.WriteLine("PASS DIAGNOSTICS: encoder 12345->12362 without edge, triggered CAM2 without first image, partial CAM2 last row 730/4999, timestamps/accepted tray retained after stop; no extra wheel preset.");
                var damaged=Directory.CreateDirectory(Path.Combine(station.Store.Root,"壞紀錄")).FullName;
                File.WriteAllText(Path.Combine(damaged,"tray.json"),"{");
                Directory.CreateDirectory(Path.Combine(station.Store.Root,"未寫完"));
                Console.WriteLine("PASS RECOVERY-WPF: missing barcode blocked, CAM2 stopped at line 731, exact 4269 missing rows; rearms, old-session callback isolated, barcode reuse and fresh ID per tray.");
                Ui<ComboBox>(w,"CaptureSource").SelectedIndex=0;
                Page(w,2);Ui<TextBox>(w,"Query").Text=tray.Id;Press(w,"SearchButton");
                Pump(()=>Ui<Button>(w,"ReplayHistoryButton").IsEnabled && Ui<TextBox>(w,"HistorySnapshot").Text.Contains("雙機實機驗收"),"選取原始盤");
                Pump(()=>Ui<TextBlock>(w,"HistoryWarnings").Text.Contains("2 筆") && Ui<TextBlock>(w,"HistoryWarnings").Text.Contains("壞紀錄"),"歷史異常逐筆顯示");
                Press(w,"ReplayHistoryButton");Pump(()=>Ui<Button>(w,"ReplayTrigger").IsEnabled,"實機歷史轉離線回放");
                Press(w,"ReplayTrigger");Pump(()=>station.Current.Parent==tray.Id && station.Current.Closed && station.Unsaved.Length==0,"實機盤離線回放");
                Check(station.Current.Parent==tray.Id,"硬體盤回放來源");
                Console.WriteLine("PASS EQUIPMENT-WPF: padded Mono8 copy, CAM2 apply/readback, profile persistence, disconnected CAM2 rollback, one wheel preset/open, reversed events, one 6x10 tray, 120 clicked positions and two byte-exact composites, rejected B pulse, reselect A, rearm B, signal loss, ambiguous mid-frame trigger, hardware archive replay. "+tray.Id);
            }
            finally{w.Close();}
        }
    }
}
