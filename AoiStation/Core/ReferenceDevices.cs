using System;
using System.IO;
using CameraCaptureApp.Forms;
using CameraCaptureApp.Models;
using CameraCaptureApp.Services;

namespace AoiStation
{
    public interface ISetupRig
    {
        CameraSettings ChooseResource(CameraSettings settings,bool features,IntPtr owner);
        string ReadReport(CameraSettings settings,bool features);
        DeviceReading Probe(CameraDevice camera,Layout layout);
    }
    public partial class CameraDevice
    {
        public CameraSettings Reference {get;set;}
        public bool FollowMasterLength {get;set;}=true;
        public bool FollowMasterTrigger {get;set;}=true;
        public CameraSettings Parameters()
        {
            var s=Reference?.Clone()??CameraSettings.CreateDefault();
            s.ServerName=Server;s.ResourceIndex=Resource;s.ConfigFilePath=Ccf;
            s.ExposureTime=Exposure;s.Gain=Gain;s.InternalLineRate=Rate;
            return s;
        }
        public void Take(CameraSettings s)
        {
            Reference=s.Clone();Server=s.ServerName;Resource=s.ResourceIndex;Ccf=s.ConfigFilePath;
            Exposure=s.ExposureTime;Gain=s.Gain;Rate=s.InternalLineRate;
        }
        public CameraSettings ForLayout(Layout layout)
        {
            var s=Parameters();
            bool burst=TrayStartSettings.UsesBurst(layout);
            if(FollowMasterLength)s.Length=burst?layout.FrameHeight:layout.TotalLines;
            if(FollowMasterTrigger)
            {
                s.TriggerMode=layout.Clock=="Encoder"?TriggerMode.ExternalTrigger:TriggerMode.Continuous;
                s.ExternalFrameTriggerOneFrame=!burst;
            }
            return s;
        }
        public void ValidateCapture(Layout layout)
        {
            var s=ForLayout(layout);
            bool burst=TrayStartSettings.UsesBurst(layout);
            int required=burst?layout.FrameHeight:layout.TotalLines;
            if(s.Length!=required || s.ExternalFrameTriggerOneFrame==burst ||
                s.TriggerMode!=(layout.Clock=="Encoder"?TriggerMode.ExternalTrigger:TriggerMode.Continuous))
                throw new InvalidDataException("CAM "+Id+" 的 Length 或 Trigger Mode 與主配方不符；需 "+required+" 行，External Trigger One Frame "+(burst?"關":"開"));
        }
    }
    public partial class WheelDevice
    {
        public bool HasExtensions {get;set;}
        public int ExtensionMask {get;set;}
        public string ExtensionOffsets {get;set;}="0,0,0,0,0,0,0,0";
        public string ExtensionWidths {get;set;}="0,0,0,0,0,0,0,0";
        public int ExtensionOutputs {get;set;}
        internal void ApplyPreset(IMeterWheelControl wheel,Action<string> written=null)
        {
            if(!SetCompare)return;
            try{wheel.SetCompare(Compare);}
            catch(Exception ex){throw new IOException("Compare="+Compare+" 寫入失敗　"+ex.Message,ex);}
            written?.Invoke("Compare="+Compare);
            if(SetEncoder)
            {
                try{wheel.SetEncoder(Encoder);}
                catch(Exception ex){throw new IOException("Encoder="+Encoder+" 寫入失敗　"+ex.Message,ex);}
                written?.Invoke("Encoder="+Encoder);
            }
        }
        public void WriteTo(CameraSettings s)
        {
            s.MeterWheelCardId=Card;s.MeterWheelMultipleRate=Multiple;s.MeterWheelReverseDirection=Reverse;
            s.MeterWheelCompareIncrement=Increment;s.MeterWheelCmpOutWidth=Width;s.MeterWheelEncoderValue=Encoder;s.MeterWheelCompareValue=Compare;
            s.ExternalFrameTriggerOneFrameCompareFromEncoder=SetCompare;s.ExternalFrameTriggerOneFrameSetEncoderOnTrigger=SetEncoder;
            s.MeterWheelExtensionCompareMask=ExtensionMask;s.MeterWheelExtensionCompareOffsets=ExtensionOffsets;
            s.MeterWheelExtensionComparePulseWidths=ExtensionWidths;s.MeterWheelExtensionCompareOutputStates=ExtensionOutputs;
        }
        public static WheelDevice From(CameraSettings s)
        {
            var w=new WheelDevice{HasExtensions=true,Card=checked((byte)s.MeterWheelCardId),Multiple=checked((byte)s.MeterWheelMultipleRate),
                Reverse=s.MeterWheelReverseDirection,Increment=s.MeterWheelCompareIncrement,Width=checked((ushort)s.MeterWheelCmpOutWidth),
                Encoder=s.MeterWheelEncoderValue,Compare=s.MeterWheelCompareValue,SetCompare=s.ExternalFrameTriggerOneFrameCompareFromEncoder,
                SetEncoder=s.ExternalFrameTriggerOneFrameSetEncoderOnTrigger,ExtensionMask=s.MeterWheelExtensionCompareMask,
                ExtensionOutputs=s.MeterWheelExtensionCompareOutputStates,ExtensionOffsets=s.MeterWheelExtensionCompareOffsets,
                ExtensionWidths=s.MeterWheelExtensionComparePulseWidths};
            w.Validate();return w;
        }
        internal Lsi8181ExtensionCompareChannel[] Channels()
        {
            var s=CameraSettings.CreateDefault();WriteTo(s);
            return MeterWheelControlForm.CreateExtensionCompareChannelsFromSettings(s);
        }
    }
}
