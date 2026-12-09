using System;
using System.IO;
using System.Linq;

namespace AoiStation
{
    public class TriggerSettings
    {
        public Layout Layout;
        public InputCamera[] Cameras;
        public bool CaptureOnly;
        public string ExternalId;
        public bool ScanEachTray;
    }
    // The vendor-specific adapter owns SDK buffers and copies valid pixels before recycling them.
    // Driver notifications are ordered relative to watermarks, not to inspection completions.
    public sealed class SaperaSession : IDisposable
    {
        readonly ISaperaTransport transport;
        readonly Station station;
        readonly SaperaSource source;
        readonly Func<TriggerSettings> next;
        readonly bool simulated;
        readonly object gate=new object();
        volatile TriggerSettings armed;
        RecipePackages.ArmedRecipes armedRecipes;
        readonly object codeGate=new object();
        string rejection,pendingCode,rescan;
        internal string RescanNotice {get {lock(codeGate)return rescan;}}
        internal bool NeedsCode { get {lock(codeGate)return armed?.ScanEachTray==true && pendingCode==null;} }
        internal void RegisterCode(string value)
        {
            lock(codeGate)
            {
                if(armed==null || !armed.ScanEachTray)throw new InvalidOperationException("請先啟動逐盤掃碼");
                if(string.IsNullOrWhiteSpace(value))throw new InvalidOperationException("請輸入盤號");
                if(pendingCode!=null)throw new InvalidOperationException("已有待觸發盤號 "+pendingCode);
                pendingCode=value.Trim();
                rescan=null;
            }
        }
        public SaperaSession(Station station,ISaperaTransport transport,int cameras,Func<TriggerSettings> next)
        {
            this.station=station;this.transport=transport;this.next=next;
            simulated=transport is DeviceTransport deviceTransport && deviceTransport.IsSimulated;
            source=new SaperaSource(station,cameras,simulated);
            transport.Triggered+=Trigger;transport.Lines+=source.Lines;transport.Watermark+=source.Advance;
            if(transport is DeviceTransport device){device.TakeBurstCode=TakeCode;device.BusyTrigger+=RejectBusy;}
        }
        string TakeCode(bool busy)
        {
            lock(codeGate)
            {
                if(armed?.ScanEachTray!=true)return armed?.ExternalId;
                var tag=pendingCode;
                pendingCode=null;
                if(busy && tag!=null)rescan="盤號 "+tag+" 遭拒收，請重新掃描現場盤號";
                return tag;
            }
        }
        void RejectBusy(string tag,string reason){station.Rejected(tag,reason+(armed?.ScanEachTray==true?"；請重新掃描現場盤號":""));}
        void Trigger(TriggerBoundary[] evidence)
        {
            lock(gate)
            {
                var device=transport as DeviceTransport;
                string tag=device?.IsBurst==true?device.BurstCode:TakeCode(false);
                string error=armed==null?rejection??"尚未備妥取像器":
                    armed.ScanEachTray && tag==null?"缺少本盤條碼":null;
                if(error!=null)
                {
                    source.Reject(evidence,error,tag);
                    throw new InvalidOperationException(error);
                }
                string trayId=source.TriggerWithTrace(armed.Layout,armed.Cameras,evidence,armed.CaptureOnly,tag,device?.Recorder,armedRecipes);
                device?.IdentifyTray(trayId);
            }
        }
        public void ArmNext()
        {
            lock(gate)
            {
                armed=null;
                try
                {
                    ReplaceNext(next());
                }catch(Exception ex){ClearArmed();rejection=ex.Message;throw;}
            }
        }
        internal void ReplaceNext(TriggerSettings config)
        {
            lock(gate)
            {
                var candidate=new RecipePackages.ArmedRecipes();
                TriggerSettings settings;
                try {settings=Prepare(config,candidate);}
                catch {candidate.Dispose();throw;}
                var previous=armedRecipes;
                armedRecipes=candidate;
                armed=settings;
                previous?.Dispose();
            }
        }
        void ClearArmed()
        {
            armed=null;
            armedRecipes?.Dispose();
            armedRecipes=null;
        }
        TriggerSettings Prepare(TriggerSettings cfg,RecipePackages.ArmedRecipes candidate)
        {
            var issue=cfg.CaptureOnly?null:station.EquipmentInspectionIssue(simulated);
            if(issue!=null)throw new InvalidOperationException(issue);
            var layout=cfg.Layout.ForInputs(cfg.Cameras);
            var cameras=cfg.Cameras.Select((c,i)=>
            {
                try
                {
                    var recipe=c.Resolve(layout,i);
                    RecipePackages.Pin(recipe,station.Store.Root,candidate);
                    if(!cfg.CaptureOnly)station.ValidateDetectorRecipe(layout.CameraId(i),recipe,layout.ProductRules?.Enabled==true);
                    candidate.AddCamera(layout.CameraId(i),recipe);
                    return new InputCamera{CameraId=layout.CameraId(i),Width=c.Width,Format=c.Format,Archived=recipe};
                }catch(Exception ex){throw new InvalidDataException("CAM "+layout.CameraId(i)+" "+ex.Message,ex);}
            }).ToArray();
            var cells=cameras.SelectMany((c,i)=>Mapping.Build(layout,layout.CameraId(i),cameras.Length,c.Width,c.Archived)).Select(t=>new{t.Slot.Row,t.Slot.Column}).ToArray();
            if(cells.Length!=layout.SlotCount() || cells.Distinct().Count()!=cells.Length)throw new InvalidDataException("相機配置未唯一涵蓋盤面");
            transport.Arm(layout,cameras);
            return new TriggerSettings{Layout=layout,Cameras=cameras,CaptureOnly=cfg.CaptureOnly,ExternalId=cfg.ExternalId,ScanEachTray=cfg.ScanEachTray};
        }
        public void Start(){ArmNext();transport.Start(armed.Layout.Clock);}
        public void Dispose()
        {
            try {transport.Stop();}
            finally
            {
                transport.Triggered-=Trigger;transport.Lines-=source.Lines;transport.Watermark-=source.Advance;
                if(transport is DeviceTransport device){device.BusyTrigger-=RejectBusy;device.TakeBurstCode=null;}
                try {foreach(var id in source.OpenTrays)station.Seal(id,(transport as DeviceTransport)?.Fault??"取像器停止，尚無完整行證據");}
                finally
                {
                    try {transport.Dispose();}
                    finally {lock(gate)ClearArmed();}
                }
            }
        }
    }
}
