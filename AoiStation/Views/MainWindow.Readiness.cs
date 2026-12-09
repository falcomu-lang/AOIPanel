using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;

namespace AoiStation
{
    public partial class MainWindow
    {
        string nextValidationKey,nextError,nextInputError;
        long nextBytes,nextDiskBytes;
        DateTime nextFileCheck;
        DateTime nextDiskCheck;
        Task<DiskBudget> diskCheck;
        DiskBudget displayedDisk;
        string diskWriteIssue;
        readonly Dictionary<string,Tuple<long,long>> recipeFiles=new Dictionary<string,Tuple<long,long>>(StringComparer.OrdinalIgnoreCase);

        static Tuple<long,long> FileStamp(string path)
        {
            var file=new FileInfo(path);
            return file.Exists?Tuple.Create(file.Length,file.LastWriteTimeUtc.Ticks):null;
        }
        void WatchParameter(string path)
        {
            if(!string.IsNullOrEmpty(path))recipeFiles[path]=FileStamp(path);
        }
        bool ParametersChanged()
        {
            if(DateTime.UtcNow<nextFileCheck)return false;
            nextFileCheck=DateTime.UtcNow.AddSeconds(1);
            try{return recipeFiles.Any(k=>!Equals(k.Value,FileStamp(k.Key)));}
            catch(IOException){return true;}
            catch(UnauthorizedAccessException){return true;}
        }
        string DescribeInput(int camera)
        {
            var input=inputs.FirstOrDefault(i=>i.Settings.CameraId==camera);
            return input==null?"原圖未載入":(Path.GetFileName(input.ImagePath)??"記憶體原圖")+"（"+input.Image.Width+" × "+input.Image.Height+"）";
        }
        void CheckNextConfiguration()
        {
            nextError=null;nextBytes=nextDiskBytes=0;recipeFiles.Clear();
            var lines=new List<string>{(pendingName??"整盤設定")+"　"+(Mode.SelectedIndex==0?"僅取像":"生產檢測")};
            var plans=pendingPlans?.Where(p=>p.Enabled).OrderBy(p=>p.Camera).ToArray();
            if(plans!=null)lines.AddRange(plans.Select(p=>p.Summary()+"　"+DescribeInput(p.Camera)));
            try
            {
                var config=GetLayout();
                if(plans!=null)
                {
                    var missing=plans.Where(p=>inputs.All(i=>i.Settings.CameraId!=p.Camera)).Select(p=>"CAM "+p.Camera).ToArray();
                    if(missing.Length!=0)throw new InvalidDataException("缺少 "+string.Join("、",missing)+" 原圖");
                }
                if(inputs.Length==0)throw new InvalidDataException("請載入同盤原圖");
                var group=NextInputs(true);config.ValidateGeometry(group.Length);InputOrigin.CheckGroup(group,Mode.SelectedIndex==0);VerifySampleLayout(config,group);
                var slots=new List<Slot>();
                bool capture=Mode.SelectedIndex==0;
                for(int i=0;i<group.Length;i++)
                {
                    int camera=config.CameraId(i);var item=group[i];var settings=item.Settings;
                    try
                    {
                        item.ValidateGeometry(config,camera);
                        if(plans==null)WatchParameter(settings.RecipePath);
                        else if(settings.ReloadParameters || !plans[i].Matches(settings.Archived))
                            foreach(var path in plans[i].ParameterFiles())WatchParameter(path);
                        Recipe recipe;
                        var tracks=Runtime.PrepareCamera(config,settings,i,group.Length,capture,out recipe);
                        if(settings.Archived==null || settings.ReloadParameters)
                            foreach(var entry in recipe.Packages??new Dictionary<string,PackageEntry>())
                                foreach(string file in entry.Value.Files.Keys)WatchParameter(Path.Combine(recipe.Origins[entry.Key],file));
                        if(plans==null)
                        {
                            if(settings.Archived==null)
                                foreach(var part in recipe.Stages.Keys)WatchParameter(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settings.RecipePath)),part));
                            lines.Add("CAM "+camera+"　"+tracks.Select(t=>t.Slot.Column).Distinct().Count()+" 列 × "+
                                tracks.Select(t=>t.Slot.Row).Distinct().Count()+" 行　預計 "+tracks.Count+" 片　頭中尾　"+recipe.Name+"　"+DescribeInput(camera));
                        }
                        slots.AddRange(tracks.Select(t=>t.Slot));
                    }
                    catch(FileNotFoundException ex){WatchParameter(ex.FileName);throw new InvalidDataException("CAM "+camera+" "+ex.Message,ex);}
                    catch(Exception ex){throw new InvalidDataException("CAM "+camera+" "+ex.Message,ex);}
                }
                Station.ValidateCoverage(config,slots);
                var cameras=group.Select(i=>i.Settings).ToArray();
                nextBytes=Station.TrayBufferBytes(config,cameras);nextDiskBytes=Station.TrayDiskBytes(config,cameras);
                // Shared scan settings can also be edited directly on the recipe page.
                if(masterSwitchError==null && plans==null)selectedLayout=config;
            }
            catch(Exception ex){nextError=ex.Message;}
            NextConfiguration.Text=string.Join("\n",lines);
            NextConfiguration.ToolTip=string.Join("\n",NextInputs(false).Select(i=>"CAM "+i.Settings.CameraId+"　"+i.ImagePath));
        }
        DiskBudget MonitorDisk(long incoming)
        {
            if(diskCheck?.IsCompleted==true)
            {
                displayedDisk=diskCheck.GetAwaiter().GetResult();
                diskCheck=null;
                nextDiskCheck=DateTime.UtcNow.AddMilliseconds(500);
            }
            if(diskCheck==null && (displayedDisk==null || (incoming>0 && DateTime.UtcNow>=nextDiskCheck)))
                diskCheck=Task.Run(()=>Runtime.NextDisk(0));
            if(incoming<=0)return null;
            return new DiskBudget{Incoming=incoming,Outstanding=screen.OutstandingDisk,
                Floor=displayedDisk?.Floor??0,Free=displayedDisk?.Free??0,
                Error=displayedDisk==null?"正在核對歷史磁碟空間":displayedDisk.Error};
        }
        string OpeningNotice => screen.OpeningTray==null?null:"開盤確認中　"+screen.OpeningTray;
        void UpdateDiskWriteAlert()
        {
            var writes=Runtime.Store.StalledWrites();
            diskWriteIssue=writes.Length==0?null:"歷史磁碟寫入逾時，等待復歸";
            DiskWriteAlert.Visibility=diskWriteIssue==null?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;
            if(diskWriteIssue!=null)
                DiskWriteAlert.Text=diskWriteIssue+"　磁碟恢復後自動接續，可依盤號查閱影像\n"+
                    string.Join("\n",writes.Select(write=>write.Location+"　已等待 "+(int)write.Elapsed.TotalSeconds+" 秒"));
            else DiskWriteAlert.Text="";
        }
        void UpdateReadiness()
        {
            string key=string.Join("|",FrameHeight.SelectedIndex,FrameCount.Text,Overlap.Text,Rows.Text,Columns.Text,Rate.Text,ClockMode.SelectedIndex,Mode.SelectedIndex);
            if(!Runtime.Store.HasActiveWrite && (key!=nextValidationKey || ParametersChanged()))
            {
                CheckNextConfiguration();nextValidationKey=key;
            }
            var disk=IsHardware?null:MonitorDisk(nextDiskBytes);
            DiskStatus.Text=disk?.Error==null?disk?.Description??"":"";
            string reason=diskWriteIssue??masterSwitchError??nextInputError??nextError??OpeningNotice??disk?.Warning;
            if(reason==null && !screen.Accepting)reason="已停止接收觸發";
            reason=reason??Runtime.CapacityIssue(nextBytes);
            bool ready=reason==null;
            NextReady.Text=ready?(busy?"下一盤設定已就緒 · 處理中":"下一盤已就緒"):"下一盤未就緒　"+reason;
            NextReady.Foreground=ready?Brushes.DarkGreen:Brushes.DarkRed;
            TriggerButton.IsEnabled=ReplayTrigger.IsEnabled=ready && !busy;
            ReselectMasterButton.Visibility=masterSwitchError==null?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;
            ReselectMasterButton.IsEnabled=!busy;
            ReselectMasterButton.Content="重新選用「"+(pendingName??"整盤設定")+"」";
            AddImagesButton.IsEnabled=!busy && parent==null && inputs.Length>0 && pendingPlans!=null &&
                pendingPlans.Any(p=>p.Enabled && inputs.All(i=>i.Settings.CameraId!=p.Camera));
        }
    }
}
