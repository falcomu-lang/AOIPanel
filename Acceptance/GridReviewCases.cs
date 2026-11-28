using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        // Independent fixture geometry in native pixels. Slot markers stay at the same
        // physical coordinates even when all nine products in a row are removed.
        static Box GridBox(int cam,int row,int local) => new Box {
            X=400+cam*40+(local-1)*5461, Y=220+cam*10+(row-1)*2000, W=4100, H=1430 };
        static bool Blank(string scenario,int cam,int row,int col) => row==5 &&
            (scenario=="row" || (scenario!="full" && scenario!="gap" && cam==2 && col==2));
        static int GridValue(int cam,int row,int col,int x,bool empty) =>
            cam*40+(row-1)*3+col-1+(empty?0:60+(x/64)%16);
        static Reply GridReply(Job j)
        {
            var reply=Empty(j);
            for(int row=1;row<=10;row++)
            {
                int y=(row-1)*2000+900;
                if(y<j.RawStart || y>=j.SendStart+j.Pixels.Height)continue;
                for(int col=1;col<=3;col++)
                {
                    int x=(col-1)*5461+1500;
                    byte tag=j.Pixels.Bytes[(y-j.SendStart)*j.Pixels.Stride+x];
                    if(tag==GridValue(j.Camera,row,col,x,true))continue;
                    if(tag!=GridValue(j.Camera,row,col,x,false))throw new InvalidDataException("unexpected fixture marker");
                    reply.Regions.Add(new Region { Stage="Full", Bounds=new Box{X=x,Y=y-j.SendStart,W=2,H=2} });
                }
            }
            return reply;
        }
        static string[] GridInputs(string sample,string scenario)
        {
            string dir=Fixture("images-"+scenario);
            var files=new List<string>();
            for(int cam=1;cam<=3;cam++)
            {
                string name="CAM"+cam+".tif",src=Path.Combine(sample,name),dst=Path.Combine(dir,name);
                if(Enumerable.Range(1,3).Any(c=>Blank(scenario,cam,5,c)))
                {
                    var image=Raster.Load(src);
                    for(int col=1;col<=3;col++)
                    {
                        if(!Blank(scenario,cam,5,col))continue;
                        int left=(col-1)*image.Width/3+320, right=col*image.Width/3-320;
                        var background=Enumerable.Repeat((byte)GridValue(cam,5,col,left,true),right-left).ToArray();
                        for(int y=8140;y<9860;y++) Buffer.BlockCopy(background,0,image.Bytes,y*image.Stride+left,background.Length);
                    }
                    image.Save(dst);
                }
                else File.Copy(src,dst);
                files.Add(dst);
            }
            return files.ToArray();
        }
        static void ClickControl(FrameworkElement parent,string name)
        {
            var button=(Button)parent.FindName(name);
            Check(button.IsVisible && button.IsEnabled,name+" 不可操作");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        }
        // The dialog runs a nested Dispatcher loop. Close it also on assertion failure.
        static void DriveModal<T>(Action open,Action<T> interact) where T:Window
        {
            Exception failure=null;bool seen=false;
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(35)};
            timer.Tick+=(s,e)=>{
                var dialog=Application.Current.Windows.OfType<T>().LastOrDefault(v=>v.IsVisible && v.Owner!=null);
                if(dialog==null)return;
                timer.Stop();
                try {dialog.UpdateLayout();interact(dialog);}
                catch(Exception ex){failure=ex;}
                finally {if(dialog.IsVisible)dialog.Close();seen=true;}
            };
            timer.Start();
            try{open();Pump(()=>seen,"開啟複核／校正視窗",30000);}
            finally{timer.Stop();}
            if(failure!=null)throw new Exception("操作視窗失敗",failure);
        }
        static void PickGridBox(GridCalibrationWindow dialog,string button,Box box)
        {
            ClickControl(dialog,button);
            var viewer=(ImageViewer)dialog.FindName("Picture");
            double scale=((Canvas)viewer.FindName("Surface")).Width/16384;
            viewer.BeginDrag(new Point((box.X+.25)*scale,(box.Y+.25)*scale));
            viewer.EndDrag(new Point((box.Right-.75)*scale,(box.End-.75)*scale));
        }
        static void GridReviewCases()
        {
            StartLargeApplication();
            string sample=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","..","samples","三機16384x20000"));
            string master=Path.Combine(root,"校正主配方.json");
            var editorWindow=new MainWindow(new Station(new Archive(Fixture("setup"))),Fixture("settings"));
            editorWindow.Show();
            try
            {
                Page(editorWindow,1);editorWindow.ChooseFiles=(f,m)=>new[]{Path.Combine(sample,"主配方.json")};Press(editorWindow,"OpenMasterButton");
                Ui<Expander>(editorWindow,"MasterEditor").IsExpanded=true;editorWindow.UpdateLayout();
                var editors=Ui<StackPanel>(editorWindow,"PlanRows").Children.Cast<CameraPlanEditor>().ToArray();
                for(int cam=1;cam<=3;cam++)
                {
                    var editor=editors[cam-1];
                    editorWindow.ChooseFiles=(f,m)=>new[]{Path.Combine(sample,"CAM"+cam+".tif")};
                    DriveModal<GridCalibrationWindow>(()=>ClickControl(editor,"CalibrateGrid"),d=>{
                        PickGridBox(d,"PickFirst",GridBox(cam,1,1));PickGridBox(d,"PickLast",GridBox(cam,10,3));
                        if(cam==3)Render((FrameworkElement)d.Content,"grid-preview",96);
                        ClickControl(d,"AcceptGrid");
                    });
                }
                editorWindow.ChooseMasterDestination=()=>master;Press(editorWindow,"SaveMasterButton");
                var cfg=Json.Load<Layout>(master);
                foreach(var p in cfg.Cameras)
                    Check(Json.Write(p.Grid.Cell(1,4))==Json.Write(GridBox(p.Camera,5,2)),"主配方保存逐機校正");
                var mismatch=Json.Copy(cfg);
                mismatch.Cameras[0].Grid.Width++;
                string bad=Path.Combine(root,"錯誤參考寬度.json");Json.Save(bad,mismatch);
                editorWindow.ChooseFiles=(f,m)=>new[]{bad};Press(editorWindow,"OpenMasterButton");Page(editorWindow,0);
                editorWindow.ChooseFiles=(f,m)=>Enumerable.Range(1,3).Select(c=>Path.Combine(sample,"CAM"+c+".tif")).ToArray();
                Press(editorWindow,"ImagesButton");
                Pump(()=>Ui<TextBlock>(editorWindow,"NextReady").Text.Contains("校正") &&
                    !Ui<Button>(editorWindow,"TriggerButton").IsEnabled,"錯誤校正尺寸擋住觸發",LargeTimeout);
                Check(editorWindow.Runtime.Current==null,"尺寸錯誤仍開盤");
                Console.WriteLine("PASS GRID SETUP: drew two boxes on each CAM, previewed and saved the three grids; wrong reference width blocked trigger");
            }
            finally{editorWindow.Close();}
            foreach(string scenario in new[]{"full","one","row","gap","reserved","variable","capture"})
                GridScenario(master,sample,scenario);
        }
        static string[] SeedGridGap(Layout cfg,string[] files)
        {
            var seed=new Station(new Archive(Fixture("gap-source")));
            var inputs=ReplayInput.Files(files,new string[3]);
            inputs[1].Spans=Enumerable.Range(0,40).Select(i=>new SpanRecord{Frame=i+1,Start=i*500,Count=500,Issue=i==17?"漏拍 500 行":null}).ToList();
            var run=new ReplaySource(seed,cfg,inputs,true,"gap-input");
            while(!run.Done)run.Step();
            Pump(()=>seed.Unsaved.Length==0 || seed.HasSaveFailure,"漏幅來源保存",LargeTimeout);
            var t=seed.Store.Read(run.Id);return t.Cameras.Select(c=>seed.Store.FileFor(t.Id,c.Image)).ToArray();
        }
        static void GridScenario(string master,string sample,string scenario)
        {
            var files=GridInputs(sample,scenario);
            var cfg=Json.Load<Layout>(master);
            if(scenario=="reserved" || scenario=="variable")
            {
                cfg.Cameras[1].ExpectedProducts=29;
                if(scenario=="reserved")cfg.Cameras[1].FixedEmptySlots=new[]{14};
            }
            if(scenario=="gap")files=SeedGridGap(cfg,files);
            string recipe=Path.Combine(root,scenario+".json");Json.Save(recipe,cfg);
            string history=Fixture("history");
            bool capture=scenario=="capture";
            var station=new Station(new Archive(history),capture?null:new Detector{Answer=GridReply});
            var w=new MainWindow(station,Fixture("settings"));w.Show();
            string id;
            try
            {
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{recipe};Press(w,"OpenMasterButton");Page(w,0);
                w.ChooseFiles=(f,m)=>files;Press(w,"ImagesButton");
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"載圖",LargeTimeout);
                if(!capture)Ui<ComboBox>(w,"Mode").SelectedIndex=1;
                Ui<TextBox>(w,"ExternalId").Text=scenario;Press(w,"TriggerButton");
                Pump(()=>station.Current!=null && station.Current.Closed && (station.Unsaved.Length==0 || station.HasSaveFailure),"情境封存 "+scenario,LargeTimeout);
                id=station.Current.Id;var t=station.Store.Read(id);
                int suspect=t.Slots.Count(s=>ProductCounts.SuspectMissing(t,s));
                int invalid=t.Slots.Count(s=>s.State=="檢測無效");
                Check(suspect==(scenario=="one"?1:scenario=="row"?9:0) && invalid==(scenario=="gap"?3:0),"異常片數 "+scenario+" "+suspect+"/"+invalid);
                Check(t.Slots.Count==90 && t.Config.Columns==9 && t.Config.Rows==10 && t.Cameras.Count==3,"整盤配置");
                foreach(var slot in t.Slots)
                {
                    int cam=(slot.Column-1)/3+1,local=(slot.Column-1)%3+1;
                    var box=GridBox(cam,slot.Row,local);
                    Check(cam==slot.Camera && Json.Write(slot.Bounds)==Json.Write(box),"固定原圖格位");
                    string expected=capture?"未檢測":scenario=="gap" && cam==2 && slot.Row==5?"檢測無效":
                        !Blank(scenario,cam,slot.Row,local)?"OK":scenario=="reserved"?"預留空位":scenario=="variable"?"空位":"缺片";
                    Check(slot.State==expected,"格位 "+slot.Column+"/"+slot.Row+" "+slot.State+" 預期 "+expected);
                }
                Check(t.Counts.Missing==(capture || scenario=="gap"?(int?)null:suspect),"缺片總計");
                GridReviewClick(w,t,false,scenario,5,5);
                if(scenario=="row")GridReviewClick(w,t,false,scenario,7,6);
                Console.WriteLine("PASS GRID {0} {1}: 90 mapped slots, suspects={2}, invalid={3}, missing={4}",scenario,id,suspect,invalid,t.Counts.Missing?.ToString()??t.Counts.Status);
            }
            finally{w.Close();}
            var reader=new MainWindow(new Station(new Archive(history)),Fixture("settings"));reader.Show();
            try
            {
                Page(reader,2);Ui<TextBox>(reader,"Query").Text=id;Press(reader,"SearchButton");
                Pump(()=>Ui<ComboBox>(reader,"HistoryList").Items.Count==1 &&
                    ((TextBlock)Ui<TrayView>(reader,"HistoricalCard").FindName("Number")).Text.Contains(id),"重開查指定盤",LargeTimeout);
                var t=reader.Runtime.Store.Read(id);
                GridReviewClick(reader,t,true,scenario,5,5);
                if(scenario=="row")GridReviewClick(reader,t,true,scenario,7,6);
                if(capture)
                {
                    Press(reader,"MarkEmpty");
                    Check(reader.Runtime.Store.Reviews(id).Changes.Single().Status=="人工確認空位" &&
                        Ui<TextBlock>(reader,"HistoryDetail").Text.Contains("人工確認空位，應放產品，疑似缺片") &&
                        reader.Runtime.Store.Read(id).Slots.All(s=>s.State=="未檢測"),"人工複核獨立保存");
                }
                if(scenario=="reserved" || scenario=="variable")
                {
                    Press(reader,"MarkEmpty");
                    Check(reader.Runtime.Store.Reviews(id).Changes.Single().Status=="人工確認空位" &&
                        !Ui<TextBlock>(reader,"HistoryDetail").Text.Contains("疑似缺片"),"合法空位的人工複核誤報");
                }
                if(scenario=="gap")Check(!Ui<Button>(reader,"MarkEmpty").IsEnabled,"缺行仍可確認空位");
                if(scenario=="one")Render(reader,"history-one-missing");
                Console.WriteLine("PASS GRID REVIEW {0}: monitor crop and reopened historical TIFF match selected camera, native bounds and fixture pixel",scenario);
            }
            finally{reader.Close();}
        }
        static void GridReviewClick(MainWindow w,Tray t,bool history,string scenario,int column,int row)
        {
            var card=Ui<TrayView>(w,history?"HistoricalCard":"CurrentCard");
            Pump(()=>((TextBlock)card.FindName("Number")).Text.Contains(t.Id),"盤卡更新");
            var cells=(UniformGrid)card.FindName("Cells");
            var button=(Button)cells.Children[row*10+column];button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
            int cam=(column-1)/3+1,local=(column-1)%3+1;var box=GridBox(cam,row,local);
            int pixel=GridValue(cam,row,local,box.X,Blank(scenario,cam,row,local));
            var detail=Ui<TextBlock>(w,history?"HistoryDetail":"Detail").Text;
            Check(detail.Contains("("+box.X+", "+box.Y+")") && detail.Contains("CAM "+cam),"點選座標 "+detail);
            bool suspect=(scenario=="one" || scenario=="row") && row==5;
            Check(detail.Contains("疑似缺片")==suspect && ((string)button.Content=="疑似缺片")==suspect,"缺片提示 "+detail);
            if(scenario=="gap")Check(detail.Contains("影像不完整") && detail.Contains("8500～8999"),detail);
            if(scenario=="reserved")Check(detail.Contains("預留空位"),detail);
            if(history)
            {
                Pump(()=>Ui<Button>(w,"LocateSlot").IsEnabled,"原圖載入",LargeTimeout);
                Press(w,"LocateSlot");
                Check((string)Ui<ComboBox>(w,"HistoryCamera").SelectedItem=="CAM "+cam,"歷史相機");
                var original=w.Runtime.Store.Original(t,t.Cameras.Single(c=>c.Id==cam));
                Check(original.Bytes[box.Y*original.Stride+box.X]==pixel,"原盤像素");
            }
            else
            {
                var crop=Ui<Image>(w,"LiveCrop");Pump(()=>crop.Source!=null,"監控片位圖",LargeTimeout);
                Check(FirstPixel((BitmapSource)crop.Source)==pixel,"監控小圖像素");
                DriveModal<Window>(()=>Press(w,"OpenSlotPixels"),d=>{
                    var viewer=((DockPanel)d.Content).Children.OfType<ImageViewer>().Single();
                    Check(((TextBlock)viewer.FindName("ScaleLabel")).Text.Contains(box.W+" × "+box.H),"原尺寸裁圖");
                    Check(FirstPixel((BitmapSource)((Image)viewer.FindName("Tile")).Source)==pixel,"原尺寸裁圖像素");
                });
            }
        }
    }
}
