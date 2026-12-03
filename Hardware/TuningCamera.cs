using System;
using System.IO;
using System.Windows.Media;
using AoiStation;
using CameraCaptureApp.Models;
using CameraCaptureApp.Services;
using DALSA.SaperaLT.SapClassBasic;

namespace AoiHardware
{
    public sealed class TuningCamera : ITuningCamera
    {
        readonly TuningResources reservations = new TuningResources();
        readonly CameraService service = new CameraService();
        volatile string error;
        public bool HasSignal => service.Status.HasSignal;
        public void Connect(CameraDevice camera)
        {
            camera.Validate();
            var settings = camera.Parameters();
            if (string.IsNullOrWhiteSpace(settings.ServerName))
                settings.ServerName = SapManager.GetServerName(settings.ServerIndex);
            reservations.Claim("Acquisition " + settings.ServerName + "#" + settings.ResourceIndex);
            service.ClaimTuningFeature = path => reservations.Claim("AcqDevice " + path);
            // The maintenance session supplies its own line clock, independently of tray and wheel triggers.
            settings.TriggerMode = TriggerMode.Continuous;
            settings.ExternalFrameTriggerOneFrame = false;
            service.ApplySettings(settings);
            if (!service.Connect()) throw new IOException(service.Status.LastMessage);
        }
        bool singleShot;
        public string Start(bool single)
        {
            if (!HasSignal) throw new IOException("尚未偵測到相機訊號");
            error = null;
            service.CaptureFault -= OnFault;
            service.CaptureFault += OnFault;
            singleShot = single;
            service.BeginTuning();
            if (!(single ? service.CaptureFrame() : service.StartPreview())) throw new IOException(service.Status.LastMessage);
            return service.ReadFeatures();
        }
        void OnFault(string message) { error = message; }
        public Raster TakeLatest()
        {
            if (error != null) throw new IOException(error);
            var frame = service.TakeTuningFrame();
            if (frame != null && singleShot)
            {
                service.EndTuning();
                service.Status.IsCaptureInProgress = false;
                service.CaptureFault -= OnFault;
            }
            return frame;
        }
        public void Dispose()
        {
            try
            {
                service.EndTuning();
                service.CaptureFault -= OnFault;
                try { if (service.Status.IsPreviewing || service.Status.IsCaptureInProgress) service.StopPreview(); }
                finally { service.Disconnect(); }
            }
            finally
            {
                reservations.Dispose();
            }
        }
    }
}

namespace CameraCaptureApp.Services
{
    internal partial class CameraService
    {
        internal Action<string> ClaimTuningFeature;
        bool tuningEnabled;
        Raster tuningFrame;
        internal void BeginTuning()
        {
            if (_buffers.Format != SapFormat.Mono8 && _buffers.Format != SapFormat.RGB888)
                throw new IOException("調機支援 Mono8 或 RGB888，板端為 " + _buffers.Format);
            lock (rawGate) tuningEnabled = true;
        }
        internal void EndTuning()
        {
            lock (rawGate) { tuningEnabled = false; tuningFrame = null; }
        }
        internal Raster TakeTuningFrame()
        {
            return System.Threading.Interlocked.Exchange(ref tuningFrame, null);
        }
        void CopyTuningFrame(SapXferNotifyEventArgs args)
        {
            if (args.Trash) throw new IOException("調機收到了 Sapera Trash buffer");
            int index = _buffers.Index;
            if (!_buffers.GetAddress(index, out IntPtr address)) throw new IOException("調機無法取得取像緩衝區");
            try
            {
                var frame = Raster.CopyPackedBuffer(address,_buffers.Width,_buffers.Height,_buffers.Pitch,0,_buffers.Height,
                    _buffers.Format == SapFormat.Mono8 ? PixelFormats.Gray8 : PixelFormats.Bgr24);
                System.Threading.Interlocked.Exchange(ref tuningFrame, frame);
            }
            finally { _buffers.ReleaseAddress(index); }
        }
    }
}
