using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media;
using AoiStation;
using DALSA.SaperaLT.SapClassBasic;

namespace CameraCaptureApp.Services
{
    internal partial class CameraService
    {
        internal event Action<int,Raster> RawStrip;
        internal event Action<string> CaptureFault;
        internal SapAcquisition.AcqEventType TrayTrigger {get;set;}=SapAcquisition.AcqEventType.ExternalTrigger;
        readonly object rawGate=new object();
        bool acceptingBuffers;
        internal void EnableBuffers(bool enabled){lock(rawGate)acceptingBuffers=enabled;}
        bool finiteBurst;
        int nextFrameRow;
        Action<int,long?,long?> burstFrame;
        internal void StartBurst(int frames,Action<int,long?,long?> frameReceived)
        {
            // The transfer itself stops after N EndOfFrame buffers, even if Compare keeps pulsing.
            System.Threading.Interlocked.Exchange(ref nextFrameRow,0);
            System.Threading.Volatile.Write(ref burstFrame,frameReceived);
            if(!_transfer.Snap(frames))throw new IOException(_status.CameraName+" 無法啟動 "+frames+" 幅連拍");
        }
        internal void StopStationCapture()
        {
            EnableBuffers(false);
            if(!finiteBurst){StopPreview();return;}
            System.Threading.Volatile.Write(ref burstFrame,null);
            if(_transfer==null || !_transfer.Initialized || !_transfer.Grabbing)return;
            if(!_transfer.Abort() && _transfer.Grabbing)throw new IOException("Sapera Abort 失敗");
            if(!_transfer.Wait(1000) && _transfer.Grabbing)throw new IOException("Sapera 停拍逾時");
        }
        internal void VerifyFrameGate(Layout layout,int camera)
        {
            finiteBurst=TrayStartSettings.UsesBurst(layout);
            int required=finiteBurst?layout.FrameHeight:layout.TotalLines;
            if(_buffers.Height!=required || _buffers.Format!=SapFormat.Mono8)
                throw new InvalidDataException("需使用 Mono8，板端影格需 "+required+" 行；實際 "+_buffers.Format+" × "+_buffers.Height);
            if(ReadAcquisitionIntParameterValue(SapAcquisition.Prm.EXT_FRAME_TRIGGER_ENABLE)!=(finiteBurst?0:1) ||
                ReadAcquisitionIntParameterValue(SapAcquisition.Prm.EXT_LINE_TRIGGER_ENABLE)!=(layout.Clock=="Encoder"?1:0))
                throw new InvalidDataException("板端 frame／line trigger 讀回與指定模式不符");
            var start=layout.DeviceSettings?.TrayStart;
            if((!finiteBurst || (start.Mode==TrayStartMode.CameraInput && start.Camera==camera)) && (_acquisition.EventType & TrayTrigger)==0)
                throw new InvalidDataException("板端無可用的外部盤觸發通知");
            if(layout.Clock=="FixedRate" && ReadAcquisitionIntParameterValue(SapAcquisition.Prm.INT_LINE_TRIGGER_ENABLE)!=1)
                throw new InvalidDataException("板端固定行頻來源未啟用");
        }
        internal string QueryReport(CameraCaptureApp.Models.CameraSettings settings,bool features)
        {
            _settings=settings.Clone();
            BuildLocationFromSettings();
            _acquisition=new SapAcquisition(_serverLocation);
            if(!_acquisition.Create())throw new IOException("無法開啟取像資源以讀取設定");
            _status.IsConnected=true;_status.CameraName=settings.CameraName;
            return features?ExportLiveFeatureReport():ExportAcquisitionParameterReport();
        }
        internal string ReadFeatures()
        {
            Func<string[],string> read=names=>names.Select(ReadNumericFeatureValue)
                .FirstOrDefault(v=>!string.IsNullOrWhiteSpace(v) && !v.StartsWith("<"))??"無法讀回";
            return "曝光 "+read(new[]{"ExposureTime","ExposureTimeAbs","ExposureTimeRaw"})+
                "　增益 "+read(new[]{"Gain","GainRaw"})+"　板端固定行頻 "+
                (ReadAcquisitionIntParameterValue(SapAcquisition.Prm.INT_LINE_TRIGGER_FREQ)?.ToString()??"無法讀回");
        }
        private void PublishRawBuffer(SapXferNotifyEventArgs args)
        {
            if(args.Trash)throw new IOException("Sapera Trash buffer，整盤影像不完整");
            int index=_buffers.Index;
            int width=_buffers.Width,height=_buffers.Height,pitch=_buffers.Pitch;
            int first=finiteBurst?System.Threading.Interlocked.Add(ref nextFrameRow,height)-height:0;
            if(finiteBurst)System.Threading.Volatile.Read(ref burstFrame)?.Invoke(first/height+1,null,null);
            if(_buffers.Format!=SapFormat.Mono8 || pitch<width)throw new InvalidDataException("相機像素格式或列距無效");
            IntPtr address;
            if(!_buffers.GetAddress(index,out address))throw new IOException("無法取得取像緩衝區");
            try
            {
                int step=Math.Max(1,Math.Min(256,4*1024*1024/width));
                for(int y=0;y<height;y+=step)
                {
                    var image=Raster.CopyMono8(address,width,height,pitch,y,Math.Min(step,height-y));
                    RawStrip?.Invoke(first+y,image);
                }
            }
            finally {_buffers.ReleaseAddress(index);}
        }
    }
}
