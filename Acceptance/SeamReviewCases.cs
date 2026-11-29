using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AoiStation;
using SeamFixture;

namespace Acceptance
{
    partial class Program
    {
        static void Marker(Raster image,int column,int start,int end)
        {
            image.Bytes[start*image.Stride+column]=101;
            image.Bytes[end*image.Stride+column]=201;
        }
        static Raster SeamImage(byte seed,bool firstProduct)
        {
            var image=new Raster(12,2000,PixelFormats.Gray8);
            for(int y=0;y<image.Height;y++)
            {
                image.Bytes[y*image.Stride]=(byte)((y+seed)%251);
                image.Bytes[y*image.Stride+11]=seed;
            }
            if(firstProduct){Marker(image,1,620,650);Marker(image,2,930,1110);}
            Marker(image,3,940,1230);Marker(image,4,1550,1650);
            return image;
        }
        static void SeamReviewCases()
        {
            var detector=new MarkerDetector();
            Check(Path.GetExtension(typeof(MarkerDetector).Assembly.Location)==".dll","測試核心未從 DLL 載入");
            var archive=new Archive(Fixture("SeamHistory"));
            var station=new Station(archive,detector);
            var plan=Plan(2,"頭尾",PlanFixtures());
            plan.Rows=2;plan.Columns=1;plan.ExpectedProducts=2;plan.SeamReviewLines=120;
            plan.Grid=new GridCalibration{Width=12,Height=2000,Rows=2,Columns=1,
                First=B(0,600,12,455),Last=B(0,1060,12,640)};
            var layout=new Layout{Frames=4,FrameHeight=500,Overlap=50,Cameras=new[]{plan}};
            var a=SeamImage(7,true);var b=SeamImage(23,false);
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var evidence=new ConcurrentQueue<string>();
            var faults=new ConcurrentQueue<string>();
            detector.OnInput=async job=>{
                var original=job.Pixels.Bytes[11]==7?a:b;
                if(!job.Pixels.Bytes.SequenceEqual(original.Slice(job.SendStart,job.Pixels.Height).Bytes))
                    faults.Enqueue(job.Key+" 像素或原盤錯誤");
                evidence.Enqueue(job.Key+","+job.SendStart+","+job.Pixels.Height);
                if(job.IsSeamReview && original==a)
                {
                    entered.TrySetResult(true);
                    await release.Task.ConfigureAwait(false);
                }
            };
            var source=new ReplaySource(station,layout,new[]{ReplayInput.From(a,null)},false,"seam-A");
            while(!source.Done)source.Step();
            Tray second;
            try
            {
                Wait(()=>entered.Task.IsCompleted,"A 未進入補判");
                var next=new ReplaySource(station,layout,new[]{ReplayInput.From(b,null)},false,"seam-B");
                while(!next.Done)next.Step();
                Wait(()=>!station.Unsaved.Contains(next.Id),"A 補判期間 B 未封存");
                second=archive.Read(next.Id);
                Check(station.Unsaved.Contains(source.Id) && station.Current.Id==next.Id,"跨盤隔離");
            }
            finally {release.TrySetResult(true);}
            Saved(station);
            var first=archive.Read(source.Id);
            var upper=first.Slots.Single(s=>s.Row==1);
            var lower=first.Slots.Single(s=>s.Row==2);
            var defect=upper.Defects.Single();
            Check(upper.Camera==2 && upper.State=="NG" && lower.State=="OK" && lower.Defects.Count==0 &&
                defect.Bounds.X==2 && defect.Bounds.Y==1020 && defect.Frames.SequenceEqual(new[]{3}),"頭尾歸屬／原圖座標");
            var combined=first.Cameras.Single().InspectionSchedule.Single(s=>s.SeamTargets!=null);
            Check(combined.RawStart==500 && combined.RawEnd==1500 && combined.SeamTargets.Contains("頭段") &&
                combined.SeamTargets.Contains("尾段") && upper.Reason.Contains("尾段　已確認") && lower.Reason.Contains("頭段　已確認"),"共用合圖或幅號追溯");
            upper=second.Slots.Single(s=>s.Row==1);lower=second.Slots.Single(s=>s.Row==2);
            Check(upper.State=="檢測無效" && upper.Reason.Contains("ERROR 待複核") && upper.ProductSeen==null &&
                !ProductCounts.SuspectMissing(second,upper) && !second.Counts.Missing.HasValue && lower.State=="OK","完全無回傳誤判或借用下一片頭段");
            Check(first.Cameras.Single().CompleteFrames==4 && second.Cameras.Single().CompleteFrames==4 &&
                Raster.Load(archive.FileFor(first.Id,first.Cameras[0].Image)).Bytes.SequenceEqual(a.Bytes) &&
                Raster.Load(archive.FileFor(second.Id,second.Cameras[0].Image)).Bytes.SequenceEqual(b.Bytes),"原幅數或 TIFF 像素");
            Check(faults.IsEmpty,string.Join("；",faults));
            File.WriteAllLines(Path.Combine(root,"seam-calls.csv"),new[]{"tray/camera/frame/rawStart[/seam],sendStart,height"}.Concat(evidence));
            Console.WriteLine("PASS SEAM: "+first.Id+" CAM2 frames 2+3 [500,1500), all pixels matched; both centers in frame 3; row 1 Tail NG (2,1020), row 2 Head OK. "+second.Id+" saved before A released; row 1 ERROR/review, missing unknown, row 2 OK; both TIFFs exact.");

            // A marker needs the other side of the nominal frame; only the second pair contains both endpoints.
            var alternative=SeamImage(23,true);
            alternative.Bytes[940*12+3]=alternative.Bytes[1230*12+3]=0;
            Marker(alternative,3,1160,1550);
            plan.Grid.Last=B(0,1220,12,480);plan.SeamReviewLines=300;
            var alternateStation=new Station(archive,new MarkerDetector());
            var alternate=new ReplaySource(alternateStation,layout,new[]{ReplayInput.From(alternative,null)},false,"seam-other-side");
            while(!alternate.Done)alternate.Step();Saved(alternateStation);
            var other=archive.Read(alternate.Id).Slots.Single(s=>s.Row==2);
            Check(other.State=="OK" && other.Reason.Contains("幅 2＋3 頭段　未找到") && other.Reason.Contains("幅 3＋4 頭段　已確認"),"另一側補判");

            plan.SeamReviewLines=120;plan.Grid.Last=B(0,1060,12,640);
            var setting=ReplayInput.From(a,null).Settings;
            var gap=alternateStation.Trigger(layout,new[]{setting},false,"seam-gap");
            alternateStation.Receive(gap,2,0,a.Slice(0,500));
            alternateStation.Gap(gap,2,1000,"漏拍 500 行");
            alternateStation.Receive(gap,2,1000,a.Slice(1000,1000));
            alternateStation.Seal(gap);Saved(alternateStation);
            var broken=archive.Read(gap);
            Check(broken.Slots[0].Reason.Contains("漏拍") && broken.Slots[1].Reason.Contains("影像缺行") &&
                broken.Cameras[0].InspectionSchedule.All(s=>s.SeamTargets==null) && !broken.Counts.Missing.HasValue,"跨越缺行或誤判缺片");
            plan.ExpectedProducts=1;plan.FixedEmptySlots=new[]{1};
            var empty=new ReplaySource(alternateStation,layout,new[]{ReplayInput.From(b,null)},false,"seam-reserved");
            while(!empty.Done)empty.Step();Saved(alternateStation);
            var reserved=archive.Read(empty.Id);
            Check(reserved.Slots[0].State=="預留空位" && reserved.Slots[1].State=="OK" && reserved.Counts.Missing==0,"預留空位誤報");
            plan.FixedEmptySlots=null;
            var variable=new ReplaySource(alternateStation,layout,new[]{ReplayInput.From(b,null)},false,"seam-variable");
            while(!variable.Done)variable.Step();Saved(alternateStation);
            var uncertain=archive.Read(variable.Id);
            Check(uncertain.Slots[0].Reason.Contains("ERROR 待複核") && !uncertain.Counts.Missing.HasValue,"可變格未確認卻結算短少");
            var failedStation=new Station(archive,new MarkerDetector{OnInput=job=>{
                if(job.IsSeamReview)throw new IOException("fixture seam exception");
                return Task.CompletedTask;
            }});
            var failed=new ReplaySource(failedStation,layout,new[]{ReplayInput.From(a,null)},false,"seam-core-error");
            while(!failed.Done)failed.Step();Saved(failedStation);
            var invalid=archive.Read(failed.Id);
            Check(invalid.Cameras[0].InspectionSchedule.Any(s=>s.SeamTargets!=null && s.Error=="fixture seam exception") &&
                invalid.Slots.All(s=>s.Reason.Contains("fixture seam exception") && s.Reason.Contains("ERROR 待複核")) &&
                !invalid.Counts.Missing.HasValue,"補判核心異常未保留");
            var offline=new Station(archive);
            var capture=new ReplaySource(offline,layout,new[]{ReplayInput.From(a,null)},true,"seam-no-dll");
            while(!capture.Done)capture.Step();Saved(offline);
            Check(archive.Read(capture.Id).Slots.All(s=>s.State=="未檢測"),"無 DLL 模式誤判");
            Console.WriteLine("PASS SEAM-GUARDS: opposite adjacent pair recovered Head; 500 missing lines never submitted; reserved slot excluded; variable positions and injected DLL exception remained unresolved; no DLL remains uninspected.");
        }

