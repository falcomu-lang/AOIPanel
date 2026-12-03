using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using AoiStation;
using CameraCaptureApp.Forms;
using CameraCaptureApp.Services;

namespace Acceptance
{
    partial class Program
    {
        sealed class FaultingCamera : ITuningCamera
        {
            public bool Disposed;
            public bool HasSignal {get;set;}
            public int Connections, Starts;
            public void Connect(CameraDevice camera) { Connections++; }
            public string Start(bool single) { Starts++; return "已連線"; }
            public Raster TakeLatest() { throw new IOException("模擬相機失去訊號"); }
            public void Dispose() { Disposed=true; }
        }

        sealed class LargeTuningCamera : ITuningCamera
        {
            Raster frame;
            public byte[] ExpectedHash;
            CameraDevice camera;
            public void Connect(CameraDevice settings){camera=settings;}
            public bool HasSignal => camera!=null;
            public string Start(bool single)
            {
                frame=new Raster(16384,20000,System.Windows.Media.PixelFormats.Gray8);
                for(int y=0;y<frame.Height;y++)
                {
                    frame.Bytes[y*frame.Stride]=(byte)(camera.Id+y%251);
                    frame.Bytes[(y+1)*frame.Stride-1]=(byte)(camera.Id*7+y%199);
                }
                using(var hash=System.Security.Cryptography.SHA256.Create()) ExpectedHash=hash.ComputeHash(frame.Bytes);
                return "全尺寸測試來源";
            }
            public Raster TakeLatest(){var value=frame;frame=null;return value;}
            public void Dispose(){frame=null;}
        }

