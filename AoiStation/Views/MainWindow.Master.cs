using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace AoiStation
{
    public partial class MainWindow
    {
        Layout selectedLayout;
        CameraPlan[] pendingPlans { get { return selectedLayout?.Cameras; } }
        string pendingName { get { return selectedLayout?.MasterName; } }
        string masterSwitchError {get {return Runtime.MasterSwitchError;}}
        public Func<string> ChooseMasterDestination { get; set; }

        void SetMasterEditor(CameraPlan[] plans)
        {
            Rows.IsReadOnly=Columns.IsReadOnly=plans!=null;
            PlanRows.Children.Clear();
            for(int camera=1;camera<=3;camera++)
            {
                var editor=new CameraPlanEditor {ChooseFiles=(filter,many)=>ChooseFiles(filter,many)};
                editor.ShowPlan(plans?.SingleOrDefault(p=>p.Camera==camera)??new CameraPlan { Camera=camera });
                PlanRows.Children.Add(editor);
            }
        }
        Layout ReadMasterEditor(bool reload)
        {
            var plans=PlanRows.Children.Cast<CameraPlanEditor>().Select(v=>v.ReadPlan()).ToArray();
            var layout=ReadLayout(plans);
            layout.MasterName=string.IsNullOrWhiteSpace(MasterName.Text)?"自訂主配方":MasterName.Text.Trim();
            ValidateMasterParameters(layout,reload);
            return layout;
        }
        void ValidateMasterParameters(Layout layout,bool reload)
        {
            if(layout.Cameras==null)return;
            foreach(var plan in layout.ActiveCameras())
            {
                try
                {
                    var settings=inputs.SingleOrDefault(i=>i.Settings.CameraId==plan.Camera)?.Settings;
                    var archived=settings?.Archived;
                    var recipe=!reload && settings?.ReloadParameters!=true && plan.Matches(archived)?archived.Restore():plan.Snapshot();
                    if(Mode.SelectedIndex==1)Runtime.ValidateDetectorRecipe(plan.Camera,recipe);
                }
                catch(Exception ex){throw new InvalidDataException("CAM "+plan.Camera+" "+ex.Message,ex);}
            }
        }
        void SelectLayout(Layout layout,bool reload)
        {
            if(hardwareBusy)throw new InvalidOperationException("設備操作中，請於完成後重新套用");
            if(hardware!=null)SelectHardwareRecipe(layout);
            hardwareError=null;
            SetLayout(layout);
            if(reload && layout.Cameras!=null)
                foreach(var input in inputs)input.Settings.ReloadParameters=true;
            Runtime.SetMasterSwitchError(null);
            DrawRecipes();
            RefreshView();
        }
        void RejectMaster(string attempted,Exception ex)
        {
            Runtime.SetMasterSwitchError(attempted+" 套用失敗，目前仍是 "+(pendingName??"整盤設定")+"。"+ex.Message);
            Validation.Text=masterSwitchError;
            RefreshView();
        }
        void ReselectMaster(object sender,RoutedEventArgs e)
        {
            if(masterSwitchError==null)return;
            try
            {
                ValidateMasterParameters(selectedLayout,false);
                SelectLayout(selectedLayout,false);
                Validation.Text="已重新選用 "+(pendingName??"整盤設定");
            }
            catch(Exception ex){RejectMaster(pendingName??"整盤設定",ex);}
        }
        void ApplyMaster(object sender,RoutedEventArgs e)
        {
            try
            {
                var layout=ReadMasterEditor(true);
                SelectLayout(layout,true);
                Validation.Text="已預選主配方　"+layout.Columns+" 列 × "+layout.Rows+" 行，下次觸發生效";
            }
            catch(Exception ex){RejectMaster(string.IsNullOrWhiteSpace(MasterName.Text)?"自訂主配方":MasterName.Text.Trim(),ex);}
        }
        void SaveMaster(object sender,RoutedEventArgs e)
        {
            try
            {
                var layout=ReadMasterEditor(false);
                string path;
                if(ChooseMasterDestination!=null)path=ChooseMasterDestination();
                else
                {
                    var dialog=new SaveFileDialog {Filter="主配方|*.json",DefaultExt=".json",FileName="主配方.json"};
                    path=dialog.ShowDialog(this)==true?dialog.FileName:null;
                }
                if(path==null)return;
                // Publish the new file only after serialization and disk writes finish.
                string temp=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),Guid.NewGuid()+".tmp");
                try
                {
                    Json.Save(temp,layout);
                    if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
                }finally{if(File.Exists(temp))File.Delete(temp);}
                Validation.Text="已儲存主配方　"+path;
            }
            catch(Exception ex){Validation.Text="儲存失敗　"+ex.Message;}
        }
        static string ResolveParameter(string folder,string path)
        {
            return string.IsNullOrWhiteSpace(path)?null:Path.GetFullPath(Path.Combine(folder,path));
        }
        static void ResolveLayout(Layout layout,string path)
        {
            if(layout.Cameras!=null)
            {
                if(string.IsNullOrWhiteSpace(layout.MasterName))layout.MasterName=Path.GetFileNameWithoutExtension(path);
                layout.ValidateCameraIds();
                string folder=Path.GetDirectoryName(Path.GetFullPath(path));
                foreach(var p in layout.Cameras)
                {
                    p.Head=ResolveParameter(folder,p.Head);p.Middle=ResolveParameter(folder,p.Middle);
                    p.Tail=ResolveParameter(folder,p.Tail);p.Full=ResolveParameter(folder,p.Full);
                }
            }
        }
        ReplayInput[] NextInputs(bool requireAll)
        {
            if(pendingPlans==null)return inputs;
            var active=pendingPlans.Where(p=>p.Enabled).OrderBy(p=>p.Camera);
            return active.Select(plan=>{
                var item=inputs.SingleOrDefault(i=>i.Settings.CameraId==plan.Camera);
                if(requireAll && item==null)throw new InvalidDataException("缺少 CAM "+plan.Camera+" 原圖");
                return item;
            }).Where(i=>i!=null).ToArray();
        }
        static string PlanSummary(Layout layout)
        {
            var active=layout.ActiveCameras();
            return active==null?"":string.Join("\n",active.Select(c=>c.Summary()))+"\n";
        }
    }
}
