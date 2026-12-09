using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AoiStation
{
    public partial class MainWindow
    {
        public Func<ICaptureRig> CreateRig {get;set;}=LoadRig;
        string devicePath,hardwareError,lastDiagnostics;
        DeviceProfile devices;
        SaperaSession hardware;
        DeviceTransport live;
        DeviceReading[] readings;
        Layout hardwareLayout;
        DateTime nextEncoderPoll;
        int? encoder,compare;
        long hardwareBytes,hardwareDiskBytes;
        bool hardwareBusy;
        bool hardwareStopping;
        bool IsSimulation => CaptureSource?.SelectedIndex==2;
        bool IsHardware => CaptureSource?.SelectedIndex>=1;
        CompareSimulation simulation;
        static ICaptureRig LoadRig()
        {
            string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"AoiHardware.dll");
            if(!File.Exists(path))throw new FileNotFoundException("未安裝實機取像元件 AoiHardware.dll");
            return (ICaptureRig)Activator.CreateInstance(Assembly.LoadFrom(path).GetType("AoiHardware.CaptureRig",true));
        }
        DeviceEditor[] CameraEditors {get {return new[]{DeviceOne,DeviceTwo,DeviceThree};}}
        bool CamerasTuning => CameraEditors.Any(editor => editor.HoldsCamera);
        void InitDevices(string folder)
        {
            devicePath=Path.Combine(folder,"devices.json");
            devices=new DeviceProfile();
            try {if(File.Exists(devicePath)){var saved=Json.Load<DeviceProfile>(devicePath);saved.ValidateStructure();devices=saved;}}
            catch(Exception ex){DeviceMessage.Text="設備設定讀取失敗　"+ex.Message;hardwareError=DeviceMessage.Text;}
            foreach(var camera in devices.Cameras)
            {
                var editor=CameraEditors[camera.Id-1];editor.Show(camera);
                editor.ApplyRequested+=ApplyCamera;editor.AdvancedRequested+=ConfigureCamera;
                editor.TuningChanged+=UpdateDeviceControls;
                editor.ImportRequested+=ImportCamera;editor.ExportRequested+=ExportCamera;
            }
            ShowWheel(devices.Wheel);
            var start=devices.TrayStart;
            StartCamera.SelectedIndex=start.Camera-1;SensorDevice.Text=start.Device;
            SensorPort.Text=start.Port.ToString();SensorBit.Text=start.Bit.ToString();SensorHigh.IsChecked=start.ActiveHigh;
            TrayStartSource.SelectedIndex=(int)start.Mode;
        }
        void StartSourceChanged(object sender,SelectionChangedEventArgs e)
        {
            if(StartCamera==null || SensorOptions==null)return;
            var mode=(TrayStartMode)TrayStartSource.SelectedIndex;
            StartCamera.Visibility=mode==TrayStartMode.CameraInput?Visibility.Visible:Visibility.Collapsed;
            SensorOptions.Visibility=mode==TrayStartMode.SensorDI?Visibility.Visible:Visibility.Collapsed;
        }
        void ManualTray(object sender,RoutedEventArgs e)
        {
            if(simulation!=null && live!=null)
            {
                simulation.DelayCameraTwo=LateCameraTwo.IsChecked==true;
                simulation.Trigger(hardwareLayout.DeviceSettings.TrayStart,live.ManualStart);
            }
            else live?.ManualStart();
            RefreshView();
        }
        void ShowWheel(WheelDevice w)
        {
            ShowChannels(w);
            WheelCard.Text=w.Card.ToString();WheelMultiple.SelectedIndex=w.Multiple;WheelReverse.IsChecked=w.Reverse;
            WheelIncrement.Text=w.Increment.ToString();WheelWidth.Text=w.Width.ToString();
            WriteCompare.IsChecked=w.SetCompare;CompareValue.Text=w.Compare.ToString();WriteEncoder.IsChecked=w.SetEncoder;EncoderValue.Text=w.Encoder.ToString();
        }
        WheelDevice ReadWheel()
        {
            var w=Json.Copy(devices.Wheel);
            w.Card=byte.Parse(WheelCard.Text);w.Multiple=checked((byte)WheelMultiple.SelectedIndex);w.Reverse=WheelReverse.IsChecked==true;
            w.Increment=int.Parse(WheelIncrement.Text);w.Width=ushort.Parse(WheelWidth.Text);
            w.SetCompare=WriteCompare.IsChecked==true;w.Compare=int.Parse(CompareValue.Text);
            w.SetEncoder=WriteEncoder.IsChecked==true;w.Encoder=int.Parse(EncoderValue.Text);
            w.Validate();return w;
        }
        void SaveDeviceSettings(object sender,RoutedEventArgs e)
        {
            try
            {
                var edited=Json.Copy(devices);
                edited.Cameras=CameraEditors.Select(editor=>editor.Read()).ToArray();
                var start=edited.TrayStart;
                start.Mode=(TrayStartMode)TrayStartSource.SelectedIndex;
                start.Camera=StartCamera.SelectedIndex+1;
                if(start.Mode==TrayStartMode.SensorDI)
                {
                    start.Device=SensorDevice.Text.Trim();start.Port=int.Parse(SensorPort.Text);
                    start.Bit=int.Parse(SensorBit.Text);start.ActiveHigh=SensorHigh.IsChecked==true;
                }
                start.Validate();
                edited.Save(devicePath);devices=edited;
                DeviceMessage.Text=hardware==null?"已儲存，待連線套用":"已儲存，下次啟動取像時套用";
            }catch(Exception ex){DeviceMessage.Text="儲存失敗　"+ex.Message;}
        }
        async void ApplyCamera(DeviceEditor editor)
        {
            if(CamerasTuning || hardware!=null || hardwareBusy || busy)return;
            hardwareBusy=true;UpdateDeviceControls();
            try
            {
                var c=editor.Read();c.Validate();var layout=GetLayout();layout.DeviceSettings=Json.Copy(devices);
                var result=await Task.Run(()=>{using(var rig=CreateRig())return rig is ISetupRig setup?setup.Probe(c,layout):rig.Connect(c,layout);});
                var edited=Json.Copy(devices);edited.Cameras[c.Id-1]=c;edited.Save(devicePath);devices=edited;
                editor.Reading="上次連線讀回　"+result.Features+"（已斷線）";
            }catch(Exception ex){editor.Reading="套用失敗　"+ex.GetBaseException().Message;}
            finally{hardwareBusy=false;UpdateDeviceControls();}
        }
        async void SourceChanged(object sender,SelectionChangedEventArgs e)
        {
            if(devices==null)return;
            if(IsHardware)
            {
                if(replay!=null && !replay.Done)
                {
                    CaptureSource.SelectedIndex=0;Notice.Text="請先完成目前盤的回放，再切換實機";
                    return;
                }
                player.Stop();Mode.SelectedIndex=0;
                Notice.Text=!IsSimulation && Runtime.DetectorSimulationOnly ? Runtime.EquipmentInspectionIssue(false) :
                    "請選用主配方，在現場監控啟動取像";
            }
            else if(hardware!=null)await EndHardwareAsync();
            nextValidationKey=null;RefreshView();
        }
        async void StartHardware(object s,RoutedEventArgs e)
        {
            if(CamerasTuning || manualWheel!=null || hardware!=null || !IsHardware || hardwareBusy || busy)return;
            hardwareBusy=true;hardwareError=null;RefreshView();
            try
            {
                if(masterSwitchError!=null)throw new InvalidOperationException(masterSwitchError);
                bool captureOnly=Mode.SelectedIndex==0;
                var issue=captureOnly?null:Runtime.EquipmentInspectionIssue(IsSimulation);
                if(issue!=null)throw new InvalidOperationException(issue);
                var cfg=GetLayout();var profile=Json.Copy(devices);cfg.DeviceSettings=profile;
                var simulated=IsSimulation?new CompareSimulation():null;
                if(simulated!=null)
                {
                    if(profile.TrayStart.Mode==TrayStartMode.SharedFrame)profile.TrayStart.Mode=TrayStartMode.Manual;
                    CompareSimulation.Validate(profile,cfg);
                }
                else profile.Validate(cfg);
                var tag=ExternalId.Text;
                bool scan=PerTrayCode.IsChecked==true;
                await Task.Run(()=>
                {
                    var rig=simulated??CreateRig();var transport=new DeviceTransport(rig,profile,Runtime.AcquisitionIdleTimeoutMs);
                    SaperaSession session=null;
                    try
                    {
                        var info=profile.Selected(cfg).Select(c=>rig.Connect(c,cfg)).ToArray();
                        var cameras=info.Select(c=>new InputCamera{CameraId=c.Camera,Width=c.Width,Format=PixelFormats.Gray8}).ToArray();
                        cfg.DeviceReadings=info;
                        var next=new TriggerSettings{Layout=cfg,Cameras=cameras,CaptureOnly=captureOnly,ExternalId=tag,ScanEachTray=scan};
                        session=new SaperaSession(Runtime,transport,info.Max(c=>c.Camera),()=>next);
                        session.Start();
                        hardwareBytes=Station.TrayBufferBytes(cfg,cameras);hardwareDiskBytes=Station.TrayDiskBytes(cfg,cameras);
                        readings=info;hardwareLayout=cfg;live=transport;hardware=session;simulation=simulated;
                    }catch{if(session!=null)session.Dispose();else transport.Dispose();throw;}
                });
                foreach(var r in readings)CameraEditors[r.Camera-1].Reading=r.Features;
                Notice.Text=(IsSimulation?"模擬器已啟動，等待":"相機已啟動，等待")+live.StartDescription;
            }
            catch(Exception ex){hardwareError=ex.GetBaseException().Message;Runtime.Note(null,"實機啟動失敗　"+hardwareError);}
            finally{hardwareBusy=false;RefreshView();}
        }
        void RegisterTrayCode(object sender,RoutedEventArgs e)
        {
            try
            {
                if(hardware==null)return;
                hardware.RegisterCode(ExternalId.Text);
                Notice.Text="已登錄下一盤號　"+ExternalId.Text.Trim();
                ExternalId.Clear();UpdateDeviceControls();
            }catch(Exception ex){Notice.Text=ex.Message;}
        }
        void CodeKeyDown(object sender,System.Windows.Input.KeyEventArgs e)
        {
            if(e.Key==System.Windows.Input.Key.Enter && IsHardware && hardware!=null && PerTrayCode.IsChecked==true)
            {e.Handled=true;RegisterTrayCode(sender,e);}
        }
        async Task EndHardwareAsync()
        {
            if(hardware==null || hardwareStopping)return;
            var session=hardware;var oldTransport=live;
            string deviceFault=hardwareError;
            hardwareBusy=hardwareStopping=true;
            Notice.Text="停止取像中，等待已收到的影像完成交接";
            RefreshView();
            try
            {
                await Task.Run(()=>
                {
                    try{session.Dispose();}
                    finally
                    {
                        if(deviceFault!=null)Runtime.Note(null,"實機取像異常　"+deviceFault);
                    }
                });
                if(oldTransport.Fault!=null)hardwareError=oldTransport.Fault;
                Notice.Text=hardwareError??"已停止取像，已收盤依封存狀態查閱";
            }
            catch(Exception ex)
            {
                hardwareError="停止取像失敗　"+ex.GetBaseException().Message;
                Notice.Text=hardwareError;
                await Task.Run(()=>Runtime.Note(null,hardwareError));
            }
            finally
            {
                lastDiagnostics=oldTransport.DiagnosticText();
                hardware=null;live=null;encoder=null;compare=null;simulation=null;
                hardwareBusy=hardwareStopping=false;
                foreach(var editor in CameraEditors)editor.Reading="已停止連線";
                RefreshView();
            }
        }
        void SelectHardwareRecipe(Layout candidate)
        {
            var cfg=Json.Copy(candidate);
            cfg.DeviceSettings=hardwareLayout.DeviceSettings;cfg.DeviceReadings=readings;
            if(!cfg.DeviceSettings.Selected(cfg).Select(c=>c.Id).SequenceEqual(readings.Select(c=>c.Camera)))throw new InvalidOperationException("啟用相機已變更，請先停止實機並重新啟動");
            var cameras=readings.Select(c=>new InputCamera{CameraId=c.Camera,Width=c.Width,Format=PixelFormats.Gray8}).ToArray();
            hardware.ReplaceNext(new TriggerSettings{Layout=cfg,Cameras=cameras,CaptureOnly=Mode.SelectedIndex==0,ExternalId=ExternalId.Text,ScanEachTray=PerTrayCode.IsChecked==true});
            hardwareBytes=Station.TrayBufferBytes(cfg,cameras);hardwareDiskBytes=Station.TrayDiskBytes(cfg,cameras);
            hardwareLayout=cfg;
        }
        async void StopHardware(object s,RoutedEventArgs e)
        {
            if(hardwareBusy)return;
            await EndHardwareAsync();
        }
        void UpdateDeviceControls()
        {
            if(!hardwareBusy && live!=null)
            {
                live.CheckTimeout();
                if(DateTime.UtcNow>=nextEncoderPoll && hardwareLayout.Clock=="Encoder" && live.Fault==null)
                {
                    nextEncoderPoll=DateTime.UtcNow.AddMilliseconds(500);
                    try{encoder=live.Encoder();compare=live.Compare();}catch(Exception ex){hardwareError="米輪讀取失敗　"+ex.Message;}
                }
                if(live.Fault!=null || hardwareError!=null)
                {
                    hardwareError=live.Fault??hardwareError;
                    _=EndHardwareAsync();
                    return;
                }
            }
            bool idle=hardware==null && !hardwareBusy && !busy;
            CaptureSource.IsEnabled=!hardwareBusy && !busy && hardware==null && (replay==null || replay.Done);
            Mode.IsEnabled=!IsHardware || (idle && Runtime.EquipmentInspectionIssue(IsSimulation)==null);
            var configured=hardware!=null?hardwareLayout:selectedLayout;
            long length=configured.TotalLines;
            bool wheelClock=configured.Clock=="Encoder";
            if(hardware==null && masterSwitchError==null)
            {
                int rows=FrameHeight.SelectedItem is int selected?selected:0;
                int.TryParse(FrameCount.Text,out int frames);
                length=rows>0 && frames>0?(long)rows*frames:0;
                wheelClock=ClockMode.SelectedIndex==0;
            }
            foreach(var editor in CameraEditors)
            {
                editor.UpdateTuning(idle);
                editor.ApplyCamera.IsEnabled=editor.Advanced.IsEnabled=idle && !CamerasTuning;
                editor.ImportIni.IsEnabled=!editor.HoldsCamera;
                var mode=(hardwareLayout?.DeviceSettings!=null && hardware!=null?hardwareLayout.DeviceSettings:devices).TrayStart.Mode;
                editor.LayoutInfo.Text="主配方掃描長度 "+(length>0?length+" 行":"尚未設定")+"　"+(wheelClock?"External Trigger":"Continuous")+"　"+(mode==TrayStartMode.SharedFrame?"External Trigger One Frame":"逐幅連拍");
            }
            UpdateWheelControls(idle);
            SaveDevices.IsEnabled=!hardwareBusy;
            HardwareActions.Visibility=IsHardware?Visibility.Visible:Visibility.Collapsed;
            StartDevice.Content=IsSimulation?"啟動 Compare 模擬":"啟動實機取像";
            StopDevice.Content=IsSimulation?"停止模擬":"停止實機取像";
            LateCameraTwo.Visibility=IsSimulation?Visibility.Visible:Visibility.Collapsed;
            StartDevice.IsEnabled=idle && diskWriteIssue==null && !CamerasTuning && manualWheel==null && masterSwitchError==null;
            StopDevice.IsEnabled=hardware!=null && !hardwareBusy;
            RecipePage.IsEnabled=!hardwareBusy;
            PerTrayCode.IsEnabled=idle;
            RegisterCodeButton.IsEnabled=!hardwareBusy && hardware!=null && hardware.NeedsCode;
            ExternalId.IsEnabled=!IsHardware || idle || RegisterCodeButton.IsEnabled;
            SamplesButton.IsEnabled=ImagesButton.IsEnabled=!IsHardware && !busy;
            PlayButton.IsEnabled=!IsHardware;
            if(TriggerDiagnosticsPanel.IsExpanded)
            {
                string report=live?.DiagnosticText()??lastDiagnostics??"尚無設備訊號紀錄。離線原圖回放可查看下方分段耗時。";
                if(report!=DiagnosticTimeline.Text)
                {
                    bool atEnd=DiagnosticTimeline.VerticalOffset+DiagnosticTimeline.ViewportHeight>=DiagnosticTimeline.ExtentHeight-1;
                    DiagnosticTimeline.Text=report;if(atEnd)DiagnosticTimeline.ScrollToEnd();
                }
            }
            if(!IsHardware)return;
            MonitorStep.IsEnabled=StepButton.IsEnabled=AddImagesButton.IsEnabled=ReplayTrigger.IsEnabled=TriggerButton.IsEnabled=false;
            PlayButton.IsEnabled=false;
            var disk=MonitorDisk(hardware!=null && !hardwareStopping?hardwareDiskBytes:0);
            DiskStatus.Text=disk?.Error==null?disk?.Description??"":"";
            string reason=hardwareStopping?"停止取像中，等待已收到的影像完成交接":
                diskWriteIssue??masterSwitchError??hardwareError??OpeningNotice??disk?.Warning??(CamerasTuning?"請先停止相機調機":null)??(manualWheel!=null?"請先到「內部設定」的「米輪設定」中斷調機連線":null);

            LiveDeviceState.Text=IsSimulation?"離線共用脈波":hardware==null?WheelState.Text:string.Join("、",readings.Select(c=>"CAM "+c.Camera))+" 已連線有訊號　"+WheelState.Text;
            if(live!=null)LiveDeviceState.Text+="　"+live.Progress;
            SourceStatus.Text=(IsSimulation?"共用 Compare 模擬":"實機取像")+" · "+(hardware!=null?readings.Length:(pendingPlans?.Count(p=>p.Enabled)??0))+" 支相機";
            if(!IsSimulation && Runtime.DetectorSimulationOnly)SourceStatus.Text+=" · 模擬 DLL · 僅取像";
            var rescan=hardware?.RescanNotice;
            reason=reason??rescan;
            if(rescan!=null && Notice.Text.StartsWith("已登錄下一盤號"))Notice.Text=rescan;
            reason=reason??(hardwareBusy?"設備操作中":hardware==null?(IsSimulation?"尚未啟動模擬":"尚未啟動實機取像"):
                !screen.Accepting?"已停止接收觸發":live.InTray?"本盤取像尚未完成":Runtime.CapacityIssue(hardwareBytes)??(hardware.NeedsCode?"等待登錄下一盤條碼":null));
            var start=(hardware==null?devices:hardwareLayout.DeviceSettings).TrayStart;
            bool pair=IsSimulation && hardware!=null && readings.Select(c=>c.Camera).SequenceEqual(new[]{1,2});
            LateCameraTwo.IsEnabled=pair && !live.InTray;
            if(!pair)LateCameraTwo.IsChecked=false;
            ManualTrayButton.Visibility=IsSimulation || start.Mode==TrayStartMode.Manual?Visibility.Visible:Visibility.Collapsed;
            ManualTrayButton.Content=IsSimulation?"模擬開盤訊號":"手動開一盤";
            ManualTrayButton.IsEnabled=reason==null;
            NextReady.Text=reason==null?"下一盤已就緒 · 等待"+live.StartDescription:"下一盤未就緒　"+reason;
            NextReady.Foreground=reason==null?Brushes.DarkGreen:Brushes.DarkRed;
            NextConfiguration.Text=(pendingName??"尚未選用主配方")+"　"+(Mode.SelectedIndex==0?"僅取像":"生產檢測")+"\n"+(pendingPlans==null?"":PlanSummary(hardware!=null?hardwareLayout:selectedLayout));
            NextConfiguration.ToolTip=null;
        }
    }
}
