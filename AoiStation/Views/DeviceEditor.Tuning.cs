using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using CameraCaptureApp.Forms;
using CameraCaptureApp.Models;
using Microsoft.Win32;
using PixelPoint = System.Drawing.Point;

namespace AoiStation
{
    public partial class DeviceEditor
    {
        ITuningCamera tuning;
        CameraDevice activeSettings;
        Raster displayed;
        bool operating, saving, captureOne, pickingEnd, available;
        bool acquiring;
        bool? lastIdleSignal;
        long frameNumber;
        DateTime frameDeadline;
        TimeSpan frameTimeout;
        internal bool TuningBusy => operating || saving;
        internal bool HoldsCamera => operating || tuning != null;
        internal event Action TuningChanged;
        internal Func<string> SnapshotPath;
        internal Func<ITuningCamera> CreatePhysicalCamera = () =>
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AoiHardware.dll");
            return (ITuningCamera)Activator.CreateInstance(Assembly.LoadFrom(path).GetType("AoiHardware.TuningCamera",true));
        };

        internal void UpdateTuning(bool canStart)
        {
            available = canStart;
            bool ready = !operating && tuning != null && tuning.HasSignal;
            TuneConnect.IsEnabled = canStart && !HoldsCamera;
            TuneStart.IsEnabled = canStart && ready && !acquiring;
            TuneApply.IsEnabled = canStart && ready && acquiring && !captureOne;
            TuneSnap.IsEnabled = canStart && ready && !captureOne;
            TuneStop.IsEnabled = !operating && tuning != null;
            TuneSource.IsEnabled = !HoldsCamera;
            TuneSave.IsEnabled = displayed != null && !saving;
            TuneWave.IsEnabled = displayed != null;

            if (tuning == null || operating) return;
            if (!acquiring)
            {
                if (lastIdleSignal != ready)
                    TuneStatus.Text = ready ? "相機已連線，訊號就緒，可開始預覽或拍一張" : "已建立連線，等待相機訊號";
                lastIdleSignal = ready;
                return;
            }
            try
            {
                var frame = tuning.TakeLatest();
                if (frame == null)
                {
                    if (DateTime.UtcNow > frameDeadline) throw new IOException(captureOne ? "單張取像逾時" : "預覽等待影像逾時");
                    return;
                }
                frameDeadline = DateTime.UtcNow + frameTimeout;
                if (IsVisible || captureOne) DisplayTuneFrame(frame);
                if (captureOne)
                {
                    acquiring = captureOne = false;
                    lastIdleSignal = true;
                    TuneStatus.Text = "單張取像完成，相機保持連線";
                }
            }
            catch (Exception ex) { EndTune("調機失敗　" + ex.GetBaseException().Message); }
        }

        async void ConnectTune(object sender, RoutedEventArgs e)
        {
            if (!available || HoldsCamera) return;
            operating = true;
            ITuningCamera next = null;
            try
            {
                var requested = Read();
                bool simulated = TuneSource.SelectedIndex == 1;
                if (!simulated) requested.Validate();
                ClearDisplay();
                TuneStatus.Text = "正在連線相機…";
                TuningChanged?.Invoke();
                await Task.Run(() =>
                {
                    next = simulated ? new SimulatedTuningCamera() : CreatePhysicalCamera();
                    next.Connect(requested);
                });
                activeSettings = requested;
                tuning = next;
                next = null;
                lastIdleSignal = null;
            }
            catch (Exception ex) { TuneStatus.Text = "相機連線失敗　" + ex.GetBaseException().Message; }
            finally
            {
                try { next?.Dispose(); }
                catch (Exception ex) { TuneStatus.Text += "　釋放失敗：" + ex.GetBaseException().Message; }
                operating = false;
                TuningChanged?.Invoke();
            }
        }

