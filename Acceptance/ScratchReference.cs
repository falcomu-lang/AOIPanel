using System;
using System.IO;
using System.Linq;
using AoiStation;
using SeamFixture;

namespace Acceptance
{
    partial class Program
    {
        static void ScratchReference()
        {
            var samples=Path.GetFullPath(Path.Combine("samples","DLL刮傷核對"));
            var archive=new Archive(Fixture("scratch-reference-history"));
            var station=new Station(archive,new ReleaseGuardDetector{Scenario="reference"});
            var plan=Plan(2,"頭中尾",PlanFixtures());
            plan.Rows=2;plan.Columns=1;plan.ExpectedProducts=2;plan.SeamReviewLines=120;
            plan.Grid=new GridCalibration{Width=12,Height=2000,Rows=2,Columns=1,
                First=B(0,600,12,455),Last=B(0,1060,12,640)};
            var layout=new Layout{Frames=4,FrameHeight=500,Overlap=0,Cameras=new[]{plan},ProductRules=new ProductRuleSet{Enabled=true}};
            layout.ProductRules.Rules.Add(new DefectRule{Kind="刮傷",Total=2});
            for(int count=0;count<=2;count++)
            {
                string id="S"+count;
                var image=Raster.Load(Path.Combine(samples,"inputs",id+".tif"));
                foreach(bool combined in new[]{false,true})
                {
                    int start=combined?500:1000,height=combined?1000:500;
                    var cut=Raster.Load(Path.Combine(samples,"submissions",id+(combined?"_F2-F3.tif":"_F3.tif")));
                    Check(cut.Width==12 && cut.Height==height && cut.Bytes.SequenceEqual(image.Slice(start,height).Bytes),id+" 裁圖");
                }
                var run=new ReplaySource(station,layout,new[]{ReplayInput.From(image,null)},false,id);
                while(!run.Done)run.Step();
                Saved(station);
                var tray=new Archive(archive.Root).Read(run.Id);
                var cam=tray.Cameras.Single();var first=tray.Slots.Single(s=>s.Row==1);var second=tray.Slots.Single(s=>s.Row==2);
                Check(cam.Id==2 && cam.CompleteFrames==4 && cam.InspectionSchedule.Any(s=>s.SeamTargets!=null) &&
                    cam.InspectionSchedule.All(s=>s.ExpectedAreaReceipts.HasValue && s.CompletedAreaReceipts==s.ExpectedAreaReceipts),id+" 檢測區回報");
                Check(ReplayInput.History(archive,tray).Single().Image.Bytes.SequenceEqual(image.Bytes),id+" 封存 TIFF");
                Check(first.Camera==2 && first.Column==1 && first.State==(count==2?"NG":"OK") && first.Defects.Count==count &&
                    second.Camera==2 && second.Column==1 && second.State=="OK" && second.Defects.Count==0,id+" 片位判定");
                var defects=first.Defects.OrderBy(d=>d.Bounds.X).ToArray();
                for(int i=0;i<defects.Length;i++)
                {
                    var d=defects[i];var b=d.Bounds;
                    Check(b.X==5+2*i && b.Y==1018 && b.W==1 && b.H==9 && d.AmbiguousObservations==null &&
                        d.Sources.Count==2 && d.Sources.Count(s=>s.IsSeamReview)==1,id+" 缺陷去重與定位");
                    foreach(var s in d.Sources)
                        Check(s.Frame==(s.IsSeamReview?2:3) && s.SendStart==(s.IsSeamReview?500:1000) &&
                            s.Height==(s.IsSeamReview?1000:500) && s.LocalBounds.X==b.X && s.LocalBounds.Y+s.SendStart==b.Y,id+" 送檢座標");
                }
                Console.WriteLine("PASS "+id+" "+tray.Id+" CAM2 R1C1 "+count+" "+first.State+"; R2C1 0 OK; TIFF pixel SHA256 "+cam.PixelSha256);
            }
        }
    }
}
