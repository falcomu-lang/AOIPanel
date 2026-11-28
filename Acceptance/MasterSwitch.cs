using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void MasterSwitchWindow()
        {
            string dir=Fixture("Switch-recipes");
            string image=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","..","samples","雙機3列10行","CAM1.tif"));
            foreach(string name in new[]{"A","B"})Directory.CreateDirectory(Path.Combine(dir,name));
            foreach(string part in new[]{"A-head","A-tail","B-head"})
                Json.Save(Path.Combine(dir,part.Substring(0,1),part+".json"),new {stage=part});
            foreach(string name in new[]{"A","B"})
                Json.Save(Path.Combine(dir,"master-"+name+".json"),new Layout {MasterName=name,Frames=1,FrameHeight=5000,Overlap=0,
                    Cameras=new[]{new CameraPlan {Camera=1,Enabled=true,Columns=2,Rows=2,ExpectedProducts=4,Mode="頭尾",
                        Head=name+"/"+name+"-head.json",Tail=name+"/"+name+"-tail.json"}}});
            var station=new Station(new Archive(Fixture("Switch-history")),null);
            var w=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                Pump(()=>w.IsLoaded,"主配方切換視窗啟動");
                Action<string> open=name=>{
                    Page(w,1);w.ChooseFiles=(f,m)=>new[]{Path.Combine(dir,"master-"+name+".json")};Press(w,"OpenMasterButton");
                };
                open("A");Page(w,0);w.ChooseFiles=(f,m)=>new[]{image};Press(w,"ImagesButton");
                SwitchReady(w,"A");
                var baseline=SwitchTray(w,station,"TriggerButton","A",dir);

                // Import B with a valid relative tail path whose target is missing.
                open("B");Page(w,0);SwitchBlocked(w,station,baseline.Id,1);
                Render(w,"Switch-blocked");
                string bTail=Path.Combine(dir,"B","B-tail.json");
                Json.Save(bTail,new {stage="B-tail"});
                Page(w,1);Press(w,"ValidateNextButton");Page(w,0);
                SwitchBlocked(w,station,baseline.Id,1); // Revalidating A or fixing a file cannot acknowledge B.
                Page(w,1);Ui<Expander>(w,"MasterEditor").IsExpanded=true;w.UpdateLayout();
                Check(Ui<TextBox>(w,"MasterName").Text=="B","缺尾段時須保留 B 草稿供修復");
                Press(w,"ApplyMasterButton");Page(w,0);SwitchReady(w,"B");Render(w,"Switch-B-ready");
                var repaired=SwitchTray(w,station,"TriggerButton","B",dir);
                Check(repaired.Cameras[0].Recipe.Hash!=baseline.Cameras[0].Recipe.Hash,"重新套用 B 的封存參數應不同於 A");
                Console.WriteLine("PASS MASTER-SWITCH-REPAIR: A ready -> imported B missing tail file; both entries blocked even after file repair and Validate. Explicit Apply enabled B; archived B head/tail matched byte-for-byte. Tray "+repaired.Id);

                // Apply from the editor with the tail field unassigned and B-specific head and geometry.
                open("A");Page(w,0);SwitchReady(w,"A");Page(w,1);
                Ui<Expander>(w,"MasterEditor").IsExpanded=true;w.UpdateLayout();
                Ui<TextBox>(w,"MasterName").Text="B";
                var editor=Ui<StackPanel>(w,"PlanRows").Children.Cast<CameraPlanEditor>().First();
                ((TextBox)editor.FindName("RowCount")).Text="3";
                foreach(DockPanel row in ((StackPanel)editor.FindName("Files")).Children)
                {
                    var label=((Button)row.Children[0]).Content.ToString();
                    if(label.StartsWith("頭"))((TextBox)row.Children[1]).Text=Path.Combine(dir,"B","B-head.json");
                    if(label.StartsWith("尾"))((TextBox)row.Children[1]).Clear();
                }
                Press(w,"ApplyMasterButton");Page(w,0);
                SwitchBlocked(w,station,repaired.Id,2);
                Press(w,"ReselectMasterButton");SwitchReady(w,"A");Render(w,"Switch-A-reselected");
                Page(w,3);var restored=SwitchTray(w,station,"ReplayTrigger","A",dir);
                Check(Json.Write(restored.Config)==Json.Write(baseline.Config) &&
                    restored.Cameras[0].Recipe.Hash==baseline.Cameras[0].Recipe.Hash &&
                    station.Store.Search("").Count()==3,"選回 A 後歷史快照、盤數");
                Console.WriteLine("PASS MASTER-SWITCH-RESELECT: applying edited B with unassigned tail blocked both entries. Manually selected A on monitor; replay trigger archived original A layout and recipe hash. Baseline "+baseline.Id+"; restored "+restored.Id);
            }
            finally {w.Close();}
        }

        static void SwitchReady(MainWindow w,string master)
        {
            Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("下一盤已就緒") && Ui<Button>(w,"TriggerButton").IsEnabled &&
                Ui<Button>(w,"ReplayTrigger").IsEnabled && Ui<TextBlock>(w,"NextConfiguration").Text.StartsWith(master+"　"),master+" 下一盤就緒");
            Check(!Ui<Button>(w,"ReselectMasterButton").IsVisible,"就緒後仍提示恢復");
        }
        static void SwitchBlocked(MainWindow w,Station station,string previous,int count)
        {
            string status=Ui<TextBlock>(w,"NextReady").Text;
            Check(status.Contains("下一盤未就緒") && status.Contains("B 套用失敗，目前仍是 A") && status.Contains("CAM 1") &&
                status.Contains("尾段") && Ui<TextBlock>(w,"NextConfiguration").Text.StartsWith("A　") &&
                Ui<Button>(w,"ReselectMasterButton").IsVisible,"監控配方失敗原因或目前設定："+status);
            foreach(string name in new[]{"TriggerButton","ReplayTrigger"})
            {
                var button=Ui<Button>(w,name);
                Check(!button.IsEnabled,"失敗時仍可點選 "+name);
                // Exercise the shared handler separately from WPF's disabled-button input filter.
                int rejected=station.RecentEvents.Count(e=>e.Contains("遭阻擋"));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
                Check(station.RecentEvents.Count(e=>e.Contains("遭阻擋"))==rejected+1,"觸發未記錄拒絕 "+name);
            }
            var saved=station.Store.Read(previous);
            var source=saved.Cameras.Select(c=>new InputCamera {CameraId=c.Id,Width=c.Width,
                Format=System.Windows.Media.PixelFormats.Gray8,Archived=c.Recipe}).ToArray();
            bool refused=false;
            try {station.Trigger(saved.Config,source,true,"驗收外部觸發");}
            catch(InvalidOperationException ex){refused=ex.Message.Contains("B 套用失敗，目前仍是 A");}
            Check(refused,"共用取像入口未攔下已備妥的舊設定");
            Check(station.Current.Id==previous && station.Store.Search("").Count()==count,"切換失敗產生新盤");
        }
        static Tray SwitchTray(MainWindow w,Station station,string button,string master,string dir)
        {
            string previous=station.Current?.Id;Press(w,button);
            Pump(()=>station.Current!=null && station.Current.Id!=previous && station.Current.Closed && station.Unsaved.Length==0,"封存配方 "+master);
            Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"等待 WPF 完成本盤操作");
            var tray=station.Store.Read(station.Current.Id);
            var stages=tray.Cameras.Single().Recipe.Stages;
            Check(tray.Config.MasterName==master && stages.Count==2,"下一盤實際主配方 "+master);
            foreach(string part in new[]{"head","tail"})
            {
                string path=Path.Combine(dir,master,master+"-"+part+".json");
                Check(stages.ContainsKey(path) && stages[path].SequenceEqual(File.ReadAllBytes(path)),"封存參數未對回 "+path);
            }
            return tray;
        }
    }
}
