using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CameraCaptureApp.Models;

namespace AoiStation
{
    public partial class CameraDevice
    {
        public int Id {get;set;}
        public string Server {get;set;}
        public int Resource {get;set;}
        public string Ccf {get;set;}
        public int TriggerInput {get;set;}=1;
        public decimal Exposure {get;set;}=1200;
        public decimal Gain {get;set;}=1;
        public decimal Rate {get;set;}=30;
        public void Validate()
        {
            if((string.IsNullOrWhiteSpace(Server) && (Reference?.ServerIndex??-1)<0) || Resource<0 || !File.Exists(Ccf) || TriggerInput<1 || TriggerInput>2)
                throw new InvalidDataException("CAM "+Id+" 請確認取像卡、資源編號與 CCF 檔案");
            if(Exposure<=0 || Gain<0 || Rate<=0)throw new InvalidDataException("CAM "+Id+" 曝光、增益或行頻無效");
        }
    }
    public partial class WheelDevice
    {
        public byte Card {get;set;}
        public byte Multiple {get;set;}
        public bool Reverse {get;set;}
        public int Increment {get;set;}
        public ushort Width {get;set;}
        public bool SetCompare {get;set;}
        public int Compare {get;set;}
        public bool SetEncoder {get;set;}
        public int Encoder {get;set;}
        public void Validate()
        {
            if(Card>15 || Multiple>2)
                throw new InvalidDataException("米輪卡號或倍率無效");
        }
    }
    public class DeviceProfile
    {
        public TrayStartSettings TrayStart {get;set;}=new TrayStartSettings();
        public CameraDevice[] Cameras {get;set;}=new[]{new CameraDevice{Id=1},new CameraDevice{Id=2},new CameraDevice{Id=3}};
        public WheelDevice Wheel {get;set;}=WheelDevice.From(CameraSettings.CreateDefault());
        public void ValidateStructure()
        {
            if(TrayStart==null)throw new InvalidDataException("設備設定缺少開盤來源");
            TrayStart.Validate();
            if(Cameras==null || Cameras.Any(c=>c==null) || Wheel==null)
                throw new InvalidDataException("設備設定缺少相機或米輪");
            if(Cameras.Select(c=>c.Id).SequenceEqual(new[]{1,2}))
                Cameras=Cameras.Concat(new[]{new CameraDevice{Id=3}}).ToArray();
            if(!Cameras.Select(c=>c.Id).SequenceEqual(new[]{1,2,3}))
                throw new InvalidDataException("設備相機編號必須為 CAM 1、2、3");
        }
        public CameraDevice[] Selected(Layout layout)
        {
            ValidateStructure();
            var plans=layout.ActiveCameras();
            if(plans==null || plans.Length==0)throw new InvalidDataException("請選用已啟用相機的主配方");
            return plans.Select(p=>Cameras.Single(c=>c.Id==p.Camera)).ToArray();
        }
        public void Validate(Layout layout)
        {
            var selected=Selected(layout);
            if(TrayStart.Mode==TrayStartMode.CameraInput && !selected.Any(c=>c.Id==TrayStart.Camera))
                throw new InvalidDataException("開盤來源 CAM "+TrayStart.Camera+" 未在主配方啟用");
            if(TrayStart.Mode!=TrayStartMode.SharedFrame && layout.Clock!="Encoder")
                throw new InvalidDataException("指定幅數取像需選擇 Encoder 米輪 Compare 行觸發");
            foreach(var c in selected){c.Validate();c.ValidateCapture(layout);}
            if(selected.GroupBy(c=>c.Resource+"|"+(string.IsNullOrWhiteSpace(c.Server)?"#"+c.Reference.ServerIndex:c.Server.Trim()),StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
                throw new InvalidDataException("啟用相機不能對應同一取像資源");
            if(layout.Clock=="Encoder")Wheel.Validate();
        }
        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {Json.Save(temp,this);if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);}
            finally {if(File.Exists(temp))File.Delete(temp);}
        }
    }
    public class DeviceReading
    {
        public int Camera {get;set;}
        public int Width {get;set;}
        public string Features {get;set;}
    }
    // One external-frame-gated buffer contains a whole tray per camera. Offsets are
    // relative to that hardware frame. Ambiguous overlaps invalidate the session.
    public interface ICaptureRig : IDisposable
    {
        event Action<int> FrameTrigger;
        event Action<int,int,Raster> Strip;
        event Action<string> Fault;
        DeviceReading Connect(CameraDevice camera,Layout layout);
        void OpenWheel(WheelDevice wheel);
        int Encoder();
        int Compare();
        void TriggerWheel(WheelDevice wheel,Action<string> written=null);
        void Start();
        void Stop();
    }
    public sealed partial class DeviceTransport : ISaperaTransport
    {
        // Serialize camera callbacks and stop, but let status readers run while a strip is delivered.
        readonly object delivery=new object();
        readonly object stopping=new object();
        volatile bool devicesStopped;
        readonly object gate=new object();
        readonly ICaptureRig rig;
        CaptureInbox inbox;
        readonly DeviceProfile profile;
        readonly int[] received=new int[3];
        readonly bool[] edges=new bool[3];
        readonly long?[] sharedEdges=new long?[3],sharedFirst=new long?[3],sharedLast=new long?[3];
        int[] active=new int[0];
        readonly List<Tuple<int,int,Raster>> early = new List<Tuple<int,int,Raster>>();
        readonly long[] lastActivity = new long[3];
        int[] widths;
        readonly int timeoutOverride;
        long timeout;
        internal Func<long> Milliseconds = () => (long)(System.Diagnostics.Stopwatch.GetTimestamp() * (1000.0/System.Diagnostics.Stopwatch.Frequency));
        long origin;
        int height;
        bool starting,running,open,discard,encoderClock;
        string fault;
        public string Fault {get {lock(gate)return fault;}}
        internal bool IsSimulated => rig is CompareSimulation;
        public bool InTray {get {lock(gate)return pendingBurst || active.Any(id=>edges[id-1]);}}
        public string Progress {get {lock(gate)return string.Join("　",active.Select(id=>id-1).Select(i=>"CAM "+(i+1)+(edges[i]?" 行 "+received[i]+"/"+height+(IsBurst?"　"+received[i]/frameHeight+"/"+frameCount+" 幅"+(received[i]==height?" 已停拍":""):""):" 等待盤觸發")));}}
        public event Action<TriggerBoundary[]> Triggered;
        public event Action<int,long,Raster> Lines;
        public event Action<int,long> Watermark;
        public DeviceTransport(ICaptureRig rig,DeviceProfile profile,int idleTimeoutMs=0)
        {
            this.rig=rig;this.profile=Json.Copy(profile);timeoutOverride=idleTimeoutMs;
            rig.FrameTrigger+=Edge;rig.Strip+=OnStrip;rig.Fault+=Fail;
            if(rig is IBurstRig burst)burst.SensorEdge+=SensorStart;
        }
        public void Arm(Layout layout,InputCamera[] cameras)
        {
            if(IsSimulated)CompareSimulation.Validate(profile,layout);
            else profile.Validate(layout);
            if(IsBurst && !(rig is IBurstRig))throw new InvalidOperationException("取像橋接不支援指定幅數連拍，請更新 AoiHardware.dll");
            var ids=cameras.Select(c=>c.CameraId).ToArray();
            if(!ids.SequenceEqual(profile.Selected(layout).Select(c=>c.Id)))throw new InvalidDataException("已連線相機與主配方不一致，請停止並重新啟動取像");
            if(running)
            {
                if(layout.TotalLines!=height || encoderClock!=(layout.Clock=="Encoder") || (IsBurst && layout.FrameHeight!=frameHeight))
                    throw new InvalidOperationException("板端長度或行頻來源改變，請先停止取像再套用");
                return;
            }
            active=ids;
            frameHeight=layout.FrameHeight;frameCount=layout.Frames;
            widths=new int[3];
            foreach(var c in cameras)widths[c.CameraId-1]=c.Width;
            // Encoder speed can vary; station.json can supply the measured maximum silence.
            timeout=timeoutOverride>0?timeoutOverride:(long)Math.Min(int.MaxValue,30000+2000.0*layout.TotalLines/(double)profile.Selected(layout).Min(c=>c.Rate));
            height=layout.TotalLines;encoderClock=layout.Clock=="Encoder";
        }
        public void Start(string clockMode)
        {
            if(encoderClock)rig.OpenWheel(profile.Wheel);
            if(rig is IOwnedCaptureStrips)
            {
                var bytes=new long[3];var entries=new int[3];
                foreach(int camera in active)
                {
                    int i=camera-1;
                    int rows=IsBurst?frameHeight:height;
                    int step=Raster.Mono8StripRows(widths[i]);
                    bytes[i]=Math.Max(32L<<20,(long)widths[i]*rows);
                    entries[i]=Math.Max(128,3+(rows-1)/step);
                }
                inbox=new CaptureInbox(bytes,entries,Fail);
            }
            lock(gate)
            {
                starting=true;clockZero=Milliseconds();sessionStart=DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz");
                Signal(clockZero,"開始監看 "+string.Join("、",active.Select(id=>"CAM "+id)));
            }
            try
            {
                rig.Start();
                lock(gate){if(fault!=null)throw new IOException(fault);running=true;}
            }
            finally {lock(gate)starting=false;}
        }
        void Fail(string error)
        {
            lock(gate)
            {
                if((running || starting) && fault==null)
                {
                    fault=error;Recorder?.Failed(error);Signal(Milliseconds(),error);
                }
            }
        }
        void Edge(int camera)
        {
            if(IsBurst)
            {
                if(camera==profile.TrayStart.Camera)RequestBurst(TrayStartMode.CameraInput);
                return;
            }
            long tick=System.Diagnostics.Stopwatch.GetTimestamp();
            var edgeTime=DateTimeOffset.Now;
            if(inbox!=null)
            {
                if(CanPost(camera))inbox.Post(camera,0,"共用盤觸發",()=>SharedEdge(camera,tick,edgeTime));
            }
            else SharedEdge(camera,tick,edgeTime);
        }
        bool CanPost(int camera)
        {
            lock(gate)
            {
                if(starting && !running)Fail("相機尚未全部備妥即收到取像通知");
                return !devicesStopped && running && fault==null && active.Contains(camera);
            }
        }
        void SharedEdge(int camera,long tick,DateTimeOffset edgeTime)
        {
            lock(delivery)
            {
                try
                {
                    TriggerBoundary[] boundaries;
                    lock(gate)
                    {
                        if(!active.Contains(camera))return;
                        if(starting && !running){Fail("相機尚未全部備妥即收到觸發");return;}
                        if(!running || fault!=null)return;
                        int i=camera-1;
                        if(edges[i])throw new InvalidDataException("CAM "+camera+" 上盤尚未完成又收到觸發，行界待確認");
                        long now=Milliseconds();
                        if(!active.Any(id=>edges[id-1]))foreach(int id in active)lastActivity[id-1]=now;
                        ObserveEdge(camera,now);lastActivity[i]=now;edges[i]=true;
                        sharedEdges[i]=tick;
                        if(camera!=active[0]){Recorder?.SharedObservation(camera,sharedEdges[i],null,null);return;}
                        Recorder=new BurstRecorder(StartDescription+" CAM "+camera,false,1,active,WheelSample(false),tick,edgeTime,true);
                        foreach(int id in active)Recorder.SharedObservation(id,sharedEdges[id-1],sharedFirst[id-1],sharedLast[id-1]);
                        boundaries=Boundaries();
                    }
                    try{Triggered(boundaries);}
                    catch(InvalidOperationException ex)
                    {
                        discard=true;
                        lock(gate)Signal(Milliseconds(),CycleLabel+"共用觸發遭拒　"+ex.Message);
                    }
                    open=true;
                    if(Fault!=null)return;
                    if(!discard && !devicesStopped)PresetWheel(Recorder);
                    foreach(var part in early)Deliver(part.Item1,part.Item2,part.Item3);
                    early.Clear();
                }catch(Exception ex){Fail(ex.Message);}
            }
        }
        void OnStrip(int camera,int offset,Raster pixels)
        {
            long tick=System.Diagnostics.Stopwatch.GetTimestamp();
            if(inbox==null){Receive(camera,offset,pixels,tick);return;}
            if(CanPost(camera))inbox.Post(camera,pixels?.Bytes.LongLength??0,"起行 "+offset,()=>Receive(camera,offset,pixels,tick));
        }
        void Receive(int camera,int offset,Raster pixels,long tick)
        {
            lock(delivery)
            {
                try
                {
                    bool complete;
                    lock(gate)
                    {
                        if(!running || fault!=null || !active.Contains(camera))return;
                        int i=camera-1;
                        if(!edges[i] || pixels==null || pixels.Width!=widths[i] || pixels.Format!=System.Windows.Media.PixelFormats.Gray8 ||
                            received[i]!=offset || pixels.Height>height-offset)
                            throw new InvalidDataException("CAM "+camera+" 的觸發或原圖行序無法確認");
                        received[i]+=pixels.Height;
                        if(!IsBurst && (offset==0 || received[i]==height))
                        {
                            if(offset==0)sharedFirst[i]=tick;
                            if(received[i]==height)sharedLast[i]=tick;
                            Recorder?.SharedObservation(camera,null,sharedFirst[i],sharedLast[i]);
                        }
                        lastActivity[i]=Milliseconds();ObserveRows(camera,offset,pixels.Height,lastActivity[i]);
                        complete=active.All(id=>received[id-1]==height);
                    }
                    if(open)Deliver(camera,offset,pixels);
                    else early.Add(Tuple.Create(camera,offset,pixels));
                    if(complete)
                    {
                        lock(gate)
                        {
                            origin=checked(origin+height);open=false;discard=false;
                            Array.Clear(received,0,received.Length);Array.Clear(edges,0,edges.Length);
                            Recorder=null;
                            Array.Clear(sharedEdges,0,3);Array.Clear(sharedFirst,0,3);Array.Clear(sharedLast,0,3);
                        }
                    }
                }catch(Exception ex){Fail(ex.Message);}
            }
        }
        void Deliver(int camera,int offset,Raster pixels)
        {
            if(!discard)Lines(camera,origin+offset,pixels);
            Watermark(camera,origin+offset+pixels.Height);
        }
        internal void CheckTimeout()
        {
            if(inbox!=null && inbox.Busy)return;
            // A synchronous journal write is still servicing the callback. Poll again
            // on the next tick instead of treating that time as a missing camera signal.
            if(!System.Threading.Monitor.TryEnter(delivery))return;
            try{CheckIdleCameras();}finally{System.Threading.Monitor.Exit(delivery);}
        }
        void CheckIdleCameras()
        {
            lock(gate)
            {
                if(!running || fault!=null || !active.Any(id=>edges[id-1]))return;
                long now=Milliseconds();
                if(!active.Any(id=>received[id-1]<height && now-lastActivity[id-1]>=timeout))return;
                var missing=active.Where(id=>received[id-1]<height && now-lastActivity[id-1]>=timeout).Select(id=>
                    "CAM "+id+(!edges[id-1]?" 未收到觸發":received[id-1]==0?" 已觸發，未交影像":" 交圖中斷，最後有效行 "+(received[id-1]-1))+
                    "，缺行 ["+received[id-1]+","+height+")");
                Fail("取像逾時　"+string.Join("、",missing)+"；請重新啟動取像");
            }
        }
        public void Stop()
        {
            lock(stopping)
            {
                if(devicesStopped)return;
                devicesStopped=true;
                StopDevices();
            }
        }
        void StopDevices()
        {
            inbox?.Dispose();
            lock(delivery)
            {
                bool cancelled;
                lock(gate)
                {
                    cancelled=pendingBurst;
                    if(running){foreach(int id in active)CommitLine(id-1);Signal(Milliseconds(),"停止取像");}
                    pendingBurst=false;running=false;early.Clear();
                }
                if(cancelled)BusyTrigger?.Invoke(BurstCode,StartDescription+"：取像器停止，尚未開盤");
            }
            try
            {
                rig.Stop();
                if(Fault!=null)Recorder?.Stopped("全組停止呼叫完成");
            }
            catch(Exception ex)
            {
                string error="設備停止失敗　"+ex.Message;
                lock(gate)
                {
                    fault=string.IsNullOrEmpty(fault)?error:fault+"；"+error;
                    Recorder?.Stopped(error);
                    Signal(Milliseconds(),error);
                }
            }
        }
        public void Dispose(){inbox?.Dispose();if(rig is IBurstRig burst)burst.SensorEdge-=SensorStart;rig.FrameTrigger-=Edge;rig.Strip-=OnStrip;rig.Fault-=Fail;rig.Dispose();}
    }
}
