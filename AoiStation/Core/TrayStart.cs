using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace AoiStation
{
    // Missing settings in earlier devices.json files keep the original frame-gated acquisition.
    public enum TrayStartMode { SharedFrame, SensorDI, CameraInput, Manual }

    public sealed class TrayStartSettings
    {
        public TrayStartMode Mode {get;set;}
        public int Camera {get;set;}=1;
        public string Device {get;set;}="PCIe-1730,BID#0";
        public int Port {get;set;}
        public int Bit {get;set;}
        public bool ActiveHigh {get;set;}=true;
        public string Description()
        {
            switch(Mode)
            {
                case TrayStartMode.SensorDI: return "Sensor DI "+Device+" P"+Port+"."+Bit;
                case TrayStartMode.CameraInput: return "CAM "+Camera+" 外部觸發";
                case TrayStartMode.Manual: return "手動開盤";
                default: return "共用外部盤觸發（整盤影格）";
            }
        }
        public void Validate()
        {
            if(!Enum.IsDefined(typeof(TrayStartMode),Mode) || Camera<1 || Camera>3)
                throw new InvalidDataException("開盤來源或指定相機無效");
            if(Mode==TrayStartMode.SensorDI && (string.IsNullOrWhiteSpace(Device) || Port<0 || Bit<0 || Bit>7))
                throw new InvalidDataException("請確認 PCIe-1730 裝置名稱、DI Port 與 Bit（0–7）");
        }
        public static bool UsesBurst(Layout layout)
        {
            return (layout.DeviceSettings?.TrayStart?.Mode??TrayStartMode.SharedFrame)!=TrayStartMode.SharedFrame;
        }
    }

    public interface IBurstRig
    {
        event Action SensorEdge;
        void BeginCamera(int camera,int frames,Action<int,long?,long?> frameReceived);
    }

    // A DI already active at startup must release before a new tray can start.
    public sealed class SensorEdgeDetector
    {
        bool active;
        public SensorEdgeDetector(bool initialActive){active=initialActive;}
        public bool Sample(bool next)
        {
            bool rising=next && !active;
            active=next;
            return rising;
        }
    }

    public sealed partial class DeviceTransport
    {
        int frameHeight,frameCount;
        bool pendingBurst;
        internal BurstRecorder Recorder {get;private set;}
        internal bool IsBurst => profile.TrayStart.Mode!=TrayStartMode.SharedFrame;
        public string StartDescription => profile.TrayStart.Description();
        internal Func<bool,string> TakeBurstCode;
        internal string BurstCode {get;private set;}
        internal event Action<string,string> BusyTrigger;
        void SensorStart(){RequestBurst(TrayStartMode.SensorDI);}
        internal void ManualStart(){RequestBurst(TrayStartMode.Manual);}

        void RequestBurst(TrayStartMode source)
        {
            if(profile.TrayStart.Mode!=source)return;
            long tick=System.Diagnostics.Stopwatch.GetTimestamp();
            var edgeTime=DateTimeOffset.Now;
            string refusal=null,tag;
            lock(gate)
            {
                if(starting && !running){Fail("設備尚未備妥即收到 "+StartDescription);return;}
                if(devicesStopped || !running || fault!=null)return;
                // Reserve the barcode in edge order, before another edge or the async Snap worker.
                tag=TakeBurstCode?.Invoke(pendingBurst || open);
                if(pendingBurst || open)
                {
                    refusal=StartDescription+"：上一盤仍取像中，無可靠切盤行界";
                    Signal(Milliseconds(),refusal);
                }
                else
                {
                    pendingBurst=true;
                    BurstCode=tag;
                    bool simulation=rig is CompareSimulation;
                    var description=(simulation?"模擬 ":"")+StartDescription;
                    if(source==TrayStartMode.CameraInput)description+="　輸入 "+profile.Cameras.Single(c=>c.Id==profile.TrayStart.Camera).TriggerInput;
                    string diSample=source==TrayStartMode.SensorDI?(rig as ISensorPollingRig)?.Polling?.Describe():null;
                    Recorder=new BurstRecorder(description,simulation,frameCount,active,WheelSample(simulation),tick,edgeTime,diSample:diSample);
                }
            }
            // Claim the edge on arrival. Do not hold the DI polling thread or a Sapera
            // notification thread through a journal write or re-enter Sapera from its callback.
            if(refusal==null)ThreadPool.QueueUserWorkItem(_=>StartRequestedBurst());
            else BusyTrigger?.Invoke(tag,refusal);
        }

        void StartRequestedBurst()
        {
            bool failed=false;
            lock(delivery)
            {
                // StopDevices records a queued edge that never entered the opening path.
                if(devicesStopped)return;
                try
                {
                    lock(gate)
                    {
                        if(!pendingBurst || !running || fault!=null)return;
                        cycle++;edgeCount++;
                        Signal(Milliseconds(),CycleLabel+StartDescription);
                    }
                    try{Triggered(Boundaries());}
                    catch(InvalidOperationException ex)
                    {
                        lock(gate)Signal(Milliseconds(),CycleLabel+"開盤遭拒　"+ex.Message);
                        return;
                    }
                    if(devicesStopped)return;
                    lock(gate)
                    {
                        open=true;
                        foreach(int id in active){edges[id-1]=true;lastActivity[id-1]=Milliseconds();}
                    }
                    var recorder=Recorder;
                    foreach(int camera in active)
                    {
                        if(devicesStopped)return;
                        if(Fault!=null)throw new IOException(Fault);
                        try{recorder.Snap(camera,()=>((IBurstRig)rig).BeginCamera(camera,frameCount,
                            (frame,first,last)=>recorder.Frame(camera,frame,first,last)));}
                        catch(Exception ex){throw new IOException("CAM "+camera+" 啟動 Snap 失敗　"+ex.GetBaseException().Message,ex);}
                    }
                    if(Fault!=null)throw new IOException(Fault);
                    if(!devicesStopped)PresetWheel(recorder);
                }
                catch(Exception ex){Fail(StartDescription+"　"+ex.Message);failed=true;}
                finally{lock(gate)pendingBurst=false;}
            }
            // Stop outside delivery: buffer callbacks and the DI thread may be waiting on it.
            if(failed)Stop();
        }

        void PresetWheel(BurstRecorder recorder)
        {
            if(!encoderClock || !profile.Wheel.SetCompare)return;
            string writes="寫入請求";
            recorder.Wheel(writes,false);
            try
            {
                rig.TriggerWheel(profile.Wheel,register=>{
                    writes+="　"+register+" 呼叫成功";
                    recorder.Wheel(writes,true);
                });
            }
            catch(Exception ex)
            {
                string error="米輪預設失敗　"+ex.Message;
                recorder.Wheel(writes+"　"+error,true);
                throw new IOException(error,ex);
            }
        }
        TriggerBoundary[] Boundaries()
        {
            var result=new TriggerBoundary[active.Max()];
            foreach(int id in active)
                result[id-1]=new TriggerBoundary{EndOld=origin,StartNew=origin,NewOrigin=origin};
            return result;
        }
    }
}