        static void LargeTuning()
        {
            StartLargeApplication();
            var dir=Fixture("large-tuning");
            var w=new MainWindow(new Station(new Archive(Fixture("large-tuning-archive"))),dir){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                OpenSettings(w,"相機設定");
                var cameras=new[]{w.DeviceOne,w.DeviceTwo,w.DeviceThree};
                var fixtures=cameras.Select(c=>new LargeTuningCamera()).ToArray();
                for(int i=0;i<cameras.Length;i++)
                {
                    var cam=cameras[i];var fixture=fixtures[i];
                    ((TabItem)cam.Parent).IsSelected=true;w.UpdateLayout();
                    cam.Server.Text="cam"+i;cam.Ccf.Text=Path.Combine(dir,"fixture.ccf");File.WriteAllText(cam.Ccf.Text,"fixture");
                    cam.CreatePhysicalCamera=()=>fixture;
                    cam.TuneConnect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,cam.TuneConnect));
                    Pump(()=>cam.TuneSnap.IsEnabled,"全尺寸連線");
                    cam.TuneSnap.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,cam.TuneSnap));
                    Pump(()=>cam.TuneStatus.Text.Contains("單張取像完成"),"全尺寸單拍",LargeTimeout);
                    Check(cam.TuneFrameInfo.Text.Contains("16384 × 20000"),"原圖尺寸");
                }
                for(int i=0;i<cameras.Length;i++)
                {
                    var cam=cameras[i];
                    ((TabItem)cam.Parent).IsSelected=true;w.UpdateLayout();
                    cam.TuneFrom.Text="16383,19999";cam.TuneTo.Text="16383,19997";
                    DialogRun<GrayScaleWaveformForm>(()=>cam.TuneWave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,cam.TuneWave)),dialog=>{
                        var data=(int[])typeof(GrayScaleWaveformForm).GetField("_grayValues",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(dialog);
                        Check(data.SequenceEqual(Enumerable.Range(0,3).Select(k=>(i+1)*7+(19999-k)%199)),"全尺寸右下角原圖波形");
                    });
                    string file=Path.Combine(dir,"CAM"+(i+1)+".tif");
                    cam.SnapshotPath=()=>file;
                    cam.TuneSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,cam.TuneSave));
                    Pump(()=>cam.TuneSave.IsEnabled && File.Exists(file),"全尺寸快照落盤",LargeTimeout);
                    using(var hash=System.Security.Cryptography.SHA256.Create())
                        Check(hash.ComputeHash(Raster.Load(file).Bytes).SequenceEqual(fixtures[i].ExpectedHash),"全尺寸快照雜湊");
                }
                Console.WriteLine("PASS LARGE TUNING: held three 16384 x 20000 Mono8 single shots; bottom-right waveform values and all three saved TIFF SHA-256 pixel hashes matched. Peak working set {0:F1} MiB.",
                    System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64/1048576.0);
            }
            finally {w.Close();}
        }

        static void CameraTuningWindow()
        {
            using(var idle=new SimulatedTuningCamera())
            {
                idle.Connect(new CameraDevice());
                Check(idle.HasSignal && idle.TakeLatest()==null,"已連線但未要求取像時應無影像");
            }
            byte[] padded={1,2,3,4,5,6,255,255,10,20,30,40,50,60,255,255};
            var address=Marshal.AllocHGlobal(padded.Length);
            try
            {
                Marshal.Copy(padded,0,address,padded.Length);
                var rgb=Raster.CopyPackedBuffer(address,2,2,8,0,2,System.Windows.Media.PixelFormats.Bgr24);
                Check(rgb.Bytes.SequenceEqual(new byte[]{1,2,3,4,5,6,10,20,30,40,50,60}),"RGB888 列距");
                using(var samples=new TuningGraySource(rgb))
                    Check(samples.GetGrayAt(1,0)==5 && samples.GetGrayAt(0,1)==20,"彩色波形 RGB 算術平均");
            }
            finally {Marshal.FreeHGlobal(address);}
            using(var firstOwner=new TuningResources())
            using(var other=new TuningResources())
            {
                firstOwner.Claim("Acquisition board#0");
                firstOwner.Claim("AcqDevice camera#0");
                other.Claim("Acquisition board#1");
                foreach(var duplicate in new[]{"Acquisition BOARD#0","AcqDevice CAMERA#0"})
                {
                    try { other.Claim(duplicate); throw new Exception("未阻擋重複資源 "+duplicate); }
                    catch(TuningResourceConflict) { }
                }
                firstOwner.Dispose();other.Claim("AcqDevice CAMERA#0");
            }
            string dir=Fixture("camera-tuning");
            var runtime=new Station(new Archive(Fixture("tuning-archive")));
            var window=new MainWindow(runtime,dir){ShowActivated=false,ShowInTaskbar=false};
            window.Show();
            try
            {
                OpenSettings(window,"相機設定");
                var cameras=new[]{window.DeviceOne,window.DeviceTwo,window.DeviceThree};
                void Select(int n) { ((TabItem)cameras[n].Parent).IsSelected=true; window.UpdateLayout(); }
                void Click(DeviceEditor cam,string name)
                {
                    var b=(Button)cam.FindName(name);
                    Check(b.IsEnabled && b.IsVisible,"調機按鈕不可用 "+name);
                    b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
                }
                int BasePixel(DeviceEditor cam)
                {
                    var bitmap=(System.Windows.Media.Imaging.BitmapSource)cam.TuneImage.Source;
                    var pixels=new byte[1];
                    bitmap.CopyPixels(new Int32Rect(100,24,1,1),pixels,1,0);
                    int sample=pixels[0];
                    bitmap.CopyPixels(new Int32Rect(20,124,1,1),pixels,1,0);
                    return Math.Min(sample,pixels[0]);
                }
                foreach(var cam in cameras)
                {
                    Select(Array.IndexOf(cameras,cam));
                    cam.TuneSource.SelectedIndex=1;
                    Click(cam,"TuneConnect");
                    Pump(()=>cam.TuneStart.IsEnabled,"連線後可預覽");
                    Click(cam,"TuneStart");
                    Pump(()=>cam.TuneImage.Source!=null,"首幅預覽");
                    string old=cam.TuneFrameInfo.Text;
                    Pump(()=>cam.TuneFrameInfo.Text!=old,"連續預覽");
                }
                Check(cameras.All(c=>c.HoldsCamera),"三機獨立預覽");
                Page(window,0);window.CaptureSource.SelectedIndex=1;
                Check(!window.StartDevice.IsEnabled && window.NextReady.Text.Contains("相機調機"),"生產與調機互鎖");
                window.CaptureSource.SelectedIndex=0;
                OpenSettings(window,"相機設定");
                var cam2=cameras[1];Select(1);
                Pump(()=>cam2.TuneImage.Source!=null,"CAM2 切頁還原");
                Check(BasePixel(cam2)==55,"CAM2 起始預覽像素");
                cam2.Exposure.Text="600";Click(cam2,"TuneApply");
                Pump(()=>cam2.TuneImage.Source!=null && BasePixel(cam2)==28,"只調曝光後預覽像素");
                cam2.Gain.Text="8";Click(cam2,"TuneApply");
                Pump(()=>cam2.TuneImage.Source!=null && cam2.TuneStatus.Text.Contains("600") && cam2.TuneStatus.Text.Contains("增益 8"),"調整曝光增益後恢復");
                Check(BasePixel(cam2)==49,"只調增益後預覽像素");
                string first=cam2.TuneFrameInfo.Text;
                Pump(()=>cam2.TuneFrameInfo.Text!=first,"調參後連續預覽");
                Check(cameras[0].HoldsCamera && cameras[2].HoldsCamera && cameras[0].Exposure.Text=="1200" && cameras[2].Gain.Text=="1","跨機參數隔離");
                // At x=100..105, y=24 the first simulated frame is outside the moving stripe.
                // Exposure 900 / 1200 times (1 + gain 8 / 8) gives a scale of 1.5.
                cam2.Exposure.Text="900";Click(cam2,"TuneSnap");
                Pump(()=>cam2.HoldsCamera && cam2.TuneStatus.Text.Contains("單張取像完成"),"取得一張新影像並保持連線");
                Render(window,"Tune-shot",192);
                cam2.TuneFrom.Text="100,24";cam2.TuneTo.Text="105,24";
                int[] expected=Enumerable.Range(100,6).Select(x=>(int)Math.Round((20+x/4+24/5)*1.5)).ToArray();
                DialogRun<GrayScaleWaveformForm>(()=>Click(cam2,"TuneWave"),dialog=>{
                    var data=(int[])typeof(GrayScaleWaveformForm).GetField("_grayValues",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(dialog);
                    Check(data.SequenceEqual(expected),"原圖取樣灰階與調參後期望不符");
                });
                Render(window,"Camera-tuning");
                foreach(string ext in new[]{"tif","png"})
                {
                    string file=Path.Combine(dir,"CAM2-原圖."+ext);
                    cam2.SnapshotPath=()=>file;
                    Click(cam2,"TuneSave");
                    Pump(()=>File.Exists(file) && cam2.TuneSave.IsEnabled,"原圖快照 "+ext);
                    var actual=Raster.Load(file);
                    Check(actual.Width==320 && actual.Height==160,"快照解析度");
                    for(int y=0;y<actual.Height;y++) for(int x=0;x<actual.Width;x++)
                    {
                        int signal=20+(x/4+y/5)%80+((x+5)%320<8?48:0);
                        Check(actual.Bytes[y*actual.Stride+x]==(byte)Math.Min(255,Math.Round(signal*1.5)),"逐像素核對快照");
                    }
                }
                var rawOptions=cam2.Read();
                rawOptions.Reference=rawOptions.Parameters();
                rawOptions.Reference.ImageSaveFormat=CameraCaptureApp.Models.ImageSaveFormat.UncompressedTif;
                cam2.Show(rawOptions);
                string rawPath=Path.Combine(dir,"CAM2-未壓縮.tif");
                cam2.SnapshotPath=()=>rawPath;Click(cam2,"TuneSave");
                Pump(()=>cam2.TuneSave.IsEnabled && File.Exists(rawPath),"未壓縮快照");
                using(var stream=File.OpenRead(rawPath))
                {
                    var decoder=new System.Windows.Media.Imaging.TiffBitmapDecoder(stream,
                        System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    var metadata=(System.Windows.Media.Imaging.BitmapMetadata)decoder.Frames[0].Metadata;
                    Check(Convert.ToInt32(metadata.GetQuery("/ifd/{ushort=259}"))==1,"TIFF Compression 應為 None");
                }
                cam2.TuneFrom.Text="-1,0";Click(cam2,"TuneWave");
                Check(cam2.TuneStatus.Text.Contains("座標"),"無效測線");
                Select(0);string prior=cameras[0].TuneFrameInfo.Text;
                Pump(()=>cameras[0].TuneFrameInfo.Text!=prior,"CAM2 單拍後 CAM1 仍取像");
                Click(cameras[0],"TuneStop");
                Check(cameras[2].HoldsCamera,"停止 CAM1 影響 CAM3");
                var bad=new FaultingCamera();
                Select(1);Click(cam2,"TuneStop");cam2.TuneSource.SelectedIndex=0;
                cam2.Server.Text="Fixture";cam2.Ccf.Text=Path.Combine(dir,"test.ccf");File.WriteAllText(cam2.Ccf.Text,"fixture");
                cam2.CreatePhysicalCamera=()=>bad;
                Check(!cam2.TuneStart.IsEnabled && !cam2.TuneSnap.IsEnabled,"未連線禁止取像");
                Click(cam2,"TuneConnect");
                Pump(()=>cam2.TuneStatus.Text.Contains("等待相機訊號"),"建立連線後等待訊號");
                Check(cam2.HoldsCamera && !bad.Disposed && !cam2.TuneStart.IsEnabled && !cam2.TuneSnap.IsEnabled && bad.Starts==0,"等待時誤拍或釋放");
                cam2.TuneConnect.BringIntoView();window.UpdateLayout();Render(window,"Tune-wait",192);
                bad.HasSignal=true;
                Pump(()=>cam2.TuneStart.IsEnabled && cam2.TuneSnap.IsEnabled,"保留連線後收到訊號");
                Check(bad.Connections==1 && bad.Starts==0,"就緒前自動開始或重連");
                Render(window,"Tune-ready",192);
                Click(cam2,"TuneStart");
                Pump(()=>bad.Disposed && !cam2.HoldsCamera,"訊號中斷清理");
                Check(bad.Connections==1 && bad.Starts==1,"開始預覽時重連");
                Check(cam2.TuneStatus.Text.Contains("失去訊號") && cameras[2].HoldsCamera,"斷線隔離");
                var waiting=new FaultingCamera();cam2.CreatePhysicalCamera=()=>waiting;
                Click(cam2,"TuneConnect");Pump(()=>cam2.TuneStatus.Text.Contains("等待相機訊號"),"第二次等待");
                Click(cam2,"TuneStop");
                Check(waiting.Disposed && waiting.Starts==0 && !cam2.HoldsCamera,"等待中取消應釋放連線");
                cam2.TuneSource.SelectedIndex=1;Click(cam2,"TuneConnect");Pump(()=>cam2.TuneSnap.IsEnabled,"模擬相機重連");Click(cam2,"TuneSnap");
                Pump(()=>cam2.TuneStatus.Text.Contains("單張取像完成"),"斷線後單拍復原");
                Pump(()=>cam2.TuneSnap.IsEnabled,"再次單拍就緒");string priorShot=cam2.TuneFrameInfo.Text;
                Click(cam2,"TuneSnap");Pump(()=>cam2.TuneFrameInfo.Text!=priorShot && cam2.TuneStatus.Text.Contains("單張取像完成"),"同一連線第二次單拍");
                Check(runtime.Current==null && !runtime.Store.Search("").Any(),"調機不建立生產盤");
                window.Close();
                Check(!cameras.Any(c=>c.HoldsCamera),"關閉釋放預覽");
                Console.WriteLine("PASS CONNECT-FIRST: waiting kept the original connection, preview and single shot disabled; signal arrival enabled both without starting; manual preview used the same connection; waiting cancelled safely; two single shots on one simulated connection.");
                Console.WriteLine("PASS CAMERA-TUNING: CAM1/2/3 simultaneous independent previews; CAM2 exposure/gain restart, fresh Snap, six grayscale samples and all 51200 pixels of PNG/TIFF confirmed; interlock, signal loss, restart, close, no production trays.");
            }
            finally { if(window.IsLoaded) window.Close(); }
        }
    }
}
