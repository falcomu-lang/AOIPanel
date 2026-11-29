using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AoiStation;
using SeamFixture;

namespace Acceptance
{
    partial class Program
    {
        static void SeamScratches()
        {
            var archive=new Archive(Fixture("ScratchHistory"));
            var plan=Plan(2,"頭中尾",PlanFixtures());
            plan.Rows=2;plan.Columns=1;plan.ExpectedProducts=2;plan.SeamReviewLines=120;
            plan.Grid=new GridCalibration{Width=12,Height=2000,Rows=2,Columns=1,
                First=B(0,600,12,455),Last=B(0,1060,12,640)};
            var layout=new Layout{Frames=4,FrameHeight=500,Overlap=0,Cameras=new[]{plan}};
            var csv=new List<string>{"case,tray,camera,slotRow,defectX,defectY,width,height,jobKey,sendStart,inputHeight,localX,localY"};
            foreach(string scenario in new[]{"one","two","two-overlapping-boxes"})
            {
                var image=SeamImage(7,true);
                var columns=scenario=="one"?new[]{5}:new[]{5,7};
                foreach(int x in columns)
                    for(int y=1018;y<1027;y++)image.Bytes[y*image.Stride+x]=211;
                int padding=scenario=="two-overlapping-boxes"?1:0;
                var responses=new ConcurrentDictionary<string,Box[]>();
                var detector=new MarkerDetector{ScratchBoxPadding=padding,OnReply=(job,reply)=>{
                    responses[job.Key]=reply.Regions.SelectMany(r=>r.Defects).Select(d=>d.Bounds.Shift(0,0)).ToArray();
                }};
                var station=new Station(archive,detector);
                var replay=new ReplaySource(station,layout,new[]{ReplayInput.From(image,null)},false,scenario);
                while(!replay.Done)replay.Step();
                Saved(station);
                var tray=new Archive(archive.Root).Read(replay.Id);
                var upper=tray.Slots.Single(s=>s.Row==1);
                var defects=upper.Defects.OrderBy(d=>d.Bounds.X).ToArray();
                string normal=tray.Id+"/2/3/1000",combined=tray.Id+"/2/2/500/seam";
                Check(responses.Count==5 && responses[normal].Length==columns.Length && responses[combined].Length==columns.Length &&
                    responses.Where(r=>r.Key!=normal && r.Key!=combined).All(r=>r.Value.Length==0),"DLL 未按預期在兩次送檢回傳刮傷");
                Check(upper.State=="NG" && defects.Length==columns.Length && tray.Slots.Single(s=>s.Row==2).State=="OK" &&
                    tray.Slots.Single(s=>s.Row==2).Defects.Count==0 && tray.Cameras.Single().CompleteFrames==4,"缺陷數或片位歸屬錯誤");
                for(int i=0;i<defects.Length;i++)
                {
                    var defect=defects[i];int x=columns[i]-padding;
                    Check(defect.Kind=="刮傷" && defect.Bounds.X==x && defect.Bounds.Y==1018 && defect.Bounds.W==1+2*padding &&
                        defect.Bounds.H==9 && defect.Frames.SequenceEqual(new[]{3}) && defect.AmbiguousObservations==null,"相鄰刮傷誤併或座標改變");
                    Check(defect.Sources.Count==2 && defect.Sources.Count(s=>s.IsSeamReview)==1,"歷史未保存每個缺陷獨立的兩次觀測");
                    foreach(var observation in defect.Sources)
                    {
                        var key=observation.IsSeamReview?combined:normal;
                        int start=observation.IsSeamReview?500:1000, height=observation.IsSeamReview?1000:500;
                        var actual=responses[key].Single(b=>b.X==x);
                        var box=observation.LocalBounds;
                        Check(observation.JobKey==key && observation.Frame==(observation.IsSeamReview?2:3) &&
                            observation.SendStart==start && observation.Height==height && box.Y==1018-start &&
                            actual.X==box.X && actual.Y==box.Y && actual.W==box.W && actual.H==box.H,"送檢鍵、原圖行或回傳框無法對回 DLL");
                        csv.Add(string.Join(",",scenario,tray.Id,upper.Camera,upper.Row,x,1018,defect.Bounds.W,9,key,start,height,box.X,box.Y));
                    }
                }
                if(defects.Length==2)
                {
                    Check(responses[normal][0].X<responses[normal][1].X && responses[combined][0].X>responses[combined][1].X,"缺少反序回傳");
                    Check(defects[0].Bounds.Touches(defects[1].Bounds)==(padding==1),"缺少相鄰／外框重疊測資");
                }
                Console.WriteLine("PASS SCRATCH "+scenario+" "+tray.Id+" CAM2: frame 3 (500) and frames 2+3 (1000) each returned "+
                    columns.Length+"; final "+defects.Length+", each with both archived sources.");
            }
            File.WriteAllLines(Path.Combine(root,"scratch-sources.csv"),csv);
        }

        static void ScratchHistoryWindow()
        {
            var archive=new Archive(Fixture("ScratchHistory"));
            var window=new MainWindow(new Station(archive),null){ShowInTaskbar=false,ShowActivated=false};
            window.Show();
            try
            {
                Page(window,2);
                foreach(var tray in archive.Search(null))
                {
                    Ui<TextBox>(window,"Query").Text=tray.Id;Press(window,"SearchButton");
                    var card=Ui<TrayView>(window,"HistoricalCard");
                    var grid=(UniformGrid)card.FindName("Cells");
                    Pump(()=>((TextBlock)card.FindName("Number")).Text.StartsWith(tray.Id) &&
                        Ui<ComboBox>(window,"HistoryList").Items.Count==1 && grid.Children.OfType<Button>().Count()==2 &&
                        Ui<TextBlock>(window,"HistoryImageStatus").Text.Contains("指紋已核對"),"依盤號查回原圖");
                    grid.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(Ui<TextBlock>(window,"HistoryDetail").Text.Contains(tray.Id),"選取錯盤");
                    var list=Ui<ListBox>(window,"DefectList");
                    int count=tray.External=="one"?1:2;
                    Pump(()=>list.Items.Count==count && Ui<Button>(window,"LocateSlot").IsEnabled,"缺陷清單和原圖載入");
                    for(int i=0;i<count;i++)
                    {
                        list.SelectedIndex=i;
                        var label=Ui<TextBlock>(window,"DefectSources");
                        var box=tray.Slots.Single(s=>s.Row==1).Defects[i].Bounds;
                        Check(label.IsVisible && label.Text.Contains("原幅送檢 第 3 幅　500 行（原圖行 1000～1499）") &&
                            label.Text.Contains("補判合圖 第 2＋3 幅　1000 行（原圖行 500～1499）") &&
                            label.Text.Contains("回傳框 ("+box.X+", 18,") && label.Text.Contains("回傳框 ("+box.X+", 518,"),"歷史未顯示選取缺陷的兩個送檢來源");
                    }
                }
            }
            finally{window.Close();}
            Console.WriteLine("PASS WPF-SCRATCH: separate station without detector reopened 3 trays by ID; each of 5 defects showed both original and seam submission rows and local boxes.");
        }
    }
}
