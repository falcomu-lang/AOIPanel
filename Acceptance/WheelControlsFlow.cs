using System;
using System.IO;
using System.Linq;
using System.Reflection;
using AoiStation;
using CameraCaptureApp.Forms;
using CameraCaptureApp.Services;
using Forms=System.Windows.Forms;
using System.Windows.Controls;

namespace Acceptance
{
    partial class Program
    {
        class WheelRegisters : IMeterWheelControl
        {
            public bool IsInitialized {get;private set;}
            public int Encoder,Compare,Increment;public bool Reverse;public byte Multiple,Card;
            public ushort Width;
            public readonly System.Collections.Generic.List<string> Writes=new System.Collections.Generic.List<string>();
            public Lsi8181ExtensionCompareChannel[] Channels;
            public void Open(byte card,byte multiple,int increment,ushort width,bool reverse,Lsi8181ExtensionCompareChannel[] channels)
            {Card=card;Multiple=multiple;Increment=increment;Width=width;Reverse=reverse;Channels=channels;IsInitialized=true;}
            public void Close(){IsInitialized=false;}
            public void Dispose(){Close();}
            public int ReadEncoder(){return Encoder;}
            public int ReadCompare(){return Compare;}
            public virtual void SetEncoder(int v){Encoder=v;Writes.Add("E "+v);}
            public void SetCompare(int v){Compare=v;Writes.Add("C "+v);}
            public void SetMultipleRate(byte v){Multiple=v;}
            public void SetCmpOutWidth(ushort v){Width=v;}
            public void SetCompareIncrement(int v){Increment=v;}
            public void SetReverseDirection(bool v){Reverse=v;}
            public void ApplyExtensionCompareChannels(Lsi8181ExtensionCompareChannel[] c){Channels=c;}
            public bool[] ReadExtensionCompareStatus(){return Channels.Select(c=>c.OutputState).ToArray();}
        }
        static T Field<T>(Forms.Form dialog,string name) where T:Forms.Control
        {
            return (T)dialog.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        }
        static void DialogRun<T>(Action open,Action<T> exercise) where T:Forms.Form
        {
            Exception failure=null;bool done=false;
            using(var timer=new Forms.Timer{Interval=120})
            {
                timer.Tick+=(s,e)=>{
                    var dialog=Forms.Application.OpenForms.OfType<T>().SingleOrDefault();if(dialog==null)return;
                    timer.Stop();
                    try{exercise(dialog);done=true;}catch(Exception ex){failure=ex;}
                    finally{if(!dialog.IsDisposed)dialog.Close();}
                };
                timer.Start();open();
            }
            if(failure!=null)throw new Exception("原設定視窗驗證失敗",failure);
            Check(done,"原設定視窗未啟動");
        }
        static void WheelControlsWindow(MainWindow w,string dir)
        {
            var registers=new WheelRegisters();w.MakeWheel=()=>registers;
            var table=Ui<ItemsControl>(w,"ChannelTable");
            Check(table.Items.Count==8 && Ui<ScrollViewer>(w,"WheelPage").IsVisible && !Ui<ScrollViewer>(w,"DevicePage").IsVisible,"獨立米輪頁");
            T Channel<T>(string name) where T:System.Windows.FrameworkElement
            {
                table.UpdateLayout();
                var presenter=(ContentPresenter)table.ItemContainerGenerator.ContainerFromIndex(7);
                presenter.ApplyTemplate();
                return (T)table.ItemTemplate.FindName(name,presenter);
            }
            Press(w,"WheelControl");
            Check(registers.IsInitialized && registers.Card==3 && registers.Multiple==2 && registers.Channels[7].Masked,"共用米輪連線參數");
            Ui<TextBox>(w,"EncoderValue").Text="-9";Press(w,"SetEncoder");
            Ui<TextBox>(w,"CompareValue").Text="17";Press(w,"SetCompare");
            Check(registers.Encoder==-9 && registers.Compare==17 && Ui<TextBlock>(w,"WheelState").Text.Contains("Encoder -9"),"手動 Set 與讀回");
            Press(w,"ClearEncoder");Press(w,"ClearCompare");
            Check(registers.Encoder==0 && registers.Compare==0,"手動 Clear");
            Ui<TextBox>(w,"WheelIncrement").Text="-7";Ui<TextBox>(w,"WheelWidth").Text="25";
            Ui<ComboBox>(w,"WheelMultiple").SelectedIndex=1;Ui<CheckBox>(w,"WheelReverse").IsChecked=true;
            var reverse=Ui<CheckBox>(w,"WheelReverse");
            reverse.RaiseEvent(new System.Windows.RoutedEventArgs(CheckBox.ClickEvent,reverse));
            Press(w,"ApplyMultiple");Press(w,"ApplyIncrement");Press(w,"ApplyWidth");
            Check(registers.Increment==-7 && registers.Width==25 && registers.Multiple==1 && registers.Reverse,"增量倍率反向脈寬");
            Channel<TextBox>("ChannelOffset").Text="-32768";Channel<CheckBox>("ChannelMask").IsChecked=false;
            Channel<CheckBox>("ChannelOutput").IsChecked=true;
            Press(w,"ApplyChannels");
            Check(registers.Channels[7].OffsetCompare==-32768 && registers.Channels[7].PulseWidth==65535 &&
                registers.Channels[7].OutputState && Channel<TextBlock>("ChannelStatus").Text=="ON","CMP7 寫入與即時讀回");
            Render(w,"Equipment-wheel-settings");
            Page(w,0);Ui<ComboBox>(w,"CaptureSource").SelectedIndex=1;
            Check(!Ui<Button>(w,"StartDevice").IsEnabled && Ui<TextBlock>(w,"NextReady").Text.Contains("調機"),"取像與調機應互斥");
            Ui<ComboBox>(w,"CaptureSource").SelectedIndex=0;OpenSettings(w,"米輪設定");
            Press(w,"WheelControl");Check(!registers.IsInitialized && !Ui<Button>(w,"ApplyChannels").IsEnabled,"離線操作狀態");
            Channel<CheckBox>("ChannelMask").IsChecked=true;
            Check(Channel<CheckBox>("ChannelOutput").IsChecked==false && !Channel<CheckBox>("ChannelOutput").IsEnabled,"遮罩清除輸出");
            Channel<TextBox>("ChannelOffset").Text="-32769";
            Press(w,"SaveWheelButton");Check(Ui<TextBlock>(w,"WheelMessage").Text.Contains("CMP7") &&
                Json.Load<DeviceProfile>(Path.Combine(dir,"devices.json")).Wheel.Channels()[7].OffsetCompare==-7,"拒絕無效偏移並保留原設定");
            Channel<TextBox>("ChannelOffset").Text="-32768";Press(w,"SaveWheelButton");
            OpenSettings(w,"相機設定");
            var third=Ui<DeviceEditor>(w,"DeviceThree");
            var exposure=(TextBox)third.FindName("Exposure");
            string originalExposure=exposure.Text;
            exposure.Text="invalid";
            OpenSettings(w,"米輪設定");Press(w,"SaveWheelButton");
            Check(Ui<TextBlock>(w,"WheelMessage").Text.StartsWith("已儲存"),"米輪儲存讀取到未儲存的相機欄位");
            Ui<TextBox>(w,"WheelCard").Text="invalid";
            OpenSettings(w,"相機設定");exposure.Text=originalExposure;Press(w,"SaveDevices");
            Check(Ui<TextBlock>(w,"DeviceMessage").Text.StartsWith("已儲存"),"相機儲存讀取到未儲存的米輪欄位");
            var saved=Json.Load<DeviceProfile>(Path.Combine(dir,"devices.json"));
            Check(saved.Wheel.Channels()[7].Masked && !saved.Wheel.Channels()[7].OutputState && saved.Wheel.Increment==-7 &&
                saved.Wheel.Encoder==-9 && saved.Wheel.Compare==17,"擴充比較與預設值未保存");
            registers.Writes.Clear();saved.Wheel.SetEncoder=true;saved.Wheel.ApplyPreset(registers);
            Check(registers.Writes.SequenceEqual(new[]{"C 17","E -9"}),"盤觸發預設應先寫 Compare 再寫 Encoder");
            var three=Ui<DeviceEditor>(w,"DeviceThree");
            DialogRun<CameraSettingsForm>(()=>((Button)three.FindName("Advanced")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent)),form=>{
                Check(!Field<Forms.CheckBox>(form,"checkBoxExternalFrameTriggerOneFrameCompareFromEncoder").Visible &&
                    !Field<Forms.CheckBox>(form,"checkBoxExternalFrameTriggerOneFrameSetEncoderOnTrigger").Visible,"相機頁仍有米輪設定");
                Field<Forms.NumericUpDown>(form,"numericGain").Value=4;
                Field<Forms.Button>(form,"buttonOk").PerformClick();
            });
            Press(w,"SaveDevices");
            Check(three.Read().Gain==4 && three.Read().Reference.DeviceFeatureResourceIndex==5,"原相機設定回寫");
            string dest=Path.Combine(dir,"export.ini");
            w.ChooseIniDestination=()=>dest;
            ((Button)three.FindName("ExportIni")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            var ini=new SettingsService(dest).Load();
            Check(ini.Gain==4 && ini.MeterWheelExtensionCompareMask==128 && ini.MeterWheelExtensionCompareOffsets.EndsWith("-32768") &&
                ini.MeterWheelMultipleRate==1 && ini.DeviceFeatureServerName=="feature3" && ini.Length==5000,"參考程式 INI 回讀");
            var relaunched=new MainWindow(new Station(new Archive(Fixture("wheel-reopen"))),dir){ShowActivated=false,ShowInTaskbar=false};
            var reopenedRegisters=new WheelRegisters();relaunched.MakeWheel=()=>reopenedRegisters;
            relaunched.Show();
            try
            {
                OpenSettings(relaunched,"米輪設定");
                Check(Ui<TextBox>(relaunched,"WheelCard").Text=="3" && Ui<TextBox>(relaunched,"WheelIncrement").Text=="-7","重開站台未載入米輪設定");
                Press(relaunched,"WheelControl");
                Check(reopenedRegisters.Channels[7].Masked && reopenedRegisters.Channels[7].OffsetCompare==-32768,"重開站台未載入 CMP7");
            }
            finally { relaunched.Close(); }
            Check(!reopenedRegisters.IsInitialized,"關閉主視窗未釋放米輪");
            Console.WriteLine("PASS REFERENCE-SETTINGS: original camera form and dedicated shared WPF wheel page, manual/capture exclusion, invalid CMP save rejected, one card, manual Set/Clear, CMP0-7 mask/offset/output/status, signed increment, pulse width, multiply, reverse, offline edits and INI round trip.");
        }
    }
}
