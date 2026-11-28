using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using CameraCaptureApp.Forms;
using CameraCaptureApp.Models;
using CameraCaptureApp.Services;

namespace AoiStation
{
    internal sealed class WheelChannelRow : INotifyPropertyChanged
    {
        readonly byte index;
        bool masked, output;
        string status;
        public string Name => "CMP" + index;
        public string Offset { get; set; }
        public string Width { get; set; }
        public bool Masked
        {
            get => masked;
            set
            {
                masked = value;
                if (value) Output = false;
                Changed(nameof(Masked));
                Changed(nameof(OutputEnabled));
            }
        }
        public bool OutputEnabled => !masked;
        public bool Output
        {
            get => output;
            set { output = !masked && value; Changed(nameof(Output)); }
        }
        public string Status
        {
            get => status;
            set { if (status != value) { status = value; Changed(nameof(Status)); } }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        public WheelChannelRow(Lsi8181ExtensionCompareChannel channel)
        {
            index = channel.Channel;
            Offset = channel.OffsetCompare.ToString();
            Width = channel.PulseWidth.ToString();
            Masked = channel.Masked;
            Output = channel.OutputState;
            Status = "—";
        }
        public Lsi8181ExtensionCompareChannel Read()
        {
            if (!short.TryParse(Offset, out short offset))
                throw new FormatException(Name + " 的比較偏移須為 −32768 至 32767");
            if (!ushort.TryParse(Width, out ushort width))
                throw new FormatException(Name + " 的脈寬須為 0 至 65535");
            return new Lsi8181ExtensionCompareChannel { Channel = index, Masked = Masked,
                OutputState = Output, OffsetCompare = offset, PulseWidth = width };
        }
    }

    public partial class MainWindow
    {
        internal Func<IMeterWheelControl> MakeWheel { get; set; } = () => new Lsi8181MeterWheelService();
        IMeterWheelControl manualWheel;
        WheelChannelRow[] wheelRows;
        DateTime nextManualPoll;
        void ShowChannels(WheelDevice model)
        {
            wheelRows = model.Channels().Select(c => new WheelChannelRow(c)).ToArray();
            ChannelTable.ItemsSource = wheelRows;
        }

        WheelDevice WheelWithChannels()
        {
            var wheel = ReadWheel();
            var s = CameraSettings.CreateDefault();
            wheel.WriteTo(s);
            var channels = wheelRows.Select(row => row.Read()).ToArray();
            MeterWheelControlForm.SaveExtensionCompareChannelsToSettings(s, channels, null);
            var result = WheelDevice.From(s);
            result.HasExtensions = wheel.HasExtensions || result.ExtensionOffsets != wheel.ExtensionOffsets ||
                result.ExtensionWidths != wheel.ExtensionWidths || result.ExtensionMask != wheel.ExtensionMask ||
                result.ExtensionOutputs != wheel.ExtensionOutputs;
            return result;
        }

        void PersistWheel(WheelDevice wheel)
        {
            var edited = Json.Copy(devices);
            edited.Wheel = wheel;
            edited.Save(devicePath);
            devices = edited;
        }

        void SaveWheel(object sender, RoutedEventArgs e)
        {
            try { PersistWheel(WheelWithChannels()); WheelMessage.Text = "已儲存，下次連線時套用"; }
            catch (Exception ex) { WheelMessage.Text = "儲存失敗　" + ex.GetBaseException().Message; }
        }

        void ImportWheel(object sender, RoutedEventArgs e)
        {
            if (manualWheel != null) return;
            try
            {
                var files = ChooseFiles("參考程式設定|*.ini", false);
                if (files == null) return;
                var wheel = WheelDevice.From(ReadReferenceIni(files[0]));
                PersistWheel(wheel);
                ShowWheel(wheel);
                WheelMessage.Text = "已從 INI 儲存共用米輪與 CMP0–7，下次連線套用";
            }
            catch (Exception ex) { WheelMessage.Text = "匯入失敗　" + ex.GetBaseException().Message; }
        }

        void CloseManualWheel()
        {
            var service = manualWheel;
            manualWheel = null;
            try { service?.Dispose(); }
            catch (Exception ex) { WheelMessage.Text = "米輪中斷連線失敗　" + ex.GetBaseException().Message; }
            if (wheelRows != null) foreach (var row in wheelRows) row.Status = "—";
        }