        async void StartTune(object sender, RoutedEventArgs e)
        {
            if (!available || operating || tuning == null || !tuning.HasSignal || captureOne ||
                (sender == TuneStart && acquiring) || (sender == TuneApply && !acquiring)) return;
            bool single = sender == TuneSnap;
            bool sim = TuneSource.SelectedIndex == 1;
            CameraDevice requested;
            try
            {
                requested = Json.Copy(activeSettings);
                if (!decimal.TryParse(Exposure.Text,out decimal exposure) || exposure <= 0 ||
                    !decimal.TryParse(Gain.Text,out decimal gain) || gain < 0) throw new FormatException("請確認曝光與增益");
                requested.Exposure = exposure;
                requested.Gain = gain;
                if (!sim) requested.Validate();
            }
            catch (Exception ex) { TuneStatus.Text = ex.Message; return; }
            operating = true;
            var previous = tuning;
            bool reconnect = acquiring || requested.Exposure != activeSettings.Exposure || requested.Gain != activeSettings.Gain;
            TuningChanged?.Invoke();
            TuneStatus.Text = single ? "正在拍攝單張…" : "正在啟動預覽…";
            ITuningCamera next = null;
            try
            {
                ClearDisplay();
                string readings = await Task.Run(() =>
                {
                    if (reconnect)
                    {
                        previous.Dispose();
                        next = sim ? new SimulatedTuningCamera() : CreatePhysicalCamera();
                        next.Connect(requested);
                    }
                    else next = previous;
                    return next.HasSignal ? next.Start(single) : null;
                });
                activeSettings = requested;
                acquiring = readings != null;
                captureOne = acquiring && single;
                lastIdleSignal = null;
                frameTimeout = TimeSpan.FromSeconds(Math.Min(86400, 15 + 2.0 * requested.Parameters().Length / (double)requested.Rate));
                frameDeadline = DateTime.UtcNow + frameTimeout;
                tuning = next;
                next = null;
                TuneStatus.Text = acquiring ? (single ? "等待單張" : "即時預覽") + "　" + readings : "已建立連線，等待相機訊號";
            }
            catch (Exception ex)
            {
                tuning = null;
                acquiring = captureOne = false;
                TuneStatus.Text = "調機失敗　" + ex.GetBaseException().Message;
            }
            finally
            {
                try { next?.Dispose(); }
                catch (Exception ex) { TuneStatus.Text += "　釋放失敗：" + ex.GetBaseException().Message; }
                operating = false;
                TuningChanged?.Invoke();
            }
        }

        void ClearDisplay()
        {
            displayed = null;
            TuneImage.Source = null;
            TuneLine.Visibility = Visibility.Collapsed;
            TuneFrameInfo.Text = "";
            pickingEnd = false;
        }

        internal void CloseTuning()
        {
            var old = tuning;
            tuning = null;
            acquiring = captureOne = false;
            lastIdleSignal = null;
            old?.Dispose();
        }

        void EndTune(string message)
        {
            try { CloseTuning(); TuneStatus.Text = message; }
            catch (Exception ex) { TuneStatus.Text = message + "　釋放失敗：" + ex.GetBaseException().Message; }
            TuningChanged?.Invoke();
        }

        void StopTune(object sender, RoutedEventArgs e) { if (!operating) EndTune("已停止，保留最後影像"); }

        void DisplayTuneFrame(Raster frame)
        {
            bool newSize = displayed == null || displayed.Width != frame.Width || displayed.Height != frame.Height;
            double scale = Math.Min(1, Math.Min(900.0/frame.Width, 320.0/frame.Height));
            var preview = scale == 1 ? frame : frame.Sample(new Box { W=frame.Width, H=frame.Height },
                Math.Max(1,(int)(frame.Width*scale)), Math.Max(1,(int)(frame.Height*scale)));
            TuneImage.Source = preview.Bitmap();
            displayed = frame;
            frameNumber++;
            TuneFrameInfo.Text = (TuneSource.SelectedIndex==1 ? "模擬" : "實機") + " CAM " + camera +
                "　影像 " + frameNumber + "　" + frame.Width + " × " + frame.Height;
            if (newSize)
            {
                TuneFrom.Text = "0," + frame.Height/2;
                TuneTo.Text = (frame.Width-1) + "," + frame.Height/2;
                DrawTuneLine();
            }
            TuneSave.IsEnabled = !saving;
            TuneWave.IsEnabled = true;
        }

        void PickTunePoint(object sender, MouseButtonEventArgs e)
        {
            if (displayed == null) return;
            var source = (BitmapSource)TuneImage.Source;
            double scale = Math.Min(TuneImage.ActualWidth/source.PixelWidth, TuneImage.ActualHeight/source.PixelHeight);
            var cursor = e.GetPosition(TuneImage);
            double w = source.PixelWidth*scale, h = source.PixelHeight*scale;
            double x = cursor.X-(TuneImage.ActualWidth-w)/2, y = cursor.Y-(TuneImage.ActualHeight-h)/2;
            if (x<0 || y<0 || x>=w || y>=h) return;
            string point = (int)(x*displayed.Width/w) + "," + (int)(y*displayed.Height/h);
            if (pickingEnd) TuneTo.Text = point; else TuneFrom.Text = point;
            pickingEnd = !pickingEnd;
        }

