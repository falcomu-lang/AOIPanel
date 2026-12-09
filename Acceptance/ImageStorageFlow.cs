using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
        sealed class StorageDetector : IDetector
        {
            public string Version => "TEST/Storage slots";
            public void ValidateRecipe(int camera, Recipe recipe) {}
            public Task<Reply> InspectAsync(Job job, CancellationToken cancellation)
            {
                var result=new Reply {Key=job.Key,Located=true};
                result.Regions.Add(new Region{Stage="Full",Bounds=B(12,55,45,200)});
                result.Regions.Add(new Region{Stage="Full",Bounds=B(95,55,45,200),
                    Defects={new Defect{Kind="刮傷",Bounds=B(115,90,12,20)}}});
                return Task.FromResult(result);
            }
        }

        static void ImageStorageWindow()
        {
            StartLargeApplication();
            var raster=new Raster(160,500,PixelFormats.Gray8);
            for(int y=0;y<raster.Height;y++)
                for(int x=0;x<raster.Width;x++)
                    raster.Bytes[y*raster.Stride+x]=(byte)(25+(x*3+y*7)%160);
            string input=Path.Combine(Fixture("storage-input"),"CAM1.tif");
            raster.Save(input);
            var plan=Plan(1,"全幅",PlanFixtures());
            plan.Columns=2;plan.Rows=1;plan.ExpectedProducts=2;
            string master=Path.Combine(Fixture("storage-master"),"主配方.json");
            Json.Save(master,new Layout{FrameHeight=500,Frames=1,Overlap=0,MasterName="保存驗收",Cameras=new[]{plan}});
            var archive=new Archive(Fixture("storage-history"));
            var station=new Station(archive,new StorageDetector());
            var window=new MainWindow(station,Fixture("storage-station")){Width=1450,Height=950,ShowActivated=false,ShowInTaskbar=false};
            window.Show();
            string allOff,originalsOnly,ngOnly,mapOnly;
            try
            {
                Ui<ComboBox>(window,"Mode").SelectedIndex=1;
                Page(window,1);window.ChooseFiles=(f,m)=>new[]{master};Press(window,"OpenMasterButton");
                Check(Ui<ComboBox>(window,"SaveOriginalImages").SelectedIndex==0 && Ui<CheckBox>(window,"SaveDefectCrops").IsChecked==true,
                    "舊配方保存預設");
                Page(window,0);window.ChooseFiles=(f,m)=>new[]{input};Press(window,"ImagesButton");
                Pump(()=>Ui<Button>(window,"TriggerButton").IsEnabled,"封存驗收載入原圖");

                string Run(string label,bool original,bool ng,bool map,bool defect)
                {
                    Page(window,1);
                    Ui<ComboBox>(window,"SaveOriginalImages").SelectedIndex=(int)(original?OriginalImageMode.EveryTray:OriginalImageMode.Off);
                    Ui<CheckBox>(window,"SaveNgSlotImages").IsChecked=ng;
                    Ui<CheckBox>(window,"SaveVerdictMap").IsChecked=map;
                    Ui<CheckBox>(window,"SaveDefectCrops").IsChecked=defect;
                    if(label=="all-on")Render(window,"storage-settings",144);
                    Page(window,0);
                    Ui<TextBox>(window,"ExternalId").Text=label;
                    Press(window,"TriggerButton");
                    Pump(()=>archive.Search(label).Any(),"保存開關 "+label,45000);
                    var tray=new Archive(archive.Root).Search(label).Single();
                    var camera=tray.Cameras.Single();
                    var ok=tray.Slots.Single(slot=>slot.Column==1);
                    var bad=tray.Slots.Single(slot=>slot.Column==2);
                    Check(ok.State=="OK" && bad.State=="NG" && bad.Defects.Count==1 && ok.SavedImage==null,label+" 逐枚判定");
                    Check((camera.Image!=null)==original && (bad.SavedImage!=null)==ng && (camera.VerdictMap!=null)==map &&
                        (bad.Defects.Single().Crop!=null)==defect,label+" 封存輸出清單");
                    string[] files=Directory.GetFiles(Path.Combine(archive.Root,tray.Id))
                        .Where(p=>p.EndsWith(".tif",StringComparison.OrdinalIgnoreCase)||p.EndsWith(".png",StringComparison.OrdinalIgnoreCase))
                        .Select(Path.GetFileName).ToArray();
                    Check(files.Length==(original?1:0)+(ng?1:0)+(map?1:0)+(defect?1:0),label+" 實際影像檔數");
                    if(original)Check(Raster.Load(archive.FileFor(tray.Id,camera.Image)).Bytes.SequenceEqual(raster.Bytes),label+" 原圖像素");
                    if(ng)CheckSlotPixels(raster,bad,archive.FileFor(tray.Id,bad.SavedImage));
                    if(map)CheckVerdictMap(archive.FileFor(tray.Id,camera.VerdictMap),true);
                    Console.WriteLine("PASS STORAGE {0} {1}: OK/NG persisted; original={2}, NG slot={3}, verdict PNG={4}, defect TIFF={5}",
                        label,tray.Id,original,ng,map,defect);
                    return tray.Id;
                }

                Run("all-on",true,true,true,true);
                allOff=Run("all-off",false,false,false,false);
                originalsOnly=Run("original-only",true,false,false,false);
                ngOnly=Run("ng-only",false,true,false,false);
                mapOnly=Run("map-only",false,false,true,false);
                Run("defect-only",false,false,false,true);

                Page(window,1);
                var editor=Ui<Expander>(window,"MasterEditor");editor.IsExpanded=true;
                window.UpdateLayout();
                Pump(()=>Ui<Button>(window,"SaveMasterButton").IsVisible && Ui<Button>(window,"SaveMasterButton").IsEnabled,
                    "主配方另存按鈕");
                string savedMaster=Path.Combine(Fixture("storage-saved-master"),"saved.json");
                window.ChooseMasterDestination=()=>savedMaster;
                Press(window,"SaveMasterButton");
                var saved=Json.Load<Layout>(savedMaster);
                Check(saved.Storage.Original==OriginalImageMode.Off && saved.Storage.SaveDefectCrops &&
                    !saved.Storage.SaveNgSlots && !saved.Storage.SaveVerdictMap,"另存主配方應保留開關");
            }
            finally {window.Close();}

            var reopened=new Archive(archive.Root);
            var reader=new MainWindow(new Station(reopened),Fixture("storage-reader")){Width=1450,Height=950,ShowActivated=false,ShowInTaskbar=false};
            reader.Show();
            try
            {
                Page(reader,2);
                void Select(string id,int col)
                {
                    Ui<TextBox>(reader,"Query").Text=id;
                    Press(reader,"SearchButton");
                    var card=Ui<TrayView>(reader,"HistoricalCard");
                    var cells=(UniformGrid)card.FindName("Cells");
                    Pump(()=>cells.Children.OfType<Button>().Count()==2 &&
                        Ui<ComboBox>(reader,"HistoryList").SelectedItem?.ToString().Contains(id)==true,"重開同盤片位");
                    var button=cells.Children.OfType<Button>().ElementAt(col-1);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
                }
                void Export(string tag,string id,int col)
                {
                    Select(id,col);
                    string destination=Path.Combine(root,tag+".tif");
                    reader.SlotExportPath=()=>destination;
                    var button=Ui<Button>(reader,"SaveSelectedSlot");
                    Check(button.IsEnabled,"另存路徑應可用");
                    Press(reader,"SaveSelectedSlot");
                    Pump(()=>File.Exists(destination) && button.IsEnabled &&
                        Ui<TextBlock>(reader,"SlotImageExportStatus").Text.Contains(tag+".tif"),"片位 TIFF 另存完成");
                    CheckSlotPixels(raster,reopened.Read(id).Slots.Single(s=>s.Column==col),destination);
                    if(tag=="manual-NG")
                    {
                        button.BringIntoView();
                        reader.UpdateLayout();
                        Render(reader,"storage-export",144);
                    }
                }
                Export("manual-OK",originalsOnly,1);
                Export("manual-NG",ngOnly,2);
                string wrongExtension=Path.Combine(root,"manual-wrong.png");
                reader.SlotExportPath=()=>wrongExtension;
                Press(reader,"SaveSelectedSlot");
                Pump(()=>Ui<TextBlock>(reader,"SlotImageExportStatus").Text.Contains("副檔名"),"TIFF 副檔名檢查");
                Check(!File.Exists(wrongExtension),"不要輸出假 PNG");
                Select(allOff,2);
                Check(!Ui<Button>(reader,"SaveSelectedSlot").IsEnabled &&
                    Ui<TextBlock>(reader,"HistoryDetail").Text.Contains("NG") &&
                    Ui<TextBlock>(reader,"SlotImageExportStatus").Text=="","全部關閉後仍可查 NG，並停用裁切");
                Render(reader,"storage-all-off",144);
                Select(mapOnly,1);
                Check(Ui<TextBlock>(reader,"HistoryDetail").Text.Contains("OK"),"只存判定圖時仍可查 OK");
            }
            finally {reader.Close();}

            var frameStation=new Station(new Archive(Fixture("storage-frame-history")),new FrameFixture());
            var frameLayout=new Layout{FrameHeight=500,Frames=5,Overlap=0,Rows=1,Columns=2,Cameras=new[]{plan},
                ImageStorage=new ImageStorageOptions{Original=OriginalImageMode.Off,SaveNgSlots=true,SaveVerdictMap=true,SaveDefectCrops=false}};
            var frameInput=ReplayInput.From(new Raster(160,2500,PixelFormats.Gray8),null);
            var frameRun=new ReplaySource(frameStation,frameLayout,new[]{frameInput},false,"frame-only-NG");
            while(!frameRun.Done)frameRun.Step();
            Saved(frameStation);
            var frameTray=frameStation.Store.Read(frameRun.Id);
            var record=frameTray.Cameras.Single();
            Check(frameTray.FrameOnly && record.Inspections.Any(f=>f.Verdict=="NG") &&
                frameTray.Slots.All(slot=>slot.State=="未檢測" && slot.SavedImage==null) && record.Image==null && record.VerdictMap!=null,
                "逐幅 NG 進入自動單枚存圖或逐枚判定");
            CheckVerdictMap(frameStation.Store.FileFor(frameTray.Id,record.VerdictMap),false);
            Console.WriteLine("PASS STORAGE EXPORT: original crop and saved NG fallback match all pixels; all-off history preserves grades and disables manual crop.");
            Console.WriteLine("PASS STORAGE FRAME-ONLY {0}: frame NG retained; zero per-slot TIFFs; mark PNG has no OK/NG colors.",frameTray.Id);
        }

        static void CheckSlotPixels(Raster original,Slot slot,string file)
        {
            var expected=original.Sample(slot.Bounds,slot.Bounds.W,slot.Bounds.H);
            var actual=Raster.Load(file);
            Check(expected.Width==actual.Width && expected.Height==actual.Height && actual.Bytes.SequenceEqual(expected.Bytes),
                "單枚 TIFF 原尺寸或像素 "+file);
        }

        static void CheckVerdictMap(string file,bool classified)
        {
            using(var stream=File.OpenRead(file))
            {
                var source=new FormatConvertedBitmap(BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad),PixelFormats.Bgr24,null,0);
                int stride=source.PixelWidth*3;
                var pixels=new byte[stride*source.PixelHeight];
                source.CopyPixels(pixels,stride,0);
                bool red=false,green=false;
                for(int i=0;i<pixels.Length;i+=3)
                {
                    red|=pixels[i+2]>180 && pixels[i+1]<60 && pixels[i]<60;
                    green|=pixels[i+1]>100 && pixels[i+2]<65 && pixels[i]<65;
                }
                Check(red==classified && green==classified,"判定圖每格顏色與逐枚狀態不符 "+file);
            }
        }
    }
}
