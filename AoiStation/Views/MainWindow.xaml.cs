using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AoiStation
{
    public partial class MainWindow : Window
    {
        void ViewportSizeChanged(object sender,SizeChangedEventArgs e)
        {
            // The client area is already in WPF units and excludes the caption and taskbar.
            // Use one factor for both axes. The existing page scrollers keep their finite viewport.
            double scale=Math.Min(e.NewSize.Width/1350.0,e.NewSize.Height/900.0);
            if(scale<=0)return;
            InterfaceScale.ScaleX=scale;
            InterfaceScale.ScaleY=scale;
        }
        public Station Runtime {get;private set;}
        readonly MonitorViewModel monitor;
        readonly MonitorSnapshot screen=new MonitorSnapshot();
        readonly string sampleDir;
        readonly string optionsPath;
        readonly DispatcherTimer refresh=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(180)};
        readonly DispatcherTimer player=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(180)};
        ReplayInput[] inputs=new ReplayInput[0],playingInputs;
        ReplaySource replay;
        Tray selectedTray,history,parent,playingParent;
        Slot selectedSlot,historySlot;
        Raster historyBitmap;
        Preview shownPreview;
        FrameInspection shownInspection;
        string shownEvent,dllMessage,selectionKey,legacySourceWarning;
        bool busy,closing,pickingHistory,bindingHistoryCamera;
        int historyGeneration,historyImageGeneration;
        string comparisonState;
        public Func<string,bool,string[]> ChooseFiles {get;set;}
        public MainWindow():this(null,null) {}
        public MainWindow(Station supplied,string samples)
        {
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AoiLineStation");
            var args=Environment.GetCommandLineArgs();
            int dataArg=Array.IndexOf(args,"--station-data");
            if(supplied==null && dataArg>=0 && dataArg+1<args.Length)root=Path.GetFullPath(args[dataArg+1]);
            sampleDir=samples??Path.Combine(root,"Samples");
            IDetector dll=null;
            if(supplied==null)
            {
                string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"DetectorAdapter.dll");
                try
                {
                    if(File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"VisionAuto.Core.dll")))
                        throw new InvalidOperationException("VisionAuto 尚待接入範本啟動驗證，目前僅開放離線取像");
                    bool productPlugin=File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,ProductWorker.Plugin));
                    if(productPlugin && File.Exists(path))throw new InvalidDataException("同時找到兩個檢測介接器，請確認部署版本");
                    if(!productPlugin && !File.Exists(path))throw new FileNotFoundException("缺少 DetectorAdapter.dll");
                    dll=IsolatedProductDetector.Probe(typeof(App).Assembly.Location);
                    if(dll==null)
                    {
                        var type=Assembly.LoadFrom(path).GetExportedTypes().Single(t=>typeof(IDetector).IsAssignableFrom(t) && !t.IsAbstract);
                        dll=(IDetector)Activator.CreateInstance(type);
                    }
                    if(string.IsNullOrWhiteSpace(dll.Version)) throw new InvalidDataException("無 DLL 版本");
                }
                catch(Exception e){dll=null;dllMessage=e.GetBaseException().Message;}
            }
            int historyArg=Array.IndexOf(args,"--history");
            string archivePath=historyArg>=0 && historyArg+1<args.Length?args[historyArg+1]:Path.Combine(root,"History");
            optionsPath=Path.Combine(supplied==null?root:(samples??supplied.Store.Root),"station.json");
            Runtime=supplied??new Station(new Archive(archivePath),dll,File.Exists(optionsPath)?StationOptions.Load(optionsPath):null);
            InitializeComponent(); ChooseFiles=DialogFiles;InitDevices(supplied==null?root:sampleDir);
            HistoryImage.PointerPixel+=ShowContourPointer;
            var scheduling=Runtime.ScheduleOptions;
            ScheduleLimit.Text=Runtime.Queues().CameraLimit.ToString();
            ScheduleWarning.Text=scheduling.InspectWarning.ToString();
            ScheduleMessage.Text=string.Format("全站閒置時可套用。工作容量 {0} 幅，站台影像緩衝預算 {1:0.##} GiB。",scheduling.MaxJobs,scheduling.MaxBytes/1073741824.0);
            monitor=new MonitorViewModel(Runtime,RefreshView);DataContext=monitor;
            DllStatus.Text=Runtime.DetectorVersion==null?"檢測 DLL 未載入 · "+(dllMessage??"未提供介接器"):"檢測 DLL　"+Runtime.DetectorVersion;
            SetLayout(new Layout()); ((RadioButton)Nav.Children[0]).IsChecked=true;
            CurrentCard.Selected+=SelectLive;PreviousCard.Selected+=SelectLive;
            CurrentCard.ReviewRequested+=ReviewUnassigned;PreviousCard.ReviewRequested+=ReviewUnassigned;HistoricalCard.ReviewRequested+=ReviewUnassigned;
            HistoricalCard.Selected+=(t,s)=>{
                if(historySlot!=s)SlotImageExportStatus.Text="";
                historySlot=s;HistoryCamera.SelectedIndex=t.Cameras.FindIndex(c=>c.Id==s.Camera);DrawHistory();
            };
            refresh.Tick+=(s,e)=>RefreshView(); player.Tick+=async (s,e)=>await MoveOne();
            Loaded+=(s,e)=>{refresh.Start();RefreshView();};Closing+=OnClosing;Closed+=(s,e)=>{refresh.Stop();player.Stop();CloseManualWheel();foreach(var editor in CameraEditors) { try { editor.CloseTuning(); } catch(Exception ex) { Runtime.Note(null,ex.GetBaseException().Message); } }};
            Notice.Text="請載入同盤原圖或三機範例";
        }
        string[] DialogFiles(string filter,bool many)
        {
            var dialog=new OpenFileDialog {Filter=filter,Multiselect=many};
            if(many)dialog.Title="載入同盤原圖 · CAM1～CAM3 檔名自動辨識；其他檔名依啟用相機編號順序選取";
            return dialog.ShowDialog(this)==true?dialog.FileNames:null;
        }
        void SaveScheduleClick(object sender,RoutedEventArgs e)
        {
            try
            {
                int limit,warning;
                if(!int.TryParse(ScheduleLimit.Text,out limit) || !int.TryParse(ScheduleWarning.Text,out warning))
                    throw new InvalidDataException("請輸入整數幅數");
                Runtime.ConfigureSchedule(limit,warning,optionsPath);
                ScheduleMessage.Text="已套用　每支相機上限 "+limit+" 幅，全站未完成達 "+warning+" 幅警示";
                RefreshView();
            }
            catch(Exception ex){ScheduleMessage.Text="套用失敗　"+ex.GetBaseException().Message;}
        }
        void Navigate(object sender,RoutedEventArgs e)
        {
            if(Pages==null)return;
            int i=int.Parse((string)((RadioButton)sender).Tag);
            for(int n=0;n<Pages.Children.Count;n++) Pages.Children[n].Visibility=i==n?Visibility.Visible:Visibility.Collapsed;
            if(i==2) Search(null,null);
            if(i==3) RefreshStandards(null,null);
            if(i==1) DrawRecipes();
            RefreshView();
        }
        void ModeChanged(object s,SelectionChangedEventArgs e){if(TriggerButton!=null) RefreshView();}
        void Fail(Exception e){Notice.Text=e.GetBaseException()==e?e.Message:e.Message+"　"+e.GetBaseException().Message;}
        void SetLayout(Layout c,string folder=null)
        {
            nextValidationKey=null;
            selectedLayout=Json.Copy(c);
            selectedMasterFolder=folder;
            ShowLayoutEditor(c,folder);
        }
        void ShowLayoutEditor(Layout c,string folder)
        {
            editorMasterFolder=folder;
            MasterName.Text=c.MasterName??"";
            SetMasterEditor(c.Cameras);
            RuleEditor.LoadRules(c.ProductRules);
            FrameHeight.ItemsSource=Layout.RecipeHeights;
            FrameHeight.SelectedIndex=Layout.RecipeHeights.IndexOf(c.FrameHeight);
            FrameHeight.ToolTip=FrameHeight.SelectedIndex<0?"原紀錄每幅 "+c.FrameHeight+" 行；新配方請選 500 或 1000 行":null;
            FrameCount.Text=c.Frames.ToString();Overlap.Text=c.Overlap.ToString();
            Rows.Text=c.Rows.ToString();Columns.Text=c.Columns.ToString();ClockMode.SelectedIndex=c.Clock=="FixedRate"?1:0;
            var storage=c.Storage;
            SaveOriginalImages.SelectedIndex=(int)storage.Original;
            SaveNgSlotImages.IsChecked=storage.SaveNgSlots;
            SaveVerdictMap.IsChecked=storage.SaveVerdictMap;
            SaveDefectCrops.IsChecked=storage.SaveDefectCrops;
            Rate.Text=c.LineRateHz?.ToString()??"";
        }
        Layout GetLayout() { return masterSwitchError==null?ReadLayout(pendingPlans,true):Json.Copy(selectedLayout); }
        Layout ReadLayout(CameraPlan[] plans,bool fromStation=false)
        {
            int height=FrameHeight.SelectedItem is int selected?selected:0;
            // Capture-only archive replay retains its original row boundaries.
            if(fromStation && height==0 && !IsHardware && Mode.SelectedIndex==0 && parent!=null &&
                selectedLayout?.FrameHeight==parent.Config.FrameHeight && !Layout.RecipeHeights.Contains(parent.Config.FrameHeight))
            {
                if(FrameCount.Text!=parent.Config.Frames.ToString() || Overlap.Text!=parent.Config.Overlap.ToString())
                    throw new InvalidDataException("歷史／標準樣本僅取像回放須保留原分幅及重疊設定");
                height=parent.Config.FrameHeight;
            }
            else Layout.ValidateRecipeHeight(height);
            var c=new Layout {MasterName=plans==null?null:pendingName,Cameras=plans==null?null:Json.Copy(plans),FrameHeight=height,Frames=int.Parse(FrameCount.Text),Overlap=int.Parse(Overlap.Text),
                LineRateHz=string.IsNullOrWhiteSpace(Rate.Text)?(double?)null:double.Parse(Rate.Text),Rows=int.Parse(Rows.Text),Columns=int.Parse(Columns.Text),Clock=ClockMode.SelectedIndex==0?"Encoder":"FixedRate",
                OnlyAbnormal=SaveOriginalImages.SelectedIndex==(int)OriginalImageMode.AbnormalOnly,
                ImageStorage=new ImageStorageOptions{Original=(OriginalImageMode)SaveOriginalImages.SelectedIndex,SaveNgSlots=SaveNgSlotImages.IsChecked==true,
                    SaveVerdictMap=SaveVerdictMap.IsChecked==true,SaveDefectCrops=SaveDefectCrops.IsChecked==true}};
            c.ProductRules=fromStation?selectedLayout?.ProductRules:RuleEditor.ReadRules();
            if(plans==null && inputs.Length>0)c.CameraIds=inputs.Select(i=>i.Settings.CameraId).ToArray();
            c.ValidateGeometry(plans?.Count(p=>p.Enabled)??Math.Max(1,inputs.Length));return c;
        }
        async void LoadSamples(object s,RoutedEventArgs e)
        {if(IsHardware)return;
            await RunBusy(async ()=>
            {
                var loaded=await Task.Run(()=>Samples.LoadFull(Path.Combine(sampleDir,"16384x20000")));
                if(pendingPlans==null && masterSwitchError==null)SetLayout(Samples.FullLayout());
                BindInputs(loaded,null);Notice.Text="已載入三機各 16384 × 20000 Gray8　"+Path.Combine(sampleDir,"16384x20000");
            },loadingImages:true);
        }
        async void LoadImages(object s,RoutedEventArgs e)
        {if(IsHardware)return;
            bool supplement=ReferenceEquals(s,AddImagesButton);
            var paths=ChooseFiles("相機原圖|*.tif;*.tiff;*.png;*.bmp|所有檔案|*.*",true);
            if(paths==null)return;
            await RunBusy(async ()=>
            {
                if(paths.Length<1 || paths.Length>3)throw new InvalidDataException("每盤限 1～3 張原圖");
                InputOrigin.Folder(paths);
                var manifests=paths.Select(p=>Path.Combine(Path.GetDirectoryName(Path.GetFullPath(p)),"tray.json")).ToArray();
                if(manifests.Any(File.Exists))
                {
                    if(supplement)throw new InvalidDataException("封存原圖請整盤載入");
                    if(manifests.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=1)throw new InvalidDataException("請選取同一封存盤的原圖");
                    var dir=new DirectoryInfo(Path.GetDirectoryName(manifests[0]));
                    var store=new Archive(dir.Parent.FullName);var archived=store.Read(dir.Name);
                    if(!archived.Cameras.Select(c=>c.Image).OrderBy(p=>p).SequenceEqual(paths.Select(Path.GetFileName).OrderBy(p=>p),StringComparer.OrdinalIgnoreCase))
                        throw new InvalidDataException("請選取該盤所有相機原圖，以保留相機身分與有效行表");
                    BindInputs(await Task.Run(()=>ReplayInput.History(store,archived)),archived);
                    Notice.Text=masterSwitchError??("已辨識封存盤，沿用原始行號與配方　"+archived.Id);return;
                }
                var combined=supplement?inputs.Select(i=>i.ImagePath).Concat(paths).ToArray():paths;
                InputOrigin.CheckLoose(combined,Runtime.Store.Root);
                string[] recipes=paths.Select(p=>Path.ChangeExtension(p,"json")).ToArray();
                var loaded=await Task.Run(()=>ReplayInput.Files(paths,recipes));
                if(supplement)
                {
                    var missing=pendingPlans.Where(p=>p.Enabled && inputs.All(input=>input.Settings.CameraId!=p.Camera)).Select(p=>p.Camera).OrderBy(id=>id).ToArray();
                    var named=loaded.Select(i=>i.Settings.CameraId).Where(id=>id!=0).ToArray();
                    if(loaded.Length>missing.Length || named.Except(missing).Any())throw new InvalidDataException("請只選本盤缺少的相機原圖");
                    var available=new Queue<int>(missing.Except(named));
                    foreach(var item in loaded.Where(i=>i.Settings.CameraId==0))item.Settings.CameraId=available.Dequeue();
                    BindInputs(inputs.Concat(loaded).ToArray(),null);
                }
                else BindInputs(loaded,null);
                Notice.Text=(pendingPlans==null && loaded.Any(i=>!File.Exists(i.Settings.RecipePath))?"缺少相機配方，可僅取像；送檢前請選擇配方。　":"")+string.Join("　",paths.Select((p,i)=>"CAM "+loaded[i].Settings.CameraId+" = "+Path.GetFileName(p)));
            },loadingImages:true);
        }
        async Task RunBusy(Func<Task> action,bool loadingImages=false)
        {
            if(busy)return;busy=true;RefreshView();
            try{await action();}catch(Exception e){if(loadingImages)nextInputError="原圖載入失敗　"+e.Message;Fail(e);}finally{busy=false;RefreshView();}
        }
        void BindInputs(ReplayInput[] loaded,Tray from)
        {
            nextInputError=null;nextValidationKey=null;
            var active=pendingPlans?.Where(p=>p.Enabled).OrderBy(p=>p.Camera).ToArray();
            var identified=loaded.Select(i=>i.Settings.CameraId).Where(id=>id!=0);
            var preferred=active!=null && loaded.Length<=active.Length?active.Select(p=>p.Camera):Enumerable.Empty<int>();
            var remaining=new Queue<int>(preferred.Concat(Enumerable.Range(1,3)).Distinct().Except(identified));
            foreach(var item in loaded.Where(i=>i.Settings.CameraId==0))item.Settings.CameraId=remaining.Dequeue();
            replayingStandard=false;inputs=loaded.OrderBy(i=>i.Settings.CameraId).ToArray();parent=from;
            legacySourceWarning=from==null || from.RequiresImageFingerprint?"":string.Join("、",
                from.Cameras.Where(c=>c.PixelSha256==null).Select(c=>"CAM "+c.Id));
            if(from!=null && masterSwitchError==null) {SetLayout(from.Config);ExternalId.Text=from.External;}
            if(replay==null) SetPreviewCameras(NextInputs(false));
            DrawRecipes();
        }
        void SetPreviewCameras(ReplayInput[] group)
        {
            PreviewCamera.ItemsSource=group.Select(i=>"CAM "+i.Settings.CameraId).ToList();PreviewCamera.SelectedIndex=0;
        }
        void LoadLayout(object s,RoutedEventArgs e)
        {
            var path=ChooseFiles("整盤 JSON|*.json",false);if(path==null)return;
            string attempted=Path.GetFileNameWithoutExtension(path[0]);
            string folder=Path.GetDirectoryName(Path.GetFullPath(path[0]));
            Layout draft=null;
            try
            {
                var l=Json.Load<Layout>(path[0]);
                if(l==null)throw new InvalidDataException("主配方內容為空");
                if(!string.IsNullOrWhiteSpace(l.MasterName))attempted=l.MasterName;
                ResolveLayout(l,path[0]);
                draft=l;
                l.Validate(l.ActiveCameras()?.Length??l.CameraIds?.Length??1);
                ValidateMasterParameters(l,true);
                SelectLayout(l,true,folder);
                if(inputs.Length==0 && !IsHardware)Validation.Text="已載入 "+(l.MasterName??"整盤設定")+"，等待載入同盤原圖";
                else ShowValidation();
            }catch(Exception ex)
            {
                RejectMaster(attempted,ex);
                if(draft?.Cameras!=null)ShowLayoutEditor(draft,folder);
            }
        }
        static Recipe SelectedRecipe(ReplayInput i){return i.Settings.Archived??Recipe.Load(i.Settings.RecipePath);}
        static string Describe(Recipe r)
        {
            if(r.IsCapturePlaceholder)return "僅取像　此盤未選擇檢測配方";
            var plan=r.GetCameraPlan();if(plan!=null)return plan.Summary()+"\n"+string.Join("　",plan.ParameterFiles().Select(Path.GetFileName))+"　SHA256 "+r.Hash.Substring(0,12);
            var p=r.Parameters;return r.Name+"　"+r.Version+"\n頭 "+p.Head+"　中 "+p.Middle+"　尾 "+p.Tail+"\n曝光 "+p.Exposure+"　增益 "+p.Gain+"　SHA256 "+r.Hash.Substring(0,12);
        }
        void DrawRecipes()
        {
            if(RecipeRows==null)return;RecipeRows.Children.Clear();
            if(pendingPlans!=null)
            {
                RecipeRows.Children.Add(new TextBlock {Text=pendingName,FontWeight=FontWeights.SemiBold});
                foreach(var p in pendingPlans.Where(p=>p.Enabled).OrderBy(p=>p.Camera))
                    RecipeRows.Children.Add(new TextBlock {Text=p.Summary()+"\n"+string.Join("　",p.ParameterFiles().Select(Path.GetFileName))});
                return;
            }
            for(int i=0;i<inputs.Length;i++)
            {
                var item=inputs[i];int cam=item.Settings.CameraId;string desc;
                try{desc=item.Loose && item.Settings.Archived==null && !File.Exists(item.Settings.RecipePath)?"缺少配方，可僅取像；請選擇檢測配方":Describe(SelectedRecipe(item));}catch(Exception e){desc="載入失敗　"+e.Message;}
                var button=new Button {Content="CAM "+cam+"　選擇外部 Recipe…",HorizontalAlignment=HorizontalAlignment.Left};
                button.Click+=(o,e)=>
                {
                    var path=ChooseFiles("相機 Recipe|*.json",false);if(path==null)return;
                    item.Settings.Archived=null;item.Settings.AllowPreviewWithoutRecipe=false;item.Settings.RecipePath=path[0];ValidateNext(null,null);
                };
                RecipeRows.Children.Add(button);RecipeRows.Children.Add(new TextBlock {Text=desc,Margin=new Thickness(2,1,0,10)});
            }
            Validation.Text=masterSwitchError??"";
        }
        void ValidateNext(object s,RoutedEventArgs e)
        {
            DrawRecipes();
            nextValidationKey=null;
            RefreshView();
            ShowValidation();
        }
        void ShowValidation()
        {
            if(IsHardware)
            {
                Validation.Text=masterSwitchError??(hardware==null?"主配方已預選，等待啟動實機取像":"實機整組已驗證，下次觸發生效");
                return;
            }
            Validation.Text=masterSwitchError??(nextError==null?"整組已驗證，下次觸發生效":"無法啟動　"+nextError);
        }
        async void Trigger(object s,RoutedEventArgs e)
        {if(IsHardware)return;
            if(masterSwitchError!=null)
            {
                Runtime.Rejected(ExternalId.Text,masterSwitchError);
                Notice.Text=masterSwitchError;
                return;
            }
            if(busy)return;
            bool resume=player.IsEnabled;player.Stop();
            await RunBusy(async ()=>
            {
                Layout l;ReplayInput[] group;
                try{if(nextInputError!=null)throw new InvalidOperationException(nextInputError);if(inputs.Length==0)throw new InvalidOperationException("請先載入同盤原圖");l=GetLayout();group=NextInputs(true);VerifySampleLayout(l,group);}
                catch(Exception ex){Runtime.Rejected(ExternalId.Text,ex.Message);throw;}
                bool capture=Mode.SelectedIndex==0;
                string external=ExternalId.Text,origin=parent?.Id;
                var next=await Task.Run(()=>new ReplaySource(Runtime,l,group,capture,external,origin));
                replay=next;playingInputs=group;playingParent=parent;
                shownPreview=null;SetPreviewCameras(group);ResetPreview();Notice.Text="共用觸發已接收　"+next.Id;
                player.Start();
            });
            if(resume && replay!=null && !replay.Done)player.Start();
        }
        async Task MoveOne()
        {
            if(busy || replay==null || replay.Done){if(replay==null || replay.Done)player.Stop();return;}
            await RunBusy(async ()=>
            {
                try {await Task.Run(()=>replay.Step());}catch {player.Stop();throw;}
                if(replay.Done)player.Stop();
            });
        }
        async void Step(object s,RoutedEventArgs e){if(IsHardware)return;player.Stop();await MoveOne();}
        void Play(object s,RoutedEventArgs e){if(IsHardware)return;if(replay!=null && !replay.Done) player.Start();RefreshView();}
        void Pause(object s,RoutedEventArgs e){player.Stop();RefreshView();}
        void SelectLive(Tray t,Slot s){selectedTray=t;selectedSlot=s;selectionKey=null;RefreshView();}
        static string SlotText(Tray t,Slot s)
        {
            if(t==null || s==null)return "點選盤面片位查看原圖座標與判定";
            return string.Format("{0}　整盤第 {2} 列、第 {1} 行　CAM {3}　{4}　{5}\n原圖片位 ({6}, {7})　{8} × {9} px　{10}",
                t.Id,s.Row,s.Column,s.Camera,t.CaptureOnly && !s.Final?"未檢測（取像中）":ProductCounts.DisplayState(t,s),s.Reason,s.Bounds.X,s.Bounds.Y,s.Bounds.W,s.Bounds.H,
                (t.Config.Cameras==null?"":"相機內第 "+(s.Column-t.Config.ColumnOffset(s.Camera))+" 列、第 "+s.Row+" 行　")+string.Join("　",s.Defects.Select(d=>d.Caption()+" ("+d.Bounds.X+", "+d.Bounds.Y+") 幅 "+string.Join(",",d.Frames)+"　"+d.BodySummary())))+
                "\n掃描行 "+s.Bounds.Y+"～"+(s.Bounds.End-1)+"　"+ProductCounts.ReviewHint(t,s);
        }
        internal Action<string> MonitorTrace;
        void RefreshView()
        {
            if(monitor==null || TriggerButton==null || Queues==null)return;
            MonitorTrace?.Invoke("refresh-start");
            UpdateDiskWriteAlert();
            if(!screen.Capture(Runtime,selectedTray,MonitorTrace))return;
            MonitorTrace?.Invoke("snapshot-done");
            var t=screen.Current;var q=screen.Queue;
            UpdateReadiness();
            MonitorTrace?.Invoke("readiness-done");
            MonitorStep.IsEnabled=StepButton.IsEnabled=!busy && replay!=null && !replay.Done;
            ReceiveButton.Content=screen.Accepting?"停止接收觸發":"開始接收觸發";
            var nextInputs=NextInputs(false);
            SourceStatus.Text="回放取像　／　"+(pendingPlans?.Count(p=>p.Enabled)??nextInputs.Length)+" 支預選　已載入 "+nextInputs.Length+" 支　"+(t==null?"":t.Config.Clock)+
                (string.IsNullOrEmpty(legacySourceWarning)?"":"　舊盤來源未驗證　"+legacySourceWarning);
            monitor.Update(t,nextInputs,q);
            Queues.Foreground=string.IsNullOrEmpty(q.Warning) && q.TimedOutRunning==0?Brushes.Black:Brushes.DarkRed;
            CurrentCard.Render("目前取像盤",t,selectedSlot);PreviousCard.Render("上一盤",screen.Previous,selectedSlot);
            FrameStatus.Visibility=t?.FrameOnly==true?Visibility.Visible:Visibility.Collapsed;
            if(t?.FrameOnly==true)
                FrameStatus.Text=string.Join("\n",t.Cameras.Select(c=>"CAM "+c.Id+"　"+(c.Inspections.LastOrDefault()?.ToString()??"等待逐幅結果")));
            if(t!=null)
            {
                ActiveRecipes.Text=t.Id+"　"+t.Config.MasterName+"\n"+t.Config.FrameHeight+" 行 × "+t.Config.Frames+" 幅　重疊 "+t.Config.Overlap+" 行\n"+string.Join("\n\n",t.Cameras.Select(c=>"CAM "+c.Id+"　"+Describe(c.Recipe)));
            }
            MonitorTiming.Text=string.Join("\n",new[]{screen.Current,screen.Previous}.Where(v=>v!=null).Select(v=>
                (v==screen.Current?"目前盤 ":"上一盤 ")+v.Id+CameraTiming.Backlog(v)+"\n"+CameraTiming.DescribeTray(v)+"\n"+string.Join("\n",v.Cameras.Select(CameraTiming.Describe))));
            Detail.Text=SlotText(selectedTray,selectedSlot);
            OpenSlotPixels.IsEnabled=selectedSlot!=null;
            if(screen.Event!=null && screen.Event!=shownEvent)
            {shownEvent=screen.Event;Events.Text=string.Join("\n",screen.Events);}
            if(selectedSlot!=null)
            {
                string key=selectedTray.Id+"/"+selectedSlot.Row+"/"+selectedSlot.Column+"/"+selectedTray.SaveState+"/"+selectedSlot.State+"/"+selectedTray.Cameras.Single(c=>c.Id==selectedSlot.Camera).CompleteFrames;
                if(key!=selectionKey)
                {
                    selectionKey=key;LiveCrop.Source=null;
                    LoadSlotPreview(key,selectedTray,selectedSlot);
                }
            }
            ReplayState.Text=replay==null?"待觸發":(replay.Done?"送圖完成":player.IsEnabled?"連播中":"已暫停")+"　"+replay.NextFrame+" / "+(t?.Config.Frames??0)+" 幅";
            ReplayOrigin.Text="下一盤來源　"+(parent?.Id??"載入的原圖")+"　｜　本次 "+(t?.Id??"—")+"　"+(t?.Detector??"");
            if(ReplayPage.Visibility==Visibility.Visible)
            {
                DrawPreview();
                string signature=t?.Id+"/"+replay?.NextFrame+"/"+t?.Slots.Count(k=>k.Final)+"/"+PreviewCamera.SelectedIndex+"/"+t?.Cameras.Sum(c=>c.Inspections.Count);
                if(comparisonState!=signature){comparisonState=signature;DrawCompare();}
            }
            UpdateDeviceControls();
            MonitorTrace?.Invoke("refresh-done");
        }
        async void LoadSlotPreview(string key,Tray tray,Slot slot)
        {
            try
            {
                var box=slot.Defects.FirstOrDefault()?.Bounds??slot.Bounds;
                var bitmap=await Task.Run(()=>
                {
                    var preview=Runtime.Thumbnail(tray.Id,slot.Camera,box);if(preview!=null)return preview.Bitmap();
                    var saved=Runtime.Store.Read(tray.Id);var s=saved.Slots.First(k=>k.Row==slot.Row && k.Column==slot.Column);
                    var crop=s.Defects.FirstOrDefault()?.Crop;
                    if(crop!=null)return Raster.Load(Runtime.Store.FileFor(saved.Id,crop)).Bitmap();
                    var camera=saved.Cameras.Single(c=>c.Id==slot.Camera);
                    return camera.Image==null?null:Runtime.Store.Original(saved,camera).Thumbnail(box).Bitmap();
                });
                if(key==selectionKey)LiveCrop.Source=bitmap;
            }catch(Exception ex){if(key==selectionKey)Fail(ex);}
        }
        void ResetPreview(){shownPreview=null;RawImage.Set(null,null);SendImage.Set(null,null);RawLabel.Text="本次原始分幅";SendLabel.Text="送檢影像 · 青綠為重疊區";DrawCompare();}
        void PreviewChanged(object s,SelectionChangedEventArgs e){if(RawImage!=null){ResetPreview();RefreshView();}}
        void DrawPreview()
        {
            Preview p;
            int index=PreviewCamera.SelectedIndex;
            if(index<0 || screen.Current==null || index>=screen.Current.Cameras.Count)return;
            int cam=screen.Current.Cameras[index].Id;
            if(replay!=null && cam>0 && screen.Current!=null && replay.NextFrame>0)
            {
                var spans=screen.Current.Cameras[index].Spans.Where(s=>s.Frame==replay.NextFrame).ToList();
                if(spans.Count>0 && spans.All(s=>s.Issue!=null))
                {
                    shownPreview=null;RawImage.Set(null,null);SendImage.Set(null,null);
                    RawLabel.Text="原幅 "+replay.NextFrame+"　缺失 "+spans.First().Start+"–"+(spans.Last().Start+spans.Last().Count-1);
                    SendLabel.Text="缺失區段已隔離，送檢 0 行";return;
                }
            }
            if(!screen.Previews.TryGetValue(cam,out p))return;
            var inspection=screen.Current.Cameras[index].Inspections.LastOrDefault(f=>f.RawStart==p.Job.RawStart);
            if(shownPreview==p && shownInspection==inspection)return;
            shownInspection=inspection;
            shownPreview=p;var j=p.Job;
            RawLabel.Text="原幅 "+j.Frame+"　原圖行 "+j.RawStart+"–"+(j.RawStart+p.Raw.Height-1)+"　共 "+p.Raw.Height+" 行";
            SendLabel.Text="送檢行 "+j.SendStart+"–"+(j.SendStart+j.Pixels.Height-1)+"　共 "+j.Pixels.Height+" 行　重疊 "+j.Overlap+" 行";
            RawImage.Set(p.Raw,null);var marks=new List<Mark>();
            if(j.Overlap>0)marks.Add(new Mark {Box=new Box {W=j.Pixels.Width,H=j.Overlap},Color=Brushes.Turquoise,Band=true});
            if(inspection!=null)
            {
                SendLabel.Text+="　"+inspection;
                foreach(var d in inspection.Outcome.Defects)marks.Add(new Mark{Box=d.Bounds,Color=Brushes.Red});
            }
            SendImage.Set(j.Pixels,marks);DrawCompare();
        }
        void CompareMarks(object s,RoutedEventArgs e){DrawCompare();}
        void DrawCompare()
        {
            if(CompareImage==null || playingInputs==null)return;
            int c=PreviewCamera.SelectedIndex;if(c<0 || c>=playingInputs.Length)return;
            var img=playingInputs[c].Image;
            var marks=new List<Mark>();AddMarks(marks,playingParent,playingInputs[c].Settings.CameraId,OldMarks.IsChecked==true,true,Brushes.Orange);
            AddMarks(marks,screen.Current,playingInputs[c].Settings.CameraId,NewMarks.IsChecked==true,true,Brushes.Red);
            if(shownPreview!=null) marks.Add(new Mark {Box=new Box {Y=shownPreview.Job.RawStart,W=img.Width,H=shownPreview.Raw.Height},Color=Brushes.Cyan});
            CompareImage.Set(img,marks);
        }
        static void AddMarks(List<Mark> list,Tray t,int cam,bool defects,bool gaps,Brush color)
        {
            var camera=t?.Cameras.SingleOrDefault(item=>item.Id==cam);if(camera==null)return;
            if(defects)foreach(var observation in camera.Unassigned)list.Add(new Mark{Box=observation.Bounds,Color=color,Dashed=true});
            if(defects)foreach(var d in t.Slots.Where(s=>s.Camera==cam).SelectMany(s=>s.Defects)){
                if(d.AmbiguousObservations==null)list.Add(new Mark {Box=d.Bounds,Color=color});
                else foreach(var observation in d.AmbiguousObservations)list.Add(new Mark {Box=observation.Bounds,Color=color});
            }
            if(defects)foreach(var f in camera.Inspections)
                foreach(var d in f.Outcome.Defects)list.Add(new Mark {Box=d.Bounds.Shift(0,f.SendStart),Color=color});
            if(gaps)foreach(var sp in camera.Spans.Where(a=>a.Issue!=null))list.Add(new Mark {Box=new Box {Y=sp.Start,W=camera.Width,H=sp.Count},Band=true,Color=Brushes.MediumOrchid});
        }
        async void Search(object s,RoutedEventArgs e)
        {
            int gen=++historyGeneration;string query=Query.Text,keep=history?.Id;
            try
            {
                var issues=new List<string>();
                var found=await Task.Run(()=>Runtime.HistoryRows(query,(id,reason)=>issues.Add(id+"　"+reason)));
                var interrupted=await Task.Run(()=>Runtime.Store.Interrupted(query,(id,reason)=>issues.Add(id+"　"+reason)));
                if(gen!=historyGeneration)return;
                SetInterrupted(interrupted);
                HistoryWarnings.Text=issues.Count==0?"":"另有 "+issues.Count+" 筆未完成或無法讀取："+string.Join("、",issues.Take(3));
                HistoryWarnings.ToolTip=string.Join("\n",issues);
                pickingHistory=true;HistoryList.ItemsSource=found.Select(t=>t.Id+"　"+t.External).ToList();
                int i=found.FindIndex(t=>t.Id==keep); if(i<0 && found.Count>0)i=0;
                HistoryList.SelectedIndex=i;pickingHistory=false;ShowHistory(i<0?null:Runtime.Lookup(found[i].Id));
            }catch(Exception ex){pickingHistory=false;Fail(ex);}
        }
        void HistoryChanged(object s,SelectionChangedEventArgs e)
        {
            if(pickingHistory || HistoryList.SelectedItem==null)return;
            try {ShowHistory(Runtime.Lookup(HistoryList.SelectedItem.ToString().Split('　')[0]));}catch(Exception ex){Fail(ex);}
        }
        void ShowHistory(Tray t)
        {
            history=t;historySlot=null;historyBitmap=null;SlotImageExportStatus.Text=""; ReadHumanReview();
            HistoryInfo.Text=t==null?(InterruptedList.Items.Count>0?"符合查詢的中斷盤列於中斷盤對帳區":"查無符合紀錄"):t.Started+"　"+t.External+"\n"+t.ImagePolicy+"　DLL "+t.Detector+"\n來源 "+(t.Parent??"原始取像");
            HistorySnapshot.Text=t==null?"":t.Config.MasterName+"　"+t.Config.Clock+"　"+t.Config.Columns+" 列 × "+t.Config.Rows+" 行　分幅 "+t.Config.FrameHeight+" 行 × "+t.Config.Frames+
                "　重疊 "+t.Config.Overlap+" 行　"+t.SaveState+"\n"+PlanSummary(t.Config)+string.Join("\n\n",t.Cameras.Select(c=>"CAM "+c.Id+"　"+Describe(c.Recipe)+(string.IsNullOrEmpty(c.InputPath)?"":"\n原圖來源 "+c.InputPath)+"\n"+ProductCounts.For(t,c.Id).Description()+"\n原點 "+c.TriggerLine+
                "　可信起點 "+c.FirstTrustedLine+"　最後有效行 "+c.LastValidLine+"　切盤截止（不含）"+c.CutExclusive+"\n"+
                string.Join("\n",c.Spans.Select(a=>"幅 "+a.Frame+"　"+a.Start+"–"+(a.Start+a.Count-1)+"　"+(a.Issue??"有效")))));
            bindingHistoryCamera=true;
            try
            {
                HistoryCamera.ItemsSource=t?.Cameras.Select(c=>"CAM "+c.Id).ToList();
                HistoryCamera.SelectedIndex=t==null?-1:0;
            }
            finally{bindingHistoryCamera=false;}
            if(t!=null)
                foreach(var c in t.Cameras.Where(c=>c.InspectionSchedule.Count>0))
                    HistorySnapshot.Text+="\n逐幅檢測排程\n"+string.Join("\n",c.InspectionSchedule);
            var trace=t?.Burst;
            HistoryBurst.Text=trace?.Describe()??(t?.Config.DeviceReadings!=null?"此盤無逐機定幅開盤時序　實體首行同步待上機確認":"");
            HistoryBurst.Visibility=string.IsNullOrEmpty(HistoryBurst.Text)?Visibility.Collapsed:Visibility.Visible;
            if(t?.Config.DeviceReadings!=null)
                HistorySnapshot.Text+="\n開盤來源　"+(t.Config.DeviceSettings?.TrayStart??new TrayStartSettings()).Description()+
                    (TrayStartSettings.UsesBurst(t.Config)?"　米輪 Compare 逐行；各機首行同步待上機驗證":"　整盤影格；半幅實體行界待上機驗證")+
                    "\n"+string.Join("\n",t.Config.DeviceReadings.Select(c=>"CAM "+c.Camera+"　"+c.Features));
            ReplayHistoryButton.IsEnabled=t!=null && t.Cameras.All(c=>c.Image!=null) && hardware==null && !hardwareBusy;
            LoadHistoryCamera();
        }
        void HistoryCamChanged(object s,SelectionChangedEventArgs e)
        {
            if(!bindingHistoryCamera)LoadHistoryCamera();
        }
        async void LoadHistoryCamera()
        {
            int generation=++historyImageGeneration;
            int c=HistoryCamera.SelectedIndex;var t=history;historyBitmap=null; ResetReviewSelection();
            HistoryImageStatus.Text="";
            HistoryImage.Set(null,null);
            HistoryTiming.Text=t!=null && c>=0 && c<t.Cameras.Count?CameraTiming.DescribeTray(t)+"\n"+CameraTiming.Describe(t.Cameras[c]):"";
            if(historySlot!=null && (c<0 || t==null || c>=t.Cameras.Count || historySlot.Camera!=t.Cameras[c].Id))
            {historySlot=null;SlotImageExportStatus.Text="";}
            try
            {
                DrawHistory();
                if(t==null || c<0 || c>=t.Cameras.Count)return;
                var camera=t.Cameras[c];
                if(camera.Image!=null)
                {
                    HistoryImageStatus.Text="正在讀取並核對 CAM "+camera.Id+" 原圖";
                    var b=await Task.Run(()=>Runtime.Store.Original(t,camera));
                    if(generation!=historyImageGeneration)return;
                    historyBitmap=b;
                    HistoryImageStatus.Text="CAM "+camera.Id+(camera.PixelSha256==null?" 舊盤來源未驗證（無封存指紋）":" 原圖像素指紋已核對");
                    var key=(DefectList.SelectedItem as CropItem)?.Key;
                    int mode=SelectedContourMode.SelectedIndex;
                    DrawHistory();
                    if(key!=null)
                    {
                        DefectList.SelectedItem=DefectList.Items.Cast<CropItem>().FirstOrDefault(item=>item.Key==key);
                        SelectedContourMode.SelectedIndex=mode;
                    }
                }
            }catch(Exception ex)
            {
                if(generation!=historyImageGeneration)return;
                HistoryImageStatus.Text=ex.Message;Fail(ex);
            }
        }
        void HistoryMarks(object s,RoutedEventArgs e){DrawHistory();}
        class CropItem {public string Key;public string Caption {get;set;} public BitmapSource Photo {get;set;} public Defect Defect; public Slot Slot;}
        void DrawHistory()
        {
            if(HistoryImage==null)return;
            int index=HistoryCamera.SelectedIndex;
            int c=history!=null && index>=0 && index<history.Cameras.Count?history.Cameras[index].Id:0;HistoricalCard.Render("歷史盤",history,historySlot);
            UpdateSlotImageExport();
            var map=c>0?history.Cameras[index].VerdictMap:null;
            var savedSlot=historySlot?.SavedImage;
            HistoryImageFiles.Text=string.Join("　",new[]{map==null?null:"判定標記圖 "+map,
                savedSlot==null?null:"已存單枚 "+savedSlot}.Where(item=>item!=null));
            HistoryImageFiles.Visibility=HistoryImageFiles.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
            HistoryTiming.Text=c>0?CameraTiming.DescribeTray(history)+"\n"+CameraTiming.Describe(history.Cameras[index]):"";
            HistoryDetail.Text=SlotText(history,historySlot);
            if(AreaPanel.IsExpanded)ShowAreaRows();
            var marks=new List<Mark>();
            HistoryFrames.Visibility=history?.FrameOnly==true?Visibility.Visible:Visibility.Collapsed;
            HistoryFrames.ItemsSource=history==null || c<=0?null:history.Cameras[index].Inspections.OrderBy(f=>f.RawStart).ToList();
            if(history!=null && c>0)
            {
                if(ShowContours.IsChecked==true && history.Cameras[index].ContourSubmissions!=null)
                    foreach(var submission in history.Cameras[index].ContourSubmissions)
                        foreach(var path in submission.Paths)
                            marks.Add(new Mark{Contour=path,SendStart=submission.SendStart,
                                Color=path.DefectIndex.HasValue?Brushes.OrangeRed:Brushes.DeepSkyBlue});
                AddMarks(marks,history,c,HistoryOverlay.IsChecked==true,ShowGaps.IsChecked==true,Brushes.Red);
                if(historySlot!=null && historySlot.Camera==c)
                {
                    marks.Add(new Mark{Box=historySlot.Bounds,Color=Brushes.Cyan});
                    foreach(var rule in historySlot.RuleResults??Enumerable.Empty<ProductRuleResult>())
                    {
                        if(rule.Window==null)continue;
                        marks.Add(new Mark{Box=rule.Window,Color=Brushes.Gold,Dashed=true});
                        foreach(int number in rule.Defects)
                            if(number>0 && number<=historySlot.Defects.Count)
                                marks.Add(new Mark{Box=historySlot.Defects[number-1].Bounds,Color=Brushes.OrangeRed});
                    }
                }
                DefectList.ItemsSource=history.Slots.Where(k=>k.Camera==c && (historySlot==null || k==historySlot)).SelectMany(k=>k.Defects.Select((d,i)=>
                    new CropItem {Key=Archive.SlotBoxKey(k,i),Caption="第 "+k.Column+" 列、第 "+k.Row+" 行　"+(k.RuleResults==null?"":"#"+(i+1)+" ")+d.Caption()+" ("+d.Bounds.X+", "+d.Bounds.Y+")",Defect=d,Slot=k,
                        Photo=d.Crop==null?null:Raster.Load(Runtime.Store.FileFor(history.Id,d.Crop)).Bitmap()}))
                    .Concat(history.Cameras[index].Inspections.OrderBy(f=>f.RawStart).SelectMany(f=>f.Outcome.Defects.Select((d,i)=>
                    {
                        var box=d.Bounds.Shift(0,f.SendStart);
                        return new CropItem {Key=Archive.FrameBoxKey(c,f,i),Caption="幅 "+f.Frame+"　"+d.Kind+" ("+box.X+", "+box.Y+")",Defect=new Defect {Kind=d.Kind,Bounds=box}};
                    }))).ToList();
            }else DefectList.ItemsSource=null;
            RenderReviews(c,marks);
            historyOverviewMarks=marks;
            PaintContourMode();
            LocateSlot.IsEnabled=historySlot!=null && historyBitmap!=null;
            bool canReview=LocateSlot.IsEnabled && humanLog!=null && historySlot.Final &&
                ProductCounts.RowsCovered(history.Cameras[index],historySlot.Bounds);
            MarkOccupied.IsEnabled=MarkEmpty.IsEnabled=canReview;
            if(historySlot!=null)
            {
                var note=humanLog?.Latest().FirstOrDefault(m=>m.Key==Archive.PresenceKey(historySlot));
                if(note!=null)HistoryDetail.Text+="\n人工複核　"+ProductCounts.ManualPresenceHint(history,historySlot,note)+"　"+note.Reviewer;
            }
        }
        bool savingSlotImage;
        internal Func<string> SlotExportPath;
        void UpdateSlotImageExport()
        {
            if(SaveSelectedSlot==null)return;
            bool available=Archive.CanExportSlot(history,historySlot);
            SaveSelectedSlot.IsEnabled=!savingSlotImage && available;
            SaveSelectedSlot.ToolTip=historySlot==null?"請先選一個歷史片位":
                available?"按已封存的相機與片位範圍另存 TIFF":"這一格沒有完整原圖或自動存的單枚 TIFF";
        }
        async void SaveSelectedSlotClick(object sender,RoutedEventArgs e)
        {
            var tray=history;
            var slot=historySlot;
            if(savingSlotImage || !Archive.CanExportSlot(tray,slot))return;
            var dialog=new SaveFileDialog{Filter="單枚原圖 TIFF|*.tif",DefaultExt=".tif",
                FileName=$"{tray.Id}-CAM{slot.Camera}-R{slot.Row}C{slot.Column}.tif"};
            string file=SlotExportPath!=null?SlotExportPath():dialog.ShowDialog(this)==true?dialog.FileName:null;
            if(file==null)return;
            var bitmap=historyBitmap!=null && HistoryCamera.SelectedIndex>=0 &&
                tray.Cameras[HistoryCamera.SelectedIndex].Id==slot.Camera?historyBitmap:null;
            savingSlotImage=true;
            UpdateSlotImageExport();
            try
            {
                await Task.Run(()=>Runtime.Store.ExportSlotImage(tray,slot,bitmap,file));
                if(history==tray && historySlot==slot)
                    SlotImageExportStatus.Text=$"已另存　CAM {slot.Camera} 第 {slot.Column} 列、第 {slot.Row} 行　"+file;
            }
            catch(Exception ex)
            {
                if(history==tray && historySlot==slot)SlotImageExportStatus.Text="另存失敗　"+ex.GetBaseException().Message;
                else Fail(ex);
            }
            finally{savingSlotImage=false;UpdateSlotImageExport();}
        }
        void PickDefect(object s,SelectionChangedEventArgs e)
        {
            var d=DefectList.SelectedItem as CropItem;
            var sources=d?.Defect.Sources;
            bool hasSources=sources!=null && sources.Count>0;
            DefectSources.Text=hasSources?"送檢來源　"+d.Caption+"\n"+string.Join("\n",sources.Select(source=>source.Describe())):"";
            DefectSources.Visibility=hasSources?Visibility.Visible:Visibility.Collapsed;
            SelectHistoryContours(d);
            if(d!=null)
            {
                ReviewList.SelectedItem=null;SetManualStatuses(false);HistoryImage.Locate(d.Defect.Bounds);
                if(SelectedContourMode.SelectedIndex>=0)HistoryCompareArea.BringIntoView();
                var old=humanLog?.Latest().SingleOrDefault(m=>m.Key==d.Key);
                ReviewStatus.SelectedItem=ReviewStatus.Items.Cast<ComboBoxItem>().FirstOrDefault(x=>(string)x.Content==(old?.Status??"待確認"));
                ReviewNote.Text=old?.Note??"";ReviewMessage.Text=old==null?"":old.Reviewer+"　"+old.At;
            }}
        async void UseHistory(object s,RoutedEventArgs e)
        {
            var t=history;if(t==null || hardwareBusy || hardware!=null)return;CaptureSource.SelectedIndex=0;
            await RunBusy(async ()=>
            {
                var group=await Task.Run(()=>ReplayInput.History(Runtime.Store,t));
                BindInputs(group,t);((RadioButton)Nav.Children[3]).IsChecked=true;Notice.Text=masterSwitchError??"已載入原盤快照；可於配方頁逐機改選新版";
            },loadingImages:true);
        }
        async void OnClosing(object s,CancelEventArgs e)
        {
            if(closing)return;
            if(hardwareBusy || CameraEditors.Any(editor=>editor.TuningBusy)){e.Cancel=true;Notice.Text="設備操作中，請稍後關閉";return;}
            if(hardware!=null)
            {
                e.Cancel=true;
                await EndHardwareAsync();
                Close();
                return;
            }
            if(busy || Runtime.Unsaved.Length>0)
            {
                e.Cancel=true;player.Stop();if(busy){Notice.Text="正在處理本幅，請稍後關閉";return;}
                closing=true;IsEnabled=false;
                try
                {
                    await Task.Run(()=>{foreach(var id in Runtime.Unsaved)Runtime.Seal(id,"操作員關閉站台");});
                    while(Runtime.Unsaved.Length>0)
                    {
                        if(Runtime.HasSaveFailure)throw new IOException("寫檔失敗，請修正原因後重試");
                        await Task.Delay(100);
                    }
                    Close();
                }catch(Exception ex){closing=false;IsEnabled=true;Fail(ex);}
            }
        }
    }
}
