using System;
using System.Collections.Generic;
using System.IO;
using AoiStation;
using CameraCaptureApp.Models;
using CameraCaptureApp.Services;

namespace AoiHardware
{
    public sealed class CaptureRig : IOwnedCaptureStrips, ISetupRig, IBurstRig, ISensorPollingRig
    {
        readonly HashSet<string> connected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<CameraService> services=new List<CameraService>();
        readonly Dictionary<int,CameraService> captureCameras=new Dictionary<int,CameraService>();
        readonly Lsi8181MeterWheelService wheel=new Lsi8181MeterWheelService();
        readonly object wheelGate=new object();
        public event Action<int> FrameTrigger;
        public event Action<int,int,Raster> Strip;
        public event Action<string> Fault;
        public event Action SensorEdge;
        TrayStartSettings start;
        SensorInput sensor;
        public SensorPolling Polling {get;private set;}
        public DeviceReading Connect(CameraDevice device,Layout layout)
        {
            device.ValidateCapture(layout);
            start=layout.DeviceSettings?.TrayStart;
            var service=Open(device,layout);
            service.VerifyFrameGate(layout,device.Id);
            captureCameras.Add(device.Id,service);
            return Read(device,service);
        }
        public DeviceReading Probe(CameraDevice device,Layout layout){return Read(device,Open(device,layout));}
        static DeviceReading Read(CameraDevice device,CameraService service)
        {
            return new DeviceReading{Camera=device.Id,Width=service.Status.FrameWidth,Features="Length "+service.Status.FrameHeight+"　"+service.CurrentSettings.TriggerMode+"　"+service.ReadFeatures()};
        }
        CameraService Open(CameraDevice device,Layout layout)
        {
            device.Validate();
            var c=device.ForLayout(layout);
            if(string.IsNullOrWhiteSpace(c.ServerName))c.ServerName=DALSA.SaperaLT.SapClassBasic.SapManager.GetServerName(c.ServerIndex);
            if(DALSA.SaperaLT.SapClassBasic.SapManager.GetResourceCount(c.ServerName,DALSA.SaperaLT.SapClassBasic.SapManager.ResourceType.Acq)<=c.ResourceIndex)
                throw new IOException("CAM "+device.Id+" 找不到指定取像資源 "+c.ServerName+" #"+c.ResourceIndex);
            string address=c.ServerName+"#"+c.ResourceIndex;
            if(!connected.Add(address))throw new IOException("取像資源重複 "+address);
            var service=new CameraService();services.Add(service);
            if(device.TriggerInput==2)service.TrayTrigger=DALSA.SaperaLT.SapClassBasic.SapAcquisition.AcqEventType.ExternalTrigger2;
            service.ExternalTriggerReceived+=(s,e)=>FrameTrigger?.Invoke(device.Id);
            service.RawStrip+=(offset,pixels)=>Strip?.Invoke(device.Id,offset,pixels);
            service.CaptureFault+=error=>Fault?.Invoke("CAM "+device.Id+" "+error);
            service.ApplySettings(c);
            if(!service.Connect() || !service.Status.HasSignal)throw new IOException("CAM "+device.Id+" "+service.Status.LastMessage);
            return service;
        }
        public CameraSettings ChooseResource(CameraSettings settings,bool features,IntPtr owner)
        {
            var kind=features?DALSA.SaperaLT.SapClassGui.AcqConfigDlg.ServerCategory.ServerAcqDevice:DALSA.SaperaLT.SapClassGui.AcqConfigDlg.ServerCategory.ServerAcq;
            using(var dialog=new DALSA.SaperaLT.SapClassGui.AcqConfigDlg(null,(features?settings.DeviceFeatureConfigFilePath:settings.ConfigFilePath)??"",kind))
            {
                if(dialog.ShowDialog(new DeviceOwner(owner))!=System.Windows.Forms.DialogResult.OK)return null;
                var result=settings.Clone();var loc=dialog.ServerLocation;
                if(features){result.DeviceFeatureServerName=loc.ServerName;result.DeviceFeatureResourceIndex=loc.ResourceIndex;result.DeviceFeatureConfigFilePath=dialog.ConfigFile;}
                else {result.ServerName=loc.ServerName;result.CameraName=loc.ServerName;result.ServerIndex=loc.ServerIndex;result.ResourceIndex=loc.ResourceIndex;result.ConfigFilePath=dialog.ConfigFile;}
                return result;
            }
        }
        public string ReadReport(CameraSettings settings,bool features)
        {
            var service=new CameraService();services.Add(service);return service.QueryReport(settings,features);
        }
        public void OpenWheel(WheelDevice w){wheel.Open(w.Card,w.Multiple,w.Increment,w.Width,w.Reverse,w.HasExtensions?w.Channels():null);}
        public int Compare(){lock(wheelGate)return wheel.ReadCompare();}
        public int Encoder(){lock(wheelGate)return wheel.ReadEncoder();}
        public void TriggerWheel(WheelDevice w,Action<string> written=null){lock(wheelGate)w.ApplyPreset(wheel,written);}
        public void Start()
        {
            if(start!=null && start.Mode!=TrayStartMode.SharedFrame)
            {
                foreach(var service in services)service.EnableBuffers(true);
                if(start.Mode==TrayStartMode.SensorDI)
                {
                    Polling=new SensorPolling();
                    sensor=new SensorInput(start,Polling);
                    sensor.Start(()=>SensorEdge?.Invoke(),message=>Fault?.Invoke(message));
                }
                return;
            }
            // Start the secondary receiver first. The shared pulse source is enabled by the operator after ready.
            for(int i=services.Count-1;i>=0;i--)
            {
                services[i].EnableBuffers(true);
                if(!services[i].StartPreview())throw new IOException(services[i].Status.CameraName+" "+services[i].Status.LastMessage);
            }
        }
        public void BeginCamera(int camera,int frames,Action<int,long?,long?> frameReceived)
        {
            captureCameras[camera].StartBurst(frames,frameReceived);
        }
        public void Stop()
        {
            var errors=new List<Exception>();
            foreach(var s in services)
            {
                try{s.StopStationCapture();}
                catch(Exception ex){errors.Add(new IOException(s.Status.CameraName+" 停拍失敗　"+ex.Message,ex));}
            }
            var input=sensor;sensor=null;
            try{input?.Dispose();}catch(Exception ex){errors.Add(ex);}
            if(errors.Count>0)throw new AggregateException("停止設備時發生異常",errors);
        }
        public void Dispose()
        {
            var errors=new List<Exception>();
            try{sensor?.Dispose();}catch(Exception ex){errors.Add(ex);}
            foreach(var s in services)
            {
                try{s.EnableBuffers(false);s.Disconnect();}
                catch(Exception ex){errors.Add(new IOException(s.Status.CameraName+" 斷線失敗　"+ex.Message,ex));}
            }
            services.Clear();captureCameras.Clear();
            try{wheel.Dispose();}catch(Exception ex){errors.Add(ex);}
            if(errors.Count>0)throw new AggregateException("釋放設備時發生異常",errors);
        }
    }
}
