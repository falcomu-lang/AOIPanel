using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static T Ui<T>(MainWindow w,string name) where T:FrameworkElement
        {return (T)(w.FindName(name)??throw new Exception("找不到 "+name));}
        static void Press(MainWindow w,string name)
        {
            var b=Ui<Button>(w,name);Check(b.IsEnabled && b.IsVisible,"按鈕無法操作 "+name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
        }
        static void StopDeviceAndWait(MainWindow w)
        {
            Press(w,"StopDevice");
            Pump(()=>Ui<ComboBox>(w,"CaptureSource").IsEnabled,"停止取像及交圖完成");
        }
        static void Page(MainWindow w,int i){((RadioButton)Ui<WrapPanel>(w,"Nav").Children[i]).IsChecked=true;w.UpdateLayout();}
        static void OpenSettings(MainWindow w,string tabName)
        {
            var nav=Ui<WrapPanel>(w,"Nav").Children.OfType<RadioButton>().ToArray();
            Check(nav.Select(button=>button.Content as string).SequenceEqual(
                new[]{"現場監控","配方載入","歷史查閱","回放驗證","內部設定"}),"主導覽的內部設定入口");
            nav.Single(button=>Equals(button.Content,"內部設定")).IsChecked=true;
            var tabs=Ui<TabControl>(w,"InternalSettings");
            var items=tabs.Items.Cast<TabItem>().ToArray();
            Check(tabs.IsVisible && items.Select(t=>t.Header as string).SequenceEqual(new[]{"相機設定","米輪設定","檢測排程"}),"內部設定子分頁");
            items.Single(t=>Equals(t.Header,tabName)).IsSelected=true;
            w.UpdateLayout();
            Check(Ui<ScrollViewer>(w,"DevicePage").IsVisible==(tabName=="相機設定") &&
                Ui<ScrollViewer>(w,"WheelPage").IsVisible==(tabName=="米輪設定"),"設定子分頁切換");
        }
        static void Pump(Func<bool> until,string description,int ms=12000)
        {
            if(until())return;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var frame=new DispatcherFrame();
            var probe=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(10)};
            bool completed=false;
            Exception error=null;
            probe.Tick+=(s,e)=>
            {
                try{completed=until();}catch(Exception ex){error=ex;}
                if(completed || error!=null || watch.ElapsedMilliseconds>=ms)frame.Continue=false;
            };
            // Leave the native message loop running between checks so the station's timers
            // and queued continuations are dispatched just as they are in the standalone app.
            probe.Start();
            try{Dispatcher.PushFrame(frame);}finally{probe.Stop();}
            if(error!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            if(!completed)
            {
                var windows=Application.Current?.Windows.OfType<MainWindow>().Where(w=>w.IsLoaded).ToArray();
                string states=string.Join(" / ",(windows??new MainWindow[0]).Select(w=>
                    Ui<TextBlock>(w,"ReplayState").Text+"　"+Ui<TextBlock>(w,"Notice").Text+"　"+Ui<TextBlock>(w,"NextReady").Text));
                throw new TimeoutException(description+"　"+states);
            }
        }
        static void Render(MainWindow w,string name,double dpi=96)
        {
            Render((FrameworkElement)w.Content,name,dpi);
        }
        static void Render(FrameworkElement target,string name,double dpi)
        {
            target.UpdateLayout();var bmp=new RenderTargetBitmap((int)Math.Ceiling(target.ActualWidth*dpi/96),(int)Math.Ceiling(target.ActualHeight*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
            bmp.Render(target);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
            using(var f=File.Create(Path.Combine(root,name+".png")))enc.Save(f);
        }
        static void OpenSmallSamples(MainWindow w)
        {
            w.ChooseFiles=(filter,many)=>Enumerable.Range(1,3).Select(i=>Path.Combine(root,"samples","CAM"+i+".tif")).ToArray();
            Press(w,"ImagesButton");Pump(()=>Ui<TextBlock>(w,"SourceStatus").Text.Contains("3 支"),"三機小型測試圖");
        }
        static void WindowsFlow()
        {
            using(var process=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                FileName=typeof(App).Assembly.Location,Arguments="--history \""+Fixture("Startup")+"\"",UseShellExecute=false}))
            {
                Wait(()=>{process.Refresh();return !process.HasExited && process.MainWindowTitle=="AOI 線掃描檢測站";},"獨立執行檔啟動");
                Check(process.CloseMainWindow() && process.WaitForExit(8000) && process.ExitCode==0,"獨立執行檔關閉");
                Console.WriteLine("PASS STARTUP: standalone WPF executable opened its main window and exited normally.");
            }
            var application=new App {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            AppDomain.CurrentDomain.UnhandledException+=(s,e)=>
            {
                var err=e.ExceptionObject as Exception;
                File.AppendAllText(Path.Combine(root,"exception.txt"),err?.GetType().FullName+"\n"+err?.StackTrace+"\n");
            };
            application.DispatcherUnhandledException+=(s,e)=>
                File.AppendAllText(Path.Combine(root,"dispatcher.txt"),e.Exception.GetType().FullName+"\n"+e.Exception.StackTrace+"\n");
            application.Resources.MergedDictionaries.Add(new ResourceDictionary {Source=new Uri("/AoiStation;component/Views/Styles.xaml",UriKind.Relative)});
            var station=new Station(new Archive(Fixture("UI")));
            var w=new MainWindow(station,Path.Combine(root,"ui-samples")){ShowActivated=false,ShowInTaskbar=false};
            w.Show();Pump(()=>w.IsLoaded,"WPF 啟動");
            try
            {
                OpenSmallSamples(w);
                Console.WriteLine("WPF sample loaded");
                Ui<ComboBox>(w,"Mode").SelectedIndex=1;Check(!Ui<Button>(w,"TriggerButton").IsEnabled,"無正式 DLL 啟動了生產");
                Ui<ComboBox>(w,"Mode").SelectedIndex=0;
                var paths=Enumerable.Range(1,2).Select(i=>Path.Combine(root,"samples","CAM"+i+".tif")).ToArray();
                w.ChooseFiles=(f,m)=>paths;Press(w,"ImagesButton");Pump(()=>Ui<TextBlock>(w,"SourceStatus").Text.Contains("2 支"),"從主畫面載入兩張原圖");
                Console.WriteLine("WPF two camera images loaded");
                Page(w,1);Check(Ui<StackPanel>(w,"RecipeRows").Children.Count==4,"兩機配方");
                Render(w,"UI-recipe");Page(w,0);
                Ui<TextBox>(w,"ExternalId").Text="UI-tray";Press(w,"TriggerButton");
                Pump(()=>Ui<Button>(w,"MonitorStep").IsEnabled,"共用觸發");string a=station.Current.Id;
                Page(w,3);Press(w,"PauseButton");Press(w,"StepButton");
                Pump(()=>Ui<TextBlock>(w,"RawLabel").Text.Contains("原幅 1") && Ui<Button>(w,"StepButton").IsEnabled,"第一幅顯示且已可再單步");
                Press(w,"StepButton");Pump(()=>Ui<TextBlock>(w,"SendLabel").Text.Contains("550 行"),"重疊預覽");
                Pump(()=>Ui<Button>(w,"StepButton").IsEnabled,"第二幅單步處理完成");
                Check(Ui<TextBlock>(w,"SendLabel").Text.Contains("重疊 50"),"重疊標示");Render(w,"UI-replay");
                Page(w,0);var tv=Ui<TrayView>(w,"CurrentCard");
                var grid=(System.Windows.Controls.Primitives.UniformGrid)tv.FindName("Cells");
                var slot=grid.Children.OfType<Button>().First();slot.Focus();slot.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Press(w,"TriggerButton");Pump(()=>station.Current.Id!=a && Ui<Button>(w,"MonitorStep").IsEnabled,"提前換盤");
                string b=station.Current.Id;Check(Ui<TextBlock>(w,"Detail").Text.Contains(a),"選片跳到新盤");
                Pump(()=>station.View(()=>station.Current.Closed) && station.Unsaved.Length==0,"連播存檔");
                Pump(()=>Ui<TrayView>(w,"CurrentCard").IsVisible,"盤卡");
                w.WindowState=WindowState.Normal;
                w.Width=1920;w.Height=1080;w.UpdateLayout();Render(w,"UI-monitor-100");
                w.Width=1536;w.Height=864;w.UpdateLayout();Render(w,"UI-monitor-scaled",120);
                Page(w,2);Pump(()=>Ui<ComboBox>(w,"HistoryList").Items.Count==2 && Ui<Button>(w,"ReplayHistoryButton").IsEnabled,"歷史清單");
                Ui<TextBox>(w,"Query").Text=b;Press(w,"SearchButton");Pump(()=>Ui<ComboBox>(w,"HistoryList").Items.Count==1,"流水號搜尋");
                Render(w,"UI-history");Press(w,"ReplayHistoryButton");Pump(()=>Ui<ScrollViewer>(w,"ReplayPage").IsVisible,"歷史回放");
                Press(w,"ReplayTrigger");Pump(()=>station.Current.Id!=b && Ui<Button>(w,"StepButton").IsEnabled,"回放觸發");
                Press(w,"PauseButton");Press(w,"StepButton");Pump(()=>Ui<TextBlock>(w,"RawLabel").Text.Contains("原幅 1"),"歷史單步");
                Press(w,"PlayButton");Pump(()=>station.View(()=>station.Current.Closed) && station.Unsaved.Length==0,"回放另存");
                var result=station.Store.Read(station.Current.Id);
                Check(result.Parent==b && result.Cameras.Count==2 && result.Slots.All(s=>s.State=="未檢測"),"UI 回放結果");
                Check(station.Store.Read(a).Incomplete && station.Store.Search("UI-tray").Count()==3,"歷史原盤保留");
                for(int c=0;c<2;c++)Check(Raster.Load(paths[c]).Bytes.SequenceEqual(Raster.Load(station.Store.FileFor(result.Id,result.Cameras[c].Image)).Bytes),"UI 合圖像素");
            }
            finally{w.Close();}
            CameraTuningWindow();
            DisplayLayoutWindow();
            MasterWindow();
            SeamReviewWindow();
            RegistrationWindow();
            SlotIssueCases();
            OwnershipReviewCase();
            ProductPoseCase();
            ContourHeightCase();
            HistoryContourViewCase();
            ScratchPairHistory();
            ScratchHistoryWindow();
            ArchiveIdentityWindow();
            QuantityWindow();
            MasterSwitchWindow();
            DeviceWindow();
            BurstWindow();
            ComparePulseWindow();
            BurstRecoveryWindow();
            InterruptedTimingWindow();
            MultiDeviceWindow();
            HistoryDefects();
            FrameHistoryWindow();
            GradeConflictWindow();
            ProductRulesWindow();
            ReleaseGuardCases();
            SlotAudit();
            ReviewWindow();
            OriginAndRecoveryWindow();
            WindowsPressure();
            ScheduleWindow();
            DiskWindow();DiskHardwareWindow();SlowDeviceLifecycleWindow();DiskWriteStallWindow();
            TimingWindow();
            Console.WriteLine("PASS WPF: Windows x64 window loaded; all four navigation entries, file picker result, two trays, pinned slot, overlap, continuous/pause/step, history/replay and pixel checks. PNG evidence written.");
        }
        static void HistoryDefects()
        {
            var station=new Station(new Archive(Path.Combine(root,"T03")));var w=new MainWindow(station,null){ShowInTaskbar=false,ShowActivated=false};
            w.Show();
            try
            {
                Page(w,2);Pump(()=>Ui<ListBox>(w,"DefectList").Items.Count==1,"歷史缺陷小圖");
                Ui<ListBox>(w,"DefectList").SelectedIndex=0;
                var h=Ui<ImageViewer>(w,"HistoryImage");Pump(()=>!string.IsNullOrEmpty(((TextBlock)h.FindName("ScaleLabel")).Text),"原圖載入");
                Render(w,"UI-defect");Press(w,"ReplayHistoryButton");Pump(()=>Ui<ScrollViewer>(w,"ReplayPage").IsVisible,"缺口回放");
                Press(w,"ReplayTrigger");Pump(()=>Ui<Button>(w,"StepButton").IsEnabled,"缺口觸發");Press(w,"PauseButton");
                for(int frame=1;frame<=7;frame++)
                {
                    Press(w,"StepButton");string label=(frame==6?"缺失 2500–2999":"原幅 "+frame+"　");
                    Pump(()=>Ui<Button>(w,"StepButton").IsEnabled && Ui<TextBlock>(w,"RawLabel").Text.Contains(label),"回放幅 "+frame);
                    if(frame==6){Check(Ui<TextBlock>(w,"SendLabel").Text.Contains("送檢 0 行"),"缺口預覽");Render(w,"UI-gap");}
                }
                Check(Ui<TextBlock>(w,"SendLabel").Text.Contains("重疊 0"),"UI 跨缺口");
                Press(w,"PlayButton");Pump(()=>station.View(()=>station.Current.Closed) && station.Unsaved.Length==0,"缺口回放保存");
            }finally{w.Close();}
        }
    }
}
