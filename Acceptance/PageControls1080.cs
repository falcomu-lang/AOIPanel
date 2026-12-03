using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AoiStation;
using CameraCaptureApp.Forms;
using Forms=System.Windows.Forms;

namespace Acceptance
{
    partial class Program
    {
        // Walk the rendered controls, including camera editors and repeated CMP rows.
        // Stop at input widgets: their theme-internal arrows and borders are not extra fields.
        static IEnumerable<Control> PageInputs(DependencyObject parent)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);
                if(child is UIElement element && !element.IsVisible)continue;
                if(child is ScrollBar)continue;
                if(child is ButtonBase || child is TextBox || child is ComboBox || child is ListBox)
                    yield return (Control)child;
                else
                    foreach(var input in PageInputs(child))yield return input;
            }
        }

        static void AuditPage(MainWindow w,string pageName,FrameworkElement section)
        {
            var viewport=Ui<Grid>(w,"WindowViewport");
            w.UpdateLayout();
            var controls=PageInputs(section).ToArray();
            Check(controls.Length>0,pageName+" 無可測控制項");
            foreach(var control in controls)
            {
                string id=control.Name.Length>0?control.Name:(control as ContentControl)?.Content?.ToString()??control.GetType().Name;
                control.BringIntoView();w.UpdateLayout();
                var rect=VisibleControl(control,viewport);
                for(DependencyObject node=control;node!=viewport;node=VisualTreeHelper.GetParent(node))
                {
                    if(!(node is ScrollContentPresenter clip))continue;
                    var bounds=control.TransformToAncestor(clip).TransformBounds(new Rect(control.RenderSize));
                    Check(bounds.Left>=-1 && bounds.Top>=-1 && bounds.Right<=clip.ActualWidth+1 && bounds.Bottom<=clip.ActualHeight+1,
                        pageName+" 裁切 "+id+" "+bounds+" / "+clip.RenderSize);
                }
                var at=new Point(control is ToggleButton?rect.Left+Math.Min(6,rect.Width/2):rect.Left+rect.Width/2,rect.Top+rect.Height/2);
                var hit=VisualTreeHelper.HitTest(viewport,at)?.VisualHit;
                Check(hit==control || (hit!=null && control.IsAncestorOf(hit)),pageName+" 遮住 "+id+" "+rect+" hit="+hit);
                if(control.IsEnabled)
                {
                    var input=viewport.InputHitTest(at) as DependencyObject;
                    Check(input==control || (input!=null && control.IsAncestorOf(input)),pageName+" 無法點選 "+id);
                }
                File.AppendAllText(Path.Combine(root,"fields.tsv"),pageName+"\t"+id+"\t"+control.GetType().Name+"\t"+control.IsEnabled+"\t"+rect+"\n");
            }
            Render(w,"page-"+pageName,120);
            Console.WriteLine("PASS PAGE "+pageName+" "+controls.Length+" reachable fields/buttons, including "+controls.Count(c=>!c.IsEnabled)+" disabled by state.");
        }

        static void CheckCameraDialog(Forms.Control parent,Forms.Form form)
        {
            foreach(Forms.Control child in parent.Controls)
            {
                if(!child.Visible)continue;
                var bounds=child.RectangleToScreen(child.ClientRectangle);
                Check(parent.RectangleToScreen(parent.ClientRectangle).Contains(bounds) &&
                    Forms.Screen.FromControl(form).WorkingArea.Contains(bounds),"原相機設定裁切 "+child.Name+" "+bounds);
                var point=parent.PointToClient(child.PointToScreen(new System.Drawing.Point(child.Width/2,child.Height/2)));
                Check(parent.GetChildAtPoint(point,Forms.GetChildAtPointSkip.Invisible)==child,"原相機設定被遮住 "+child.Name);
                if(child is Forms.ButtonBase || child is Forms.Label)
                {
                    var textSize=child.AutoSize?child.PreferredSize:Forms.TextRenderer.MeasureText(child.Text,child.Font,new System.Drawing.Size(child.ClientSize.Width,int.MaxValue),Forms.TextFormatFlags.WordBreak);
                    Check(textSize.Height<=child.ClientSize.Height+1,"原相機設定文字裁切 "+child.Name+" "+child.Text+" "+textSize+" / "+child.ClientSize);
                }
                if(child is Forms.TabPage || child is Forms.TabControl || child is Forms.Panel || child is Forms.GroupBox)
                    CheckCameraDialog(child,form);
            }
        }

        static void PageControls1080()
        {
            var samples=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","..","samples"));
            string origin=Path.Combine(samples,"標準樣本比對"),archive=Fixture("interruption-history");
            Samples.CreateSmall(Path.Combine(root,"samples"));
            // Keep the unfinished writer and all edited samples inside this run's archive.
            if(!File.Exists(Receipt("prepared")))
            using(var worker=System.Diagnostics.Process.Start(TestProcess("--writer=prepared")))
            {
                try{Wait(()=>File.Exists(Receipt("prepared")) || worker.HasExited,"中斷盤測試資料");}
                finally{if(!worker.HasExited)worker.Kill();worker.WaitForExit();}
            }
            foreach(string path in Directory.GetFiles(origin,"*",SearchOption.AllDirectories))
            {
                var dest=Path.Combine(archive,path.Substring(origin.Length+1));
                Directory.CreateDirectory(Path.GetDirectoryName(dest));File.Copy(path,dest,true);
            }
            var store=new Archive(archive);
            var historyId=store.Search("標準樣本 A").Single();
            var sample=store.Read(historyId.Id);
            sample.Burst=new BurstTrace{Source="驗收模擬",Simulated=true,TargetFrames=sample.Config.Frames,
                Cameras=sample.Cameras.Select(c=>new BurstCameraTrace{Camera=c.Id,FirstCompare=100}).ToArray()};
            Json.Save(store.FileFor(sample.Id,"tray.json"),sample);
            var w=new MainWindow(new Station(store),Fixture("settings"));
            var registers=new WheelRegisters();w.MakeWheel=()=>registers;
            w.Show();
            try
            {
                w.UpdateLayout();var dpi=VisualTreeHelper.GetDpi(w);
                var screen=Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(w).Handle);
                Console.WriteLine("Actual screen "+screen.Bounds+" work "+screen.WorkingArea+" DPI "+dpi.PixelsPerInchX+"; client "+Ui<Grid>(w,"WindowViewport").RenderSize);
                Check(screen.Bounds.Width==1920 && screen.Bounds.Height==1080 && dpi.PixelsPerInchX==120 && w.WindowState==WindowState.Maximized,"需要 1920x1080、125% 實際桌面");
                File.WriteAllText(Path.Combine(root,"fields.tsv"),"page\tfield\tcontrol\tenabled\tbounds\n");
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{Path.Combine(samples,"三機3列10行","主配方.json")};Press(w,"OpenMasterButton");
                Ui<Expander>(w,"MasterEditor").IsExpanded=true;
                var plans=Ui<StackPanel>(w,"PlanRows").Children.OfType<CameraPlanEditor>().ToArray();
                Check(plans.Length==3,"三機配方編輯器");
                for(int i=0;i<3;i++)((ComboBox)plans[i].FindName("InspectionMode")).SelectedIndex=i;
                AuditPage(w,"recipe",Ui<ScrollViewer>(w,"RecipePage"));
                Page(w,2);var list=Ui<ComboBox>(w,"HistoryList");
                Pump(()=>list.Items.Count>0,"載入樣本歷史");
                list.SelectedIndex=list.Items.Cast<string>().ToList().FindIndex(x=>x.Contains("標準樣本 A"));Check(list.SelectedIndex>=0,"樣本歷史");
                var history=Ui<ScrollViewer>(w,"HistoryPage");
                foreach(var section in ((StackPanel)history.Content).Children.OfType<Expander>())section.IsExpanded=true;
                Check(Ui<TextBox>(w,"HistoryBurst").IsVisible && Ui<GroupBox>(w,"RecoveryPanel").IsVisible,"缺少歷史條件欄位");
                AuditPage(w,"history",history);
                Press(w,"ReplayHistoryButton");Pump(()=>Ui<ScrollViewer>(w,"ReplayPage").IsVisible,"以原設定回放");
                Ui<Expander>(w,"StandardPanel").IsExpanded=true;
                Ui<ComboBox>(w,"StandardList").SelectedIndex=0;
                AuditPage(w,"replay",Ui<ScrollViewer>(w,"ReplayPage"));
                OpenSettings(w,"相機設定");
                for(int i=0;i<3;i++)
                {
                    var editor=Ui<DeviceEditor>(w,new[]{"DeviceOne","DeviceTwo","DeviceThree"}[i]);
                    ((TabItem)editor.Parent).IsSelected=true;
                    Ui<ComboBox>(w,"TrayStartSource").SelectedIndex=i==1?2:1;
                    ((ComboBox)editor.FindName("TuneSource")).SelectedIndex=1;
                    ((TextBox)editor.FindName("Ccf")).Text="D:\\"+string.Concat(Enumerable.Repeat("相機組態資料夾\\",27))+"CAM"+(i+1)+".ccf";
                    editor.TuneConnect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(()=>editor.TuneStart.IsEnabled,"相機連線就緒");
                    editor.TuneStart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(()=>((Button)editor.FindName("TuneSave")).IsEnabled,"模擬相機快照");
                    AuditPage(w,"camera-"+(i+1),Ui<ScrollViewer>(w,"DevicePage"));
                    var pathBox=(TextBox)editor.FindName("Ccf");var browse=(Button)editor.FindName("BrowseCcf");
                    var pathY=pathBox.TranslatePoint(new Point(0,pathBox.ActualHeight/2),editor).Y;
                    var buttonY=browse.TranslatePoint(new Point(0,browse.ActualHeight/2),editor).Y;
                    Check(Math.Abs(pathY-buttonY)<3 && Equals(pathBox.ToolTip,pathBox.Text),"CCF 完整路徑與選檔按鈕應同列");
                    DialogRun<GrayScaleWaveformForm>(()=>editor.TuneWave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),dialog=>CheckCameraDialog(dialog,dialog));
                    string snapshot=Path.Combine(root,"CAM"+(i+1)+"-snapshot.png");
                    editor.SnapshotPath=()=>snapshot;editor.TuneSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(()=>File.Exists(snapshot) && editor.TuneSave.IsEnabled,"儲存模擬快照");
                    ((Button)editor.FindName("TuneStop")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(()=>editor.TuneConnect.IsEnabled,"結束模擬預覽");
                    DialogRun<CameraSettingsForm>(()=>((Button)editor.FindName("Advanced")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)),dialog=>{
                        var tabs=Field<Forms.TabControl>(dialog,"tabControlSettings");
                        foreach(Forms.TabPage tab in tabs.TabPages)
                        {
                            tabs.SelectedTab=tab;dialog.PerformLayout();dialog.Update();
                            CheckCameraDialog(dialog,dialog);
                            Console.WriteLine("PASS CAM "+(i+1)+" advanced "+tab.Text);
                        }
                    });
                }
                OpenSettings(w,"米輪設定");
                Press(w,"WheelControl");Check(Ui<Button>(w,"ApplyChannels").IsEnabled,"模擬暫存器連線");
                Ui<CheckBox>(w,"WriteCompare").IsChecked=true;
                Check(Ui<ItemsControl>(w,"ChannelTable").Items.Count==8,"CMP0–7");
                AuditPage(w,"wheel",Ui<ScrollViewer>(w,"WheelPage"));
                foreach(string name in new[]{"ApplyMultiple","ApplyIncrement","ApplyWidth","ApplyChannels","SetCompare","ClearCompare","SetEncoder","ClearEncoder"})
                {
                    Check(Ui<Button>(w,name).IsEnabled,name+" 模擬調機應可操作");Press(w,name);
                }
                Check(registers.Channels.Length==8 && registers.Writes.Count>=4,"八組 CMP 與暫存器寫入");
                Press(w,"SaveWheelButton");Check(Ui<TextBlock>(w,"WheelMessage").Text.StartsWith("已儲存"),"儲存米輪");
                Press(w,"WheelControl");
            }
            finally{w.Close();}
        }
    }
}
