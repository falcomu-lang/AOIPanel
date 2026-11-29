using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AoiStation;
using SeamFixture;

namespace Acceptance
{
    partial class Program
    {
        static void ReleaseGuardCases()
        {
            var archive=new Archive(Fixture("release-guard-history"));
            var detector=new ReleaseGuardDetector();
            var station=new Station(archive,detector);
            var plan=Plan(2,"頭中尾",PlanFixtures());
            plan.Rows=2;plan.Columns=1;plan.ExpectedProducts=2;plan.SeamReviewLines=120;
            plan.Grid=new GridCalibration{Width=12,Height=2000,Rows=2,Columns=1,First=B(0,600,12,455),Last=B(0,1060,12,640)};
            var layout=new Layout{Frames=4,FrameHeight=500,Overlap=0,Cameras=new[]{plan},ProductRules=new ProductRuleSet{Enabled=true}};
            layout.ProductRules.Rules.Add(new DefectRule{Kind="刮傷",Total=2});
            var summary=new List<string>();
            var failures=new List<string>();
            foreach(var scenario in new[]{"missing","different","no-contour","duplicate","incomplete","missing-all","complete","silent-filter"})
            {
                detector.Scenario=scenario;
                var image=SeamImage(7,true);
                var columns=scenario=="different" || scenario=="no-contour" || scenario=="silent-filter"?new[]{5,7}:new[]{5};
                foreach(int x in columns)
                    for(int y=1018;y<1027;y++)image.Bytes[y*image.Stride+x]=211;
                var run=new ReplaySource(station,layout,new[]{ReplayInput.From(image,null)},false,scenario);
                while(!run.Done)run.Step();Saved(station);
                var tray=new Archive(archive.Root).Read(run.Id);
                var first=tray.Slots.Single(s=>s.Row==1);var second=tray.Slots.Single(s=>s.Row==2);
                var camera=tray.Cameras.Single();
                bool missing=scenario=="missing" || scenario=="duplicate" || scenario=="incomplete" || scenario=="missing-all";
                int lost=scenario=="missing-all"?2:missing?1:0;
                Check(camera.RequiredAreas.SequenceEqual(new[]{"表面","邊緣"}) && camera.InspectionSchedule.All(s=>
                    s.ExpectedAreaReceipts.HasValue && s.CompletedAreaReceipts==s.ExpectedAreaReceipts-(s.Frame==4?lost:0)),
                    "封存檢測區清單或回報筆數錯誤");
                Check(tray.Cameras.Single().CompleteFrames==4 && ReplayInput.History(archive,tray).Single().Image.Bytes.SequenceEqual(image.Bytes),"原圖比對");
                Check(first.Defects.Single().Sources.Count==2 && first.Defects[0].Sources.Any(s=>s.Height==1000 && s.IsSeamReview) &&
                    first.Defects[0].Sources.Any(s=>s.Height==500 && !s.IsSeamReview),"兩次來源");
                bool uncertain=scenario=="different" || scenario=="no-contour";
                var original=camera.ContourSubmissions.Single(s=>s.Frame==3 && !s.IsSeamReview);
                var pair=camera.ContourSubmissions.SingleOrDefault(s=>s.IsSeamReview);
                Check(original.Paths.Single().Points.Min(p=>p.X)==5 &&
                    (scenario=="no-contour"?pair==null:pair.Paths.Single().Points.Min(p=>p.X)==(scenario=="different"?7:5)),
                    "重開後兩次送檢的實際輪廓來源錯誤");
                var detail=missing?second:first;
                string reason=scenario=="duplicate"?"邊緣 重複回報":scenario=="incomplete"?"邊緣 未完成":
                    missing?"邊緣 缺少完成回報":uncertain?"跨幅計數待確認":"整枚 1";
                string report=scenario+" "+tray.Id+" CAM 2 第1行 "+first.State+" "+first.Reason+" | 第2行 "+second.State+" "+second.Reason;
                summary.Add(report);Console.WriteLine(report);
                if(first.State!=(uncertain?"檢測無效":"OK") || second.State!=(missing?"檢測無效":"OK") ||
                    detail.Reason?.Contains(reason)!=true){failures.Add(scenario);continue;}
                if(scenario=="missing" || scenario=="different")
                {
                    GuardView(station,tray,detail,false,scenario,reason);
                    GuardView(new Station(new Archive(archive.Root)),tray,detail,true,scenario,reason);
                }
            }
            File.WriteAllLines(Path.Combine(root,"release-guard.txt"),summary);
            Check(failures.Count==0,"誤放行或原因缺失："+string.Join("、",failures));
            Console.WriteLine("PASS RELEASE-GUARD: four incomplete receipt cases, equal boxes with different or absent contours, identical contours and confirmed zero, monitor, reopened history and seven TIFFs.");
            Console.WriteLine("LIMIT SILENT-FILTER: eighth TIFF contains two scratches; a detector with complete receipts that silently omits the second in both calls yields one reported scratch and OK. Real detection sensitivity requires reference samples.");
        }
        static void GuardView(Station station,Tray tray,Slot slot,bool historical,string scenario,string reason)
        {
            var w=new MainWindow(station,null){ShowInTaskbar=false,ShowActivated=false};w.Show();
            try
            {
                Page(w,historical?2:0);
                if(historical){Ui<TextBox>(w,"Query").Text=tray.Id;Press(w,"SearchButton");}
                var card=Ui<TrayView>(w,historical?"HistoricalCard":"CurrentCard");
                var grid=(UniformGrid)card.FindName("Cells");
                Pump(()=>((TextBlock)card.FindName("Number")).Text.Contains(tray.Id) && grid.Children.OfType<Button>().Count()==2,"依盤號載入");
                grid.Children.OfType<Button>().ElementAt(slot.Row-1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var detail=Ui<TextBlock>(w,historical?"HistoryDetail":"Detail");
                Pump(()=>detail.Text.Contains(reason),"查逐片複核原因");
                detail.BringIntoView();w.UpdateLayout();
                Render(w,"guard-"+scenario+(historical?"-history":"-monitor"));
            }
            finally{w.Close();}
        }
    }
}
