using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using Rectangle=System.Windows.Shapes.Rectangle;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        class FrameFixture : IFrameDetector,IDetectorWorkerFactory
        {
            public IDetector CreateWorker()=>new FrameFixture();
            public string Version {get{return "acceptance-frame-only";}}
            public void ValidateRecipe(int camera,Recipe recipe){}
            public Task<Reply> InspectAsync(Job job,CancellationToken token)
            {
                var grade=new[]{"OK","WARN","REVIEW","NG","OK"}[job.Frame-1];
                var outcome=new FrameOutcome {Grade=grade,Pass=job.Frame==1 || job.Frame==2 || job.Frame==5,
                    Error=job.Frame==5?"fixture error":"",ElapsedMs=12.5,ObjectCount=2};
                if(job.Frame==3)outcome.Defects.Add(new Defect {Kind="fixture mark",Bounds=B(10,3,12,8)});
                return Task.FromResult(new Reply {Key=job.Key,Outcome=outcome});
            }
        }
        static void FrameResults()
        {
            var cfg=new Layout {FrameHeight=1000,Frames=5,Overlap=50,OnlyAbnormal=true};
            var sink=new Sink();
            var s=new Station(new Archive(Fixture("FrameResults")),new FrameFixture(),new StationOptions {Parallelism=3},sink);
            var run=new ReplaySource(s,cfg,SampleInputs(2),false,"逐幅驗證");
            while(!run.Done)run.Step();
            Saved(s);var tray=s.Store.Read(run.Id);
            Check(tray.FrameOnly && tray.Slots.All(slot=>slot.State=="未檢測") && sink.Keys.Count==0,"逐幅結果誤判片位");
            foreach(var camera in tray.Cameras)
            {
                var frames=camera.Inspections.OrderBy(f=>f.Frame).ToArray();
                Check(frames.Select(f=>f.Verdict).SequenceEqual(new[]{"OK","OK","NG","NG","NG"}),"逐幅 Pass／Error");
                Check(frames.All(f=>f.PassGradeConflict==null),"正常組合被記為回傳矛盾");
                Check(frames[1].Outcome.Grade=="WARN" && frames[2].Outcome.Grade=="REVIEW" && frames[4].Outcome.Error=="fixture error","原始回傳遺失");
                var marked=frames[2];
                Check(marked.SendStart+marked.Outcome.Defects.Single().Bounds.Y==1953 && marked.Outcome.ElapsedMs==12.5,"缺陷大圖座標／耗時");
                Check(File.Exists(s.Store.FileFor(run.Id,camera.Image)),"逐幅異常盤原圖未保存");
            }
            System.Console.WriteLine("PASS FRAME: 2 cameras, five grades/pass/error cases, overlap coordinate y=1953, no slot verdict publication, archive round trip.");
        }
        static void FrameHistoryWindow()
        {
            var s=new Station(new Archive(Path.Combine(root,"FrameResults")));
            var w=new MainWindow(s,null) {ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                Page(w,2);
                var viewer=Ui<ImageViewer>(w,"HistoryImage");
                var marks=(Canvas)viewer.FindName("Marks");
                Pump(()=>Ui<ListBox>(w,"HistoryFrames").Items.Count==5 && marks.Children.OfType<Rectangle>().Any(r=>r.Stroke==Brushes.Red),"逐幅歷史紅框");
                Check(Ui<ListBox>(w,"DefectList").Items.Count==1,"逐幅歷史缺陷清單");
                Render(w,"UI-frame-history");
            }finally{w.Close();}
            System.Console.WriteLine("PASS WPF-FRAME: password-free offline history displays five frame results and red defect outline.");
        }
    }
}
