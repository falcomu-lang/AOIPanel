using System;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using CameraCaptureApp.Forms;
using CameraCaptureApp.Models;
using CameraCaptureApp.Services;
using Forms=System.Windows.Forms;

namespace AoiStation
{
    internal sealed class DeviceOwner : Forms.IWin32Window
    {
        public DeviceOwner(IntPtr handle){Handle=handle;}
        public IntPtr Handle {get;private set;}
    }
    internal sealed class CameraSetupEditor
    {
        readonly Func<ICaptureRig> create;
        public CameraSettings CurrentSettings {get;private set;}
        public CameraStatus Status {get;}=new CameraStatus();
        public CameraSetupEditor(Func<ICaptureRig> create,CameraSettings initial){this.create=create;CurrentSettings=initial;}
        public void ApplySettings(CameraSettings settings){CurrentSettings=settings.Clone();Status.LastMessage="設定已預選，回設備頁可套用至指定相機";}
        bool Choose(Forms.IWin32Window owner,bool features)
        {
            try
            {
                using(var rig=create())
                {
                    var result=((ISetupRig)rig).ChooseResource(CurrentSettings,features,owner.Handle);
                    if(result==null)return false;
                    CurrentSettings=result;return true;
                }
            }catch(Exception e){Forms.MessageBox.Show(owner,e.GetBaseException().Message,"Sapera");return false;}
        }
        public bool SelectConnectionSettings(Forms.IWin32Window owner){return Choose(owner,false);}
        public bool SelectDeviceFeatureSettings(Forms.IWin32Window owner){return Choose(owner,true);}
        string Report(bool features){using(var rig=create())return ((ISetupRig)rig).ReadReport(CurrentSettings,features);}
        public string ExportLiveFeatureReport(){return Report(true);}
        public string ExportAcquisitionParameterReport(){return Report(false);}
    }
    public partial class MainWindow
    {
        DeviceOwner OwnerHandle(){return new DeviceOwner(new WindowInteropHelper(this).Handle);}
        internal CameraSettings ReadReferenceIni(string file)
        {
            if(!File.Exists(file))throw new FileNotFoundException("找不到 settings.ini",file);
            var s=new SettingsService(file).Load();
            var dir=Path.GetDirectoryName(Path.GetFullPath(file));
            if(!string.IsNullOrWhiteSpace(s.ConfigFilePath))s.ConfigFilePath=Path.GetFullPath(Path.Combine(dir,s.ConfigFilePath));
            if(!string.IsNullOrWhiteSpace(s.DeviceFeatureConfigFilePath))s.DeviceFeatureConfigFilePath=Path.GetFullPath(Path.Combine(dir,s.DeviceFeatureConfigFilePath));
            return s;
        }
        void ImportCamera(DeviceEditor editor)
        {
            try
            {
                var files=ChooseFiles("參考程式設定|*.ini",false);if(files==null)return;
                var cam=editor.Read();cam.Take(ReadReferenceIni(files[0]));cam.FollowMasterLength=cam.FollowMasterTrigger=false;
                editor.Show(cam);DeviceMessage.Text="已載入 CAM "+cam.Id+" 原設定，儲存後生效";
            }catch(Exception e){DeviceMessage.Text=e.Message;}
        }
        internal Func<string> ChooseIniDestination {get;set;}
        void ExportCamera(DeviceEditor editor)
        {
            try
            {
                var cam=editor.Read();var s=cam.Parameters();devices.Wheel.WriteTo(s);
                var dlg=new Microsoft.Win32.SaveFileDialog{FileName="settings.ini",Filter="參考程式設定|*.ini"};
                var path=ChooseIniDestination!=null?ChooseIniDestination():(dlg.ShowDialog(this)==true?dlg.FileName:null);
                if(path==null)return;
                var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{new SettingsService(tmp).Save(s);if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);}
                finally{if(File.Exists(tmp))File.Delete(tmp);}
                DeviceMessage.Text="已匯出 CAM "+cam.Id+" 與共用米輪設定";
            }catch(Exception e){DeviceMessage.Text=e.Message;}
        }
        void ConfigureCamera(DeviceEditor editor)
        {
            try
            {
                var cam=editor.Read();var s=cam.Parameters();devices.Wheel.WriteTo(s);
                var host=new CameraSetupEditor(CreateRig,s);
                using(var dialog=new CameraSettingsForm(s,host))
                {
                    dialog.Text="CAM "+cam.Id+" · "+dialog.Text;
                    if(dialog.ShowDialog(OwnerHandle())!=Forms.DialogResult.OK && !dialog.SettingsApplied)return;
                    cam.Take(dialog.Settings);editor.Show(cam);
                    DeviceMessage.Text="原相機設定已預選。請確認 Length／Trigger Mode 的來源並儲存";
                }
            }catch(Exception e){DeviceMessage.Text=e.GetBaseException().Message;}
        }
    }
}
