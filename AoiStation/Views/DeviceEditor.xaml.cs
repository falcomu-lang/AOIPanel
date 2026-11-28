using Microsoft.Win32;
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
namespace AoiStation
{
    public partial class DeviceEditor : UserControl
    {
        CameraDevice saved;
        int camera;
        public event Action<DeviceEditor> AdvancedRequested,ImportRequested,ExportRequested;
        void OpenAdvanced(object s,RoutedEventArgs e){AdvancedRequested(this);}
        void Import(object s,RoutedEventArgs e){ImportRequested(this);}
        void Export(object s,RoutedEventArgs e){ExportRequested(this);}
        public event Action<DeviceEditor> ApplyRequested;
        public DeviceEditor(){InitializeComponent();}
        public void Show(CameraDevice c)
        {
            saved=Json.Copy(c);MasterLength.IsChecked=c.FollowMasterLength;MasterTrigger.IsChecked=c.FollowMasterTrigger;
            var original=c.Parameters();
            OriginalInfo.Text="原相機設定　Length "+original.Length+"　"+original.TriggerMode+"　External Trigger One Frame "+(original.ExternalFrameTriggerOneFrame?"開":"關");
            camera=c.Id;Server.Text=c.Server;Resource.Text=c.Resource.ToString();Ccf.Text=c.Ccf;TriggerInput.SelectedIndex=c.TriggerInput-1;
            Exposure.Text=c.Exposure.ToString();Gain.Text=c.Gain.ToString();Rate.Text=c.Rate.ToString();
            ApplyCamera.Content="套用至 CAM "+camera;Reading="待連線套用";
        }
        public string Reading {set {Readback.Text=value;}}
        public CameraDevice Read()
        {
            int r;decimal e,g,h;
            if(!int.TryParse(Resource.Text,out r) || r<0 || !decimal.TryParse(Exposure.Text,out e) || e<=0 ||
                !decimal.TryParse(Gain.Text,out g) || g<0 || !decimal.TryParse(Rate.Text,out h) || h<=0)
                throw new InvalidDataException("CAM "+camera+" 請確認資源編號、曝光、增益及固定行頻");
            return new CameraDevice{Reference=saved.Reference?.Clone(),FollowMasterLength=MasterLength.IsChecked==true,FollowMasterTrigger=MasterTrigger.IsChecked==true,Id=camera,Server=Server.Text.Trim(),Resource=r,Ccf=Ccf.Text.Trim(),TriggerInput=TriggerInput.SelectedIndex+1,Exposure=e,Gain=g,Rate=h};
        }
        void Browse(object s,RoutedEventArgs e)
        {
            var dlg=new OpenFileDialog{Filter="Sapera CCF|*.ccf|所有檔案|*.*"};
            if(dlg.ShowDialog(Window.GetWindow(this))==true)Ccf.Text=dlg.FileName;
        }
        void Apply(object s,RoutedEventArgs e){ApplyRequested?.Invoke(this);}
    }
}
