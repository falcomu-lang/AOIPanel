using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static CameraPlan Plan(int camera,string mode,string dir)
        {
            return new CameraPlan { Camera=camera,Enabled=true,Columns=3,Rows=10,ExpectedProducts=30,Mode=mode,
                Head=Path.Combine(dir,"頭.json"),Middle=Path.Combine(dir,"中.json"),Tail=Path.Combine(dir,"尾.json"),
                Full=Path.Combine(dir,"全幅.json") };
        }
        static string PlanFixtures()
        {
            var dir=Fixture("master-inputs");
            foreach(string part in new[]{"頭","中","尾","全幅"})Json.Save(Path.Combine(dir,part+".json"),new {stage=part});
            for(int camera=1;camera<=3;camera++)
            {
                var raster=new Raster(120,5000,PixelFormats.Gray8);
                for(int y=0;y<raster.Height;y++)for(int x=0;x<raster.Width;x++)
                    raster.Bytes[y*raster.Stride+x]=(byte)(camera*40+(y/500)*3+x/40);
                raster.Save(Path.Combine(dir,"CAM"+camera+".tif"));
            }
            return dir;
        }
        static void MasterLogic()
        {
            var dir=PlanFixtures();var left=Plan(1,"全幅",dir);var right=Plan(3,"頭尾",dir);
            right.Rows=2;right.Columns=2;right.ExpectedProducts=3;right.Middle="unused";
            var layout=new Layout {FrameHeight=5000,Frames=1,Cameras=new[]{right,left}};
            var dll=new Detector();
            dll.Answer=j=>{
                var p=j.CameraPlan;
                Check(p.Camera==j.Camera && j.Recipe.Stages.Keys.SequenceEqual(p.ParameterFiles()),"工作參數路由");
                var r=Empty(j);
                foreach(string stage in (p.Mode=="全幅"?new[]{"Full"}:p.Mode=="頭尾"?new[]{"Head","Tail"}:new[]{"Head","Middle","Tail"}))
                    r.Regions.Add(new Region{Stage=stage,Bounds=new Box{X=1,Y=1,W=3,H=4}});
                return r;
            };
            var station=new Station(new Archive(Fixture("MasterLogic")),dll);
            var inputs=new[]{1,3}.Select(id=>{
                var input=ReplayInput.From(Raster.Load(Path.Combine(dir,"CAM"+id+".tif")),null);
                input.Settings.CameraId=id;return input;
            }).ToArray();
            var first=new ReplaySource(station,layout,inputs,false,"sparse");
            right.Mode="頭中尾";right.Middle=Path.Combine(dir,"中.json");right.ExpectedProducts=4;
            first.Step();Saved(station);
            var a=station.Store.Read(first.Id);
            Check(a.Config.Rows==10 && a.Config.Columns==5 && a.Slots.Count==34 && a.Cameras.Select(c=>c.Id).SequenceEqual(new[]{1,3}),"非連號／異高盤面");
            Check(a.Config.ActiveCameras()[1].ExpectedProducts==3 && a.Cameras[1].Recipe.GetCameraPlan().Mode=="頭尾","觸發快照");
            Check(a.Slots.Count(k=>k.State=="OK")==2 && a.Slots.Single(k=>k.Row==1 && k.Column==4).Camera==3,"全幅與頭尾歸屬");
            Check(ReplayInput.History(station.Store,a)[1].Image.Bytes.SequenceEqual(inputs[1].Image.Bytes),"非連號合圖錯機");
            var second=new ReplaySource(station,layout,inputs,false,"new mode");second.Step();Saved(station);
            var b=station.Store.Read(second.Id);
            Check(b.Slots.Count(k=>k.State=="OK")==2 && b.Cameras[1].Recipe.Stages.Count==3,"頭中尾工作");
            var bad=Json.Copy(layout);bad.Cameras[0].Middle=Path.Combine(dir,"missing.json");
            try {new ReplaySource(station,bad,inputs,true,"bad");throw new Exception("放行遺失參數");}
            catch(InvalidDataException ex){Check(ex.Message.Contains("CAM 3"),"錯誤相機");}
            Check(station.Current.Id==second.Id,"錯誤配方改動目前盤");
            var hardware=new Station(new Archive(Fixture("MasterBoundary")));
            var reader=new SaperaSource(hardware,3);
            var settings=inputs.Select(i=>i.Settings).ToArray();
            var boundary=new TriggerBoundary{EndOld=0,StartNew=0,NewOrigin=0};
            var cut=reader.Trigger(layout,settings,new[]{boundary,null,boundary},true);
            var edge=new TriggerBoundary{EndOld=500,StartNew=500,NewOrigin=500};
            var onlyRight=Json.Copy(layout);onlyRight.Cameras.Single(p=>p.Camera==1).Enabled=false;
            var after=reader.Trigger(onlyRight,new[]{settings[1]},new[]{edge,null,edge},true);
            reader.Lines(1,0,inputs[0].Image.Slice(0,500));reader.Advance(1,500);
            reader.Lines(3,0,inputs[1].Image.Slice(0,500));reader.Advance(3,500);
            reader.Lines(3,500,inputs[1].Image);reader.Advance(3,5500);
            Saved(hardware);
            Check(hardware.Store.Read(cut).Incomplete && hardware.Store.Read(after).Cameras.Single().Id==3 &&
                ReplayInput.History(hardware.Store,hardware.Store.Read(after)).Single().Image.Bytes.SequenceEqual(inputs[1].Image.Bytes),
                "實體 ID 的延遲回呼或停用相機切盤錯誤");
            Console.WriteLine("PASS MASTER-LOGIC: CAM 1+3, unequal grids/counts, all three modes and actual parameter payloads, Full/Head/Middle/Tail replies, immutable snapshots, missing parameter rejection.");
        }

        static void MasterWindow()
        {
            var dir=Path.Combine(root,"master-inputs");
            var station=new Station(new Archive(Fixture("MasterUI")));
            var w=new MainWindow(station,Fixture("master-sample-recipes")){ShowActivated=false,ShowInTaskbar=false,Width=1536,Height=920};
            w.Show();
            try
            {
                Pump(()=>w.IsLoaded,"主配方視窗啟動");Page(w,1);Ui<Expander>(w,"MasterEditor").IsExpanded=true;
                w.UpdateLayout();Pump(()=>Ui<Button>(w,"SaveMasterButton").IsVisible,"主配方編輯區展開");
                var editors=Ui<StackPanel>(w,"PlanRows").Children.Cast<CameraPlanEditor>().ToArray();
                for(int i=0;i<2;i++)
                {
                    var editor=editors[i];
                    ((CheckBox)editor.FindName("EnabledCamera")).IsChecked=true;
                    ((TextBox)editor.FindName("ColumnCount")).Text="3";
                    ((TextBox)editor.FindName("RowCount")).Text="10";
                    ((TextBox)editor.FindName("ProductCount")).Text="30";
                    ((ComboBox)editor.FindName("InspectionMode")).SelectedIndex=i==0?0:2;
                    foreach(var row in ((StackPanel)editor.FindName("Files")).Children.Cast<DockPanel>().Where(row=>row.Visibility==Visibility.Visible))
                    {
                        var button=(Button)row.Children[0];var part=button.Content.ToString().Split('段')[0];
                        w.ChooseFiles=(f,m)=>new[]{Path.Combine(dir,part+".json")};
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
                    }
                }
                Ui<TextBox>(w,"MasterName").Text="雙機驗收";
                string masterFile=Path.Combine(dir,"雙機主配方.json");w.ChooseMasterDestination=()=>masterFile;
                Press(w,"SaveMasterButton");Check(File.Exists(masterFile),"主配方儲存");
                Press(w,"ApplyMasterButton");Check(Ui<TextBlock>(w,"Validation").Text.Contains("6 列 × 10 行"),"套用主配方");
                Render(w,"Master-recipe");
                w.ChooseFiles=(f,m)=>new[]{masterFile};Press(w,"OpenMasterButton");
                Page(w,0);
                w.ChooseFiles=(f,m)=>new[]{Path.Combine(dir,"CAM1.tif")};
                Press(w,"ImagesButton");Pump(()=>Ui<Button>(w,"AddImagesButton").IsEnabled,"可補載本盤原圖");
                var nextStatus=Ui<TextBlock>(w,"NextReady");var config=Ui<TextBlock>(w,"NextConfiguration");
                Check(nextStatus.Text.Contains("缺少 CAM 2 原圖") && !Ui<Button>(w,"TriggerButton").IsEnabled &&
                    !Ui<Button>(w,"ReplayTrigger").IsEnabled && station.Current==null,"缺圖未阻擋兩入口");
                Check(config.Text.Contains("雙機驗收") && config.Text.Contains("CAM1.tif") &&
                    config.Text.Contains("CAM 2") && config.Text.Contains("30 片") && config.Text.Contains("全幅"),"下一盤明細");
                Render(w,"Next-missing");
                w.ChooseFiles=(f,m)=>new[]{Path.Combine(dir,"CAM2.tif")};
                Press(w,"AddImagesButton");Pump(()=>nextStatus.Text.Contains("下一盤已就緒") && Ui<Button>(w,"TriggerButton").IsEnabled,"補圖後就緒");
                Check(config.Text.Contains("CAM1.tif") && config.Text.Contains("CAM2.tif") && Ui<Button>(w,"ReplayTrigger").IsEnabled,"補圖後兩機一致");
                Render(w,"Next-ready");
                Console.WriteLine("PASS NEXT-READY: missing CAM2 named on monitor; both triggers disabled; added CAM2 alone, retained CAM1, both entries ready.");
                Press(w,"TriggerButton");Pump(()=>station.Current!=null && station.Current.Closed && station.Unsaved.Length==0,"同盤兩機保存");
                var tray=station.Store.Read(station.Current.Id);
                Check(tray.Config.MasterName=="雙機驗收" && tray.Cameras.Count==2 && tray.Slots.Count==60 && station.Store.Search("").Count()==1,"一次觸發盤數");
                Check(tray.Cameras.All(c=>c.CompleteFrames==10) && tray.Config.ActiveCameras().All(p=>p.ExpectedProducts==30),"預計片數與原幅數");
                var lines=new List<string>{"page,tray,column,row,camera,localColumn,x,y,observedPixel"};
                Check(ProductCounts.For(tray).Description()=="格位 60　預計 60 片　實見 未檢測　缺片 未檢測","雙機純取像數量");
                VerifyButtons(w,tray,false,lines);Render(w,"Master-monitor");
                Page(w,2);Pump(()=>Ui<Button>(w,"ReplayHistoryButton").IsEnabled,"歷史列表");
                VerifyButtons(w,tray,true,lines);Render(w,"Master-history");
                File.WriteAllLines(Path.Combine(root,"Master-clicks.csv"),lines);
                Press(w,"ReplayHistoryButton");Pump(()=>Ui<ScrollViewer>(w,"ReplayPage").IsVisible,"歷史主配方回放");
                var path=Path.Combine(dir,"全幅.json");var moved=path+".offline";File.Move(path,moved);
                try
                {
                    Press(w,"ReplayTrigger");Pump(()=>station.Current.Id!=tray.Id && station.Current.Closed && station.Unsaved.Length==0,"封存參數獨立回放");
                    var replay=station.Store.Read(station.Current.Id);
                    Check(replay.Parent==tray.Id && replay.Cameras.Select(c=>c.Recipe.Hash).SequenceEqual(tray.Cameras.Select(c=>c.Recipe.Hash))
                        && replay.Slots.Count==60,"回放快照或盤面錯誤");
                }
                finally{File.Move(moved,path);}
                byte[] original=File.ReadAllBytes(path);
                try
                {
                    Json.Save(path,new {stage="全幅",revision=2});
                    Page(w,1);w.ChooseFiles=(f,m)=>new[]{masterFile};Press(w,"OpenMasterButton");
                    Page(w,3);string oldId=station.Current.Id;Press(w,"ReplayTrigger");
                    Pump(()=>station.Current.Id!=oldId && station.Current.Closed && station.Unsaved.Length==0,"同路徑新版參數回放");
                    var revised=station.Store.Read(station.Current.Id);
                    Check(revised.Cameras[1].Recipe.Hash!=tray.Cameras[1].Recipe.Hash &&
                        revised.Cameras[1].Recipe.Stages[path].SequenceEqual(File.ReadAllBytes(path)) &&
                        station.Store.Read(tray.Id).Cameras[1].Recipe.Stages[path].SequenceEqual(original),"外部新版與原盤快照混用");
                }finally{File.WriteAllBytes(path,original);}
                // Change the armed group while the archived tray retains its original layout.
                var sparse=Json.Load<Layout>(masterFile);
                sparse.Cameras[1].Enabled=false;
                sparse.Cameras[2]=Plan(3,"頭中尾",dir);sparse.Cameras[2].Columns=2;sparse.Cameras[2].Rows=2;sparse.Cameras[2].ExpectedProducts=3;
                string sparseFile=Path.Combine(dir,"非連號主配方.json");Json.Save(sparseFile,sparse);
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{sparseFile};Press(w,"OpenMasterButton");
                Page(w,0);w.ChooseFiles=(f,m)=>new[]{Path.Combine(dir,"CAM3.tif"),Path.Combine(dir,"CAM1.tif")};Press(w,"ImagesButton");
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled && Ui<TextBlock>(w,"Notice").Text.Contains("CAM 3 = CAM3.tif"),"反序載入非連號原圖");
                string previous=station.Current.Id;Press(w,"TriggerButton");
                Pump(()=>station.Current.Id!=previous && station.Current.Closed && station.Unsaved.Length==0,"非連號主配方觸發");
                Page(w,2);Pump(()=>Ui<TextBlock>(w,"HistoryDetail").IsVisible && Ui<ComboBox>(w,"HistoryList").Items.Count==4,"非連號歷史清單");
                Ui<TextBox>(w,"Query").Text=station.Current.Id;Press(w,"SearchButton");
                var sparseView=Ui<TrayView>(w,"HistoricalCard");var cells=(UniformGrid)sparseView.FindName("Cells");
                Pump(()=>cells.Children.OfType<Button>().Count()==34,"非等高盤面應有 34 個有效格");
                Check(cells.Columns==6 && cells.Children.Count==66 && cells.Children[3*6+4] is Border,"右機缺格排列");
                ((Button)cells.Children[2*6+5]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(Ui<ComboBox>(w,"HistoryCamera").SelectedItem.ToString()=="CAM 3" &&
                    Ui<TextBlock>(w,"HistoryDetail").Text.Contains("相機內第 2 列、第 2 行"),"非連號歷史點選");
                var last=station.Store.Read(station.Current.Id);
                Check(ReplayInput.History(station.Store,last)[1].Image.Bytes[0]==120,"反序輸入錯機");
                string shipped=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","..","samples","雙機3列10行"));
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{Path.Combine(shipped,"主配方.json")};Press(w,"OpenMasterButton");
                Page(w,0);w.ChooseFiles=(f,m)=>new[]{Path.Combine(shipped,"CAM1.tif"),Path.Combine(shipped,"CAM2.tif")};Press(w,"ImagesButton");
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled && Ui<TextBlock>(w,"Notice").Text.Contains("CAM 2 = CAM2.tif"),"交付範例載圖");
                previous=station.Current.Id;Press(w,"TriggerButton");
                Pump(()=>station.Current.Id!=previous && station.Current.Closed && station.Unsaved.Length==0,"交付範例存檔");
                var sample=station.Store.Read(station.Current.Id);
                Check(sample.Config.MasterName=="雙機各 3 列 10 行" && sample.Slots.Count==60 && sample.Cameras.Count==2 &&
                    sample.Cameras.All(c=>Raster.Load(Path.Combine(shipped,"CAM"+c.Id+".tif")).Bytes.SequenceEqual(
                        Raster.Load(station.Store.FileFor(sample.Id,c.Image)).Bytes)),"交付雙機範例逐像素");
                Console.WriteLine("PASS MASTER-SAMPLE: shipped portable master and both image files loaded through WPF; all composite pixels matched.");
                Console.WriteLine("PASS MASTER-SPARSE-WPF: reversed CAM3/CAM1 image selection; 34 slots in a 5x10 envelope, blank cells retained; clicked CAM3 local (2,2) and matched its image.");
            }
            finally{w.Close();}
            Console.WriteLine("PASS MASTER-WPF: saved and reopened master recipe; one trigger, CAM 1+2 each 3x10, 60 positions in one 6x10 tray. Clicked 60 live + 60 historical positions, checked camera, local coordinates, actual pixels, archived replay with external parameter offline.");
        }
        static void VerifyButtons(MainWindow w,Tray tray,bool history,List<string> lines,params int[] cameras)
        {
            if(cameras.Length==0)cameras=new[]{1,2};
            int columns=cameras.Length*3;
            var view=Ui<TrayView>(w,history?"HistoricalCard":"CurrentCard");
            var grid=(UniformGrid)view.FindName("Cells");
            Pump(()=>((TextBlock)view.FindName("Number")).Text.Contains(tray.Id) &&
                grid.Children.OfType<Button>().Count()==columns*10,"盤號與可操作片位數");
            Check(((TextBlock)view.FindName("Number")).Text.Contains(tray.Id+"　"+columns+" 列 × 10 行") && grid.Columns==columns+1,"盤號或軸向錯誤");
            var historyImages=new Dictionary<int,Raster>();
            for(int row=1;row<=10;row++)for(int col=1;col<=columns;col++)
            {
                var button=(Button)grid.Children[row*(columns+1)+col];
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
                int camera=cameras[(col-1)/3],local=(col-1)%3+1,y=(row-1)*tray.Config.TotalLines/10;
                var record=tray.Cameras.Single(c=>c.Id==camera);
                int x=(local-1)*record.Width/3;
                var detail=Ui<TextBlock>(w,history?"HistoryDetail":"Detail").Text;
                Check(detail.Contains(tray.Id) && detail.Contains("整盤第 "+col+" 列、第 "+row+" 行　CAM "+camera)
                    && detail.Contains("相機內第 "+local+" 列、第 "+row+" 行") && detail.Contains("("+x+", "+y+")"),"片位明細 "+detail);
                int pixel;
                if(history)
                {
                    Check(Ui<ComboBox>(w,"HistoryCamera").SelectedItem.ToString()=="CAM "+camera,"歷史原圖錯機");
                    var viewer=Ui<ImageViewer>(w,"HistoryImage");var tile=(Image)viewer.FindName("Tile");
                    Pump(()=>tile.Source!=null,"歷史原圖像素");
                    Check(FirstPixel((BitmapSource)tile.Source)==camera*40,"歷史原圖內容錯機");
                    Raster image;
                    if(!historyImages.TryGetValue(camera,out image))
                        historyImages.Add(camera,image=Raster.Load(w.Runtime.Store.FileFor(tray.Id,record.Image)));
                    pixel=image.Bytes[y*image.Stride+x];
                }
                else
                {
                    var crop=Ui<Image>(w,"LiveCrop");Pump(()=>crop.Source!=null,"片位小圖");
                    pixel=FirstPixel((BitmapSource)crop.Source);
                }
                Check(pixel==camera*40+(row-1)*3+local-1,"片位像素不符");
                lines.Add(string.Join(",",history?"history":"monitor",tray.Id,col,row,camera,local,x,y,pixel));
            }
        }
        static int FirstPixel(BitmapSource source)
        {
            var bytes=new byte[4];source.CopyPixels(new Int32Rect(0,0,1,1),bytes,4,0);return bytes[0];
        }
    }
}