        static void SeamReviewWindow()
        {
            var station=new Station(new Archive(Fixture("SeamUI")),new MarkerDetector());
            var layout=Json.Copy(new Archive(Fixture("SeamHistory")).Search("seam-A").Single().Config);
            string folder=Fixture("SeamUI-input"),master=Path.Combine(folder,"master.json");
            string image=Path.Combine(folder,"CAM2.tif");
            layout.Cameras[0].SeamReviewLines=0;
            Json.Save(master,layout);SeamImage(23,false).Save(image);
            var window=new MainWindow(station,null){ShowActivated=false,ShowInTaskbar=false};
            window.Show();
            try
            {
                Page(window,1);
                window.ChooseFiles=(f,m)=>new[]{master};Press(window,"OpenMasterButton");
                Ui<Expander>(window,"MasterEditor").IsExpanded=true;window.UpdateLayout();
                var editor=Ui<StackPanel>(window,"PlanRows").Children.Cast<CameraPlanEditor>().ElementAt(1);
                var range=(TextBox)editor.FindName("SeamLines");
                Check(range.IsVisible && range.IsEnabled && range.Text=="0","配方補判範圍不可操作");
                range.Text="120";
                string saved=Path.Combine(folder,"updated.json");window.ChooseMasterDestination=()=>saved;
                Press(window,"SaveMasterButton");
                Check(Json.Load<Layout>(saved).ActiveCameras().Single().SeamReviewLines==120,"補判範圍未存進主配方");
                window.ChooseFiles=(f,m)=>new[]{saved};Press(window,"OpenMasterButton");
                Page(window,0);window.ChooseFiles=(f,m)=>new[]{image};Press(window,"ImagesButton");
                Ui<ComboBox>(window,"Mode").SelectedIndex=1;
                Pump(()=>Ui<Button>(window,"TriggerButton").IsEnabled,"測試 DLL 生產模式就緒");
                Press(window,"TriggerButton");Pump(()=>station.Current?.Closed==true && station.Unsaved.Length==0,"監控跨幅補判封存");
                string id=station.Current.Id;
                foreach(bool history in new[]{false,true})
                {
                    if(history){Page(window,2);Ui<TextBox>(window,"Query").Text=id;Press(window,"SearchButton");}
                    var card=Ui<TrayView>(window,history?"HistoricalCard":"CurrentCard");
                    var cells=(UniformGrid)card.FindName("Cells");
                    Pump(()=>cells.Children.OfType<Button>().Count()==2,"正確相機的兩個片位");
                    for(int row=0;row<2;row++)
                    {
                        cells.Children.OfType<Button>().ElementAt(row).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        string expected=row==0?"ERROR 待複核":"頭段　已確認";
                        Pump(()=>Ui<TextBlock>(window,history?"HistoryDetail":"Detail").Text.Contains(expected),"顯示 "+expected);
                        Check(Ui<TextBlock>(window,history?"HistoryDetail":"Detail").Text.Contains(id) &&
                            Ui<TextBlock>(window,history?"HistoryDetail":"Detail").Text.Contains("CAM 2"),"盤號相機歸屬");
                    }
                }
                Check(Ui<TextBox>(window,"HistorySnapshot").Text.Contains("跨幅補判 2＋3"),"歷史查不到補判幅號");
            }
            finally{window.Close();}
            Console.WriteLine("PASS WPF-SEAM: saved and reopened per-camera review range, triggered with fixture DLL on monitor, clicked both slots live and by tray ID in history; ERROR/review and confirmed head distinguished.");
        }
    }
}
