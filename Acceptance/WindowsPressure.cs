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
        static void WindowsPressure()
        {
            var dll=new GateDetector();var s=new Station(new Archive(Fixture("UI-pressure")),dll,new StationOptions
                {MaxResidentTrays=2,InspectWarning=2,SaveWarning=1,Parallelism=16,SaveDelayMs=750});
            var w=new MainWindow(s,Path.Combine(root,"pressure-samples")){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                string folder=Fixture("pressure-input");
                Samples.CreateRecipes(folder,3);
                var images=SampleInputs(3,2000).Select((input,i)=>{
                    string stem=Path.Combine(folder,"CAM"+(i+1));
                    input.Image.Save(stem+".tif");
                    return stem+".tif";
                }).ToArray();
                w.ChooseFiles=(filter,many)=>images;Press(w,"ImagesButton");
                Pump(()=>Ui<TextBlock>(w,"SourceStatus").Text.Contains("3 支"),"三機壓力測試圖");
                Ui<ComboBox>(w,"Mode").SelectedIndex=1;Page(w,1);
                Ui<ComboBox>(w,"FrameHeight").SelectedItem=1000;Ui<TextBox>(w,"FrameCount").Text="2";
                Ui<TextBox>(w,"Rows").Text="2";Ui<TextBox>(w,"Columns").Text="3";
                Page(w,0);Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"磁碟核對後 A 就緒");
                Press(w,"TriggerButton");Pump(()=>s.View(()=>s.Current!=null && s.Current.Closed) && Ui<Button>(w,"TriggerButton").IsEnabled,"A 取像");var a=s.Current.Id;
                Page(w,1);string[] versions={"new-ui-1","unsupported","new-ui-3"};
                var recipes=Enumerable.Range(0,3).Select(c=>
                {
                    var dir=Fixture("ui-next-"+c);var data=Json.Load<RecipeFile>(Path.Combine(root,"samples","CAM"+(c+1)+".json"));
                    WriteRecipe(dir,data,versions[c]);return Path.Combine(dir,"recipe.json");
                }).ToArray();
                for(int i=0;i<3;i++)
                {
                    int c=i;w.ChooseFiles=(filter,many)=>new[]{recipes[c]};
                    Ui<StackPanel>(w,"RecipeRows").Children.OfType<Button>().ElementAt(c).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                Check(Ui<TextBlock>(w,"Validation").Text.Contains("CAM 2") && Ui<TextBlock>(w,"Validation").Text.Contains("不相容"),"未顯示配方載入原因");
                Render(w,"UI-T04-rejected");Page(w,0);
                Check(!Ui<Button>(w,"TriggerButton").IsEnabled && Ui<TextBlock>(w,"NextReady").Text.Contains("不相容"),"失敗配方未封鎖觸發");Check(s.Current.Id==a,"部分切換");
                var fixedRecipe=Json.Load<RecipeFile>(recipes[1]);WriteRecipe(Path.GetDirectoryName(recipes[1]),fixedRecipe,"new-ui-2");
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"修正配方後就緒");Press(w,"TriggerButton");Pump(()=>s.Current.Id!=a && Ui<Button>(w,"MonitorStep").IsEnabled,"下一盤整組生效");var b=s.Current.Id;
                Page(w,3);Press(w,"PauseButton");Press(w,"StepButton");Pump(()=>s.Queues().Jobs==9 && Ui<Button>(w,"StepButton").IsEnabled,"雙盤待檢");
                Page(w,0);Check(Ui<TextBlock>(w,"Queues").Text.Contains("9 幅") && Ui<TextBlock>(w,"Queues").Text.Contains("CAM"),"積壓來源未顯示");
                Check(((TextBlock)Ui<TrayView>(w,"PreviousCard").FindName("Progress")).Text.Contains("2 / 2 幅"),"A 進度");
                Check(((TextBlock)Ui<TrayView>(w,"CurrentCard").FindName("Progress")).Text.Contains("1 / 2 幅"),"B 進度");
                Render(w,"UI-T05-pressure");Check(!Ui<Button>(w,"TriggerButton").IsEnabled && Ui<TextBlock>(w,"NextReady").Text.Contains("容量不足"),"容量不足未阻擋觸發");
                Page(w,2);Pump(()=>Ui<ComboBox>(w,"HistoryList").Items.Count==2,"背景盤查詢");Page(w,3);Press(w,"StepButton");
                Pump(()=>s.Current.Closed,"B 完成取像");dll.Drain(s);
                Page(w,0);Pump(()=>Ui<TextBlock>(w,"Queues").Text.Contains("待存圖 2 盤"),"待存圖計數");Render(w,"UI-T05-saving");
                Pump(()=>s.Unsaved.Length==0 && Ui<TextBlock>(w,"Queues").Text.Contains("待存圖 0 盤"),"待辦復歸");
                Check(s.Store.Read(a).Cameras.All(c=>c.Recipe.Version.StartsWith("sample")) && s.Store.Read(b).Cameras.All(c=>c.Recipe.Version.StartsWith("new-ui")),"設定封存");
            }finally{w.Close();}
            Console.WriteLine("PASS WPF-T04/T05: per-camera recipe selection, DLL preflight error, atomic correction, two independent progress cards, backlog sources, capacity rejection, in-flight history, two saves and recovery.");
        }
    }
}
