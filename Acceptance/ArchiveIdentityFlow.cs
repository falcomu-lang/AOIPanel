using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void ArchiveIdentityWindow()
        {
            string shipped=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "..","..","..","..","samples","三機3列10行"));
            string a=Fixture("portable-A"),b=Fixture("portable-B");
            var layout=Json.Load<Layout>(Path.Combine(shipped,"主配方.json"));
            foreach(var camera in layout.Cameras)
            {
                foreach(string folder in new[]{a,b})
                {
                    string sub=Path.Combine(folder,"參數","CAM"+camera.Camera);
                    Directory.CreateDirectory(sub);
                    foreach(string part in camera.ParameterFiles())
                        Json.Save(Path.Combine(sub,part),new {stage=part,version=folder==a?"A":"B",camera=camera.Camera});
                    Directory.CreateDirectory(Path.Combine(sub,"樣板"));
                    File.WriteAllText(Path.Combine(sub,"樣板","marker.txt"),folder==a?"old":"new");
                }
                string prefix=Path.Combine("參數","CAM"+camera.Camera);
                if(camera.Head!=null)camera.Head=Path.Combine(prefix,camera.Head);
                if(camera.Middle!=null)camera.Middle=Path.Combine(prefix,camera.Middle);
                if(camera.Tail!=null)camera.Tail=Path.Combine(prefix,camera.Tail);
                if(camera.Full!=null)camera.Full=Path.Combine(prefix,camera.Full);
            }
            string source=Path.Combine(a,"主配方.json"),saved=Path.Combine(b,"主配方.json");
            Json.Save(source,layout);
            int calls=0;
            var detector=new Detector{Answer=job=>{Interlocked.Increment(ref calls);return Empty(job);}};
            var store=new Archive(Fixture("identity-history"));
            var station=new Station(store,detector);
            var w=new MainWindow(station,Fixture("identity-ui")){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                Page(w,1);w.ChooseFiles=(filter,many)=>new[]{source};Press(w,"OpenMasterButton");
                Ui<Expander>(w,"MasterEditor").IsExpanded=true;w.UpdateLayout();
                w.ChooseMasterDestination=()=>saved;Press(w,"SaveMasterButton");
                var portable=Json.Load<Layout>(saved);
                Check(portable.Cameras.SelectMany(c=>c.ParameterFiles()).All(p=>!Path.IsPathRooted(p) &&
                    File.Exists(Path.Combine(b,p))),"包內參數未隨主配方改用相對路徑");
                // Exercise intentional external references as well as a sibling with the same prefix.
                string shared=Path.Combine(Fixture("portable-A-shared"),"全幅.json");
                Json.Save(shared,new {version="shared"});
                var cam3=Ui<StackPanel>(w,"PlanRows").Children.Cast<CameraPlanEditor>().Last();
                var full=((StackPanel)cam3.FindName("Files")).Children.Cast<DockPanel>().Last().Children.OfType<TextBox>().Single();
                full.Text=shared;
                string sharedMaster=Path.Combine(b,"共用外部.json");
                w.ChooseMasterDestination=()=>sharedMaster;Press(w,"SaveMasterButton");
                Check(Json.Load<Layout>(sharedMaster).Cameras.Last().Full==shared &&
                    Ui<TextBlock>(w,"Validation").Text.Contains(shared),"外部共用參數未保留及顯示");
                Directory.Move(a,Path.Combine(root,"portable-A-offline"));
                w.ChooseFiles=(filter,many)=>new[]{saved};Press(w,"OpenMasterButton");
                Page(w,0);
                var inputs=Enumerable.Range(1,3).Select(c=>Path.Combine(shipped,"CAM"+c+".tif")).ToArray();
                w.ChooseFiles=(filter,many)=>inputs;Press(w,"ImagesButton");
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"從 B 備妥三機");
                Press(w,"TriggerButton");Pump(()=>station.Current!=null && station.Current.Closed && station.Unsaved.Length==0,"三機共盤保存");
                var tray=store.Read(station.Current.Id);
                Check(tray.RequiresImageFingerprint && tray.Slots.Count==90 && tray.Cameras.Count==3 &&
                    store.Search("").Count()==1 && calls==0,"僅取像三機盤設定");
                foreach(var camera in tray.Cameras)
                {
                    Check(camera.PixelSha256==Archive.PixelHash(Raster.Load(inputs[camera.Id-1])),"CAM "+camera.Id+" 原盤指紋");
                    foreach(var stage in camera.Recipe.Stages)
                    {
                        Check(stage.Key.StartsWith(b+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) &&
                            stage.Value.SequenceEqual(File.ReadAllBytes(stage.Key)),"使用了 A 的參數");
                        string archived=ReplayParameter(store,camera.Recipe,stage.Key);
                        Check(File.ReadAllText(Path.Combine(Path.GetDirectoryName(archived),"樣板","marker.txt"))=="new","缺少 B 的樣板快照");
                    }
                }
                Console.WriteLine("PASS PORTABLE-MASTER "+tray.Id+": A folder moved offline. Three stage modes, six B parameters and nested templates archived; external path preserved on separate save; one 9x10 tray.");

                string path1=store.FileFor(tray.Id,tray.Cameras[0].Image),path2=store.FileFor(tray.Id,tray.Cameras[1].Image);
                var original=File.ReadAllBytes(path1);
                Check(tray.Cameras[0].PixelSha256!=tray.Cameras[1].PixelSha256,"測試輸入應為不同像素");
                File.Copy(path2,path1,true);
                Ui<ComboBox>(w,"Mode").SelectedIndex=1;Page(w,2);
                Pump(()=>Ui<TextBlock>(w,"HistoryImageStatus").Text.Contains("指紋不符"),"歷史點選拒絕錯圖");
                Press(w,"ReplayHistoryButton");
                var reason=Ui<TextBlock>(w,"NextReady");
                Pump(()=>reason.Text.Contains("CAM 1") && reason.Text.Contains("指紋不符"),"歷史回放阻擋錯圖");
                Check(!Ui<Button>(w,"TriggerButton").IsEnabled && !Ui<Button>(w,"ReplayTrigger").IsEnabled &&
                    station.Current.Id==tray.Id && calls==0,"錯圖仍可送檢");
                Page(w,0);w.ChooseFiles=(filter,many)=>tray.Cameras.Select(c=>store.FileFor(tray.Id,c.Image)).ToArray();
                Press(w,"ImagesButton");
                Pump(()=>Ui<Button>(w,"ImagesButton").IsEnabled && reason.Text.Contains("指紋不符"),"監控封存 TIFF 不可混機");
                File.WriteAllBytes(path1,original);
                Page(w,2);Press(w,"ReplayHistoryButton");
                Pump(()=>Ui<Button>(w,"ReplayTrigger").IsVisible && Ui<Button>(w,"ReplayTrigger").IsEnabled,"還原正確原圖後可送檢");
                Press(w,"ReplayTrigger");Pump(()=>station.Current.Id!=tray.Id && station.Current.Closed && station.Unsaved.Length==0,"正確像素送檢");
                Check(station.Current.Parent==tray.Id && calls==30,"回放判定來源或幅數錯誤");
                Console.WriteLine("PASS ARCHIVE-IDENTITY "+tray.Id+": CAM2 pixels substituted into CAM1; history and monitor blocked both triggers, zero detector calls. Restored original, 30 submissions on replay.");

                var manifest=store.FileFor(tray.Id,"tray.json");var immutable=File.ReadAllBytes(manifest);
                try
                {
                    tray.Cameras[0].PixelSha256=null;
                    Json.Save(manifest,tray);
                    ExpectInvalid(()=>ReplayInput.History(store,store.Read(tray.Id)),"新盤遺失指紋仍可載入");
                    tray.RequiresImageFingerprint=false;Json.Save(manifest,tray);
                    Page(w,2);Ui<TextBox>(w,"Query").Text=tray.Id;Press(w,"SearchButton");
                    Pump(()=>Ui<TextBlock>(w,"HistoryImageStatus").Text.Contains("來源未驗證"),"舊盤歷史標示");
                    Press(w,"ReplayHistoryButton");
                    Pump(()=>Ui<Button>(w,"ReplayTrigger").IsVisible && Ui<TextBlock>(w,"SourceStatus").Text.Contains("來源未驗證"),"舊盤回放標示");
                    Console.WriteLine("PASS LEGACY-IDENTITY: modern missing digest refused; legacy CAM1 opens with unverified-source warning in history and replay.");
                }finally{File.WriteAllBytes(manifest,immutable);}
            }
            finally{w.Close();}
        }
        static string ReplayParameter(Archive store,Recipe recipe,string stage)
        {
            var snapshot=recipe.Restore();
            RecipePackages.Bind(snapshot,store.Root);
            return snapshot.ParameterPath(stage);
        }
    }
}