        void TunePointChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) { DrawTuneLine(); }
        void TuneSizeChanged(object sender, SizeChangedEventArgs e) { DrawTuneLine(); }

        void DrawTuneLine()
        {
            if (displayed == null || TuneLine == null || TuneTo == null) return;
            var source = (BitmapSource)TuneImage.Source;
            double scale = Math.Min(TuneImage.ActualWidth/source.PixelWidth, TuneImage.ActualHeight/source.PixelHeight);
            double width = source.PixelWidth*scale, height = source.PixelHeight*scale;
            var origin = TuneImage.TranslatePoint(new Point(0,0),(UIElement)TuneLine.Parent);
            double left = origin.X+(TuneImage.ActualWidth-width)/2;
            double top = origin.Y+(TuneImage.ActualHeight-height)/2;
            try
            {
                var start = ParsePoint(TuneFrom.Text,displayed);
                var end = ParsePoint(TuneTo.Text,displayed);
                TuneLine.X1 = left+(start.X+0.5)*width/displayed.Width;
                TuneLine.X2 = left+(end.X+0.5)*width/displayed.Width;
                TuneLine.Y1 = top+(start.Y+0.5)*height/displayed.Height;
                TuneLine.Y2 = top+(end.Y+0.5)*height/displayed.Height;
                TuneLine.Visibility = Visibility.Visible;
            }
            catch (FormatException) { TuneLine.Visibility = Visibility.Collapsed; }
        }

        static PixelPoint ParsePoint(string text, Raster frame)
        {
            var parts = text.Split(',');
            if (parts.Length != 2 || !int.TryParse(parts[0],out int x) || !int.TryParse(parts[1],out int y) ||
                x<0 || y<0 || x>=frame.Width || y>=frame.Height) throw new FormatException("請輸入影像內的 X,Y 座標");
            return new PixelPoint(x,y);
        }

        void ShowTuneWave(object sender, RoutedEventArgs e)
        {
            var frame = displayed;
            if (frame == null) return;
            try
            {
                var points = TuningGraySource.BuildLinePoints(ParsePoint(TuneFrom.Text,frame), ParsePoint(TuneTo.Text,frame));
                using (var dialog = new GrayScaleWaveformForm(new TuningGraySource(frame), points))
                {
                    dialog.Text = TuneFrameInfo.Text + "　灰階波形";
                    dialog.ShowDialog(new DeviceOwner(new WindowInteropHelper(Window.GetWindow(this)).Handle));
                }
            }
            catch (Exception ex) { TuneStatus.Text = ex.GetBaseException().Message; }
        }

        async void SaveTuneFrame(object sender, RoutedEventArgs e)
        {
            var frame = displayed;
            if (frame == null || saving) return;
            string label = TuneFrameInfo.Text;
            saving = true;
            TuneSave.IsEnabled = false;
            try
            {
                var format = saved.Reference?.ImageSaveFormat ?? ImageSaveFormat.Tif;
                var dialog = new SaveFileDialog { Filter="PNG 原圖|*.png|TIFF 原圖|*.tif|未壓縮 TIFF 原圖|*.tif", FilterIndex=(int)format+1, FileName="CAM"+camera+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmssfff") };
                string path = SnapshotPath != null ? SnapshotPath() : dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
                if (path == null) return;
                string ext = Path.GetExtension(path);
                bool png = ext.Equals(".png",StringComparison.OrdinalIgnoreCase);
                if (!png && !ext.Equals(".tif",StringComparison.OrdinalIgnoreCase) && !ext.Equals(".tiff",StringComparison.OrdinalIgnoreCase))
                    throw new IOException("快照副檔名須為 .png、.tif 或 .tiff");
                var compression = dialog.FilterIndex == 3 ? TiffCompressOption.None : TiffCompressOption.Zip;
                await Task.Run(() =>
                {
                    string temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try
                    {
                        BitmapEncoder encoder = png
                            ? (BitmapEncoder)new PngBitmapEncoder() : new TiffBitmapEncoder{Compression=compression};
                        encoder.Frames.Add(BitmapFrame.Create(frame.Bitmap()));
                        using (var stream=File.Create(temp)) encoder.Save(stream);
                        if (File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
                    }
                    finally { if(File.Exists(temp)) File.Delete(temp); }
                });
                TuneStatus.Text = "已存快照　" + label + "　" + path;
            }
            catch (Exception ex) { TuneStatus.Text = "快照失敗　" + ex.GetBaseException().Message; }
            finally { saving=false; TuneSave.IsEnabled=displayed!=null; }
        }
    }
}