        void ToggleWheel(object sender, RoutedEventArgs e)
        {
            if (hardware != null || hardwareBusy) return;
            if (manualWheel != null)
            {
                WheelMessage.Text = "已結束調機";
                CloseManualWheel();
            }
            else
            {
                try
                {
                    var wheel = WheelWithChannels();
                    manualWheel = MakeWheel();
                    manualWheel.Open(wheel.Card, wheel.Multiple, wheel.Increment, wheel.Width,
                        wheel.Reverse, wheel.HasExtensions ? wheel.Channels() : null);
                    nextManualPoll = DateTime.MinValue;
                    WheelMessage.Text = "調機連線中，完成後請中斷連線以啟動取像";
                }
                catch (Exception ex)
                {
                    CloseManualWheel();
                    WheelMessage.Text = "連線失敗　" + ex.GetBaseException().Message;
                }
            }
            RefreshView();
        }

        void ApplyWheel(object sender, RoutedEventArgs e)
        {
            if (manualWheel == null) return;
            try
            {
                if (sender == ApplyChannels)
                    manualWheel.ApplyExtensionCompareChannels(wheelRows.Select(row => row.Read()).ToArray());
                else if (sender == ApplyMultiple)
                    manualWheel.SetMultipleRate(checked((byte)WheelMultiple.SelectedIndex));
                else if (sender == ApplyIncrement)
                    manualWheel.SetCompareIncrement(int.Parse(WheelIncrement.Text));
                else if (sender == ApplyWidth)
                    manualWheel.SetCmpOutWidth(ushort.Parse(WheelWidth.Text));
                else if (sender == WheelReverse)
                    manualWheel.SetReverseDirection(WheelReverse.IsChecked == true);
                WheelMessage.Text = "已寫入卡片，按「儲存米輪設定」可供下次連線使用";
                nextManualPoll = DateTime.MinValue;
                UpdateDeviceControls();
            }
            catch (Exception ex) { WheelMessage.Text = "寫入失敗　" + ex.GetBaseException().Message; }
        }

        void WriteRegister(object sender, RoutedEventArgs e)
        {
            if (manualWheel == null) return;
            try
            {
                if (sender == ClearEncoder || sender == SetEncoder)
                    manualWheel.SetEncoder(sender == ClearEncoder ? 0 : int.Parse(EncoderValue.Text));
                else
                    manualWheel.SetCompare(sender == ClearCompare ? 0 : int.Parse(CompareValue.Text));
                nextManualPoll = DateTime.MinValue;
                UpdateDeviceControls();
            }
            catch (Exception ex) { WheelMessage.Text = "暫存器寫入失敗　" + ex.GetBaseException().Message; }
        }

        void UpdateWheelControls(bool idle)
        {
            bool connected = manualWheel != null;
            WheelControl.Content = connected ? "中斷調機連線" : "連線調機";
            WheelControl.IsEnabled = idle || connected;
            WheelCard.IsEnabled = ImportWheelButton.IsEnabled = !connected;
            ApplyChannels.IsEnabled = ApplyMultiple.IsEnabled = ApplyIncrement.IsEnabled = ApplyWidth.IsEnabled = connected;
            SetCompare.IsEnabled = ClearCompare.IsEnabled = SetEncoder.IsEnabled = ClearEncoder.IsEnabled = connected;
            if (!connected)
            {
                WheelState.Text = encoder.HasValue ? "取像中 · 米輪已連線　Encoder " + encoder + "　Compare " + compare :
                    hardware != null && hardwareLayout.Clock == "Encoder" ? "取像中 · 等待米輪讀值" : "米輪未連線";
                return;
            }
            if (DateTime.UtcNow < nextManualPoll) return;
            nextManualPoll = DateTime.UtcNow.AddMilliseconds(500);
            try
            {
                int currentEncoder = manualWheel.ReadEncoder();
                int currentCompare = manualWheel.ReadCompare();
                var status = manualWheel.ReadExtensionCompareStatus();
                for (int i = 0; i < wheelRows.Length; i++) wheelRows[i].Status = status[i] ? "ON" : "OFF";
                WheelState.Text = "調機中　Encoder " + currentEncoder + "　Compare " + currentCompare;
            }
            catch (Exception ex)
            {
                CloseManualWheel();
                WheelMessage.Text = "米輪讀取失敗　" + ex.GetBaseException().Message;
                UpdateWheelControls(idle);
            }
        }
    }
}
