using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static StageValue Measure(Tray t,int camera,Stage stage)=>
            t.Cameras.Single(c=>c.Id==camera).Timing.Stages[(int)stage];
        static void TimingWindow()
        {
            var store=new Archive(Fixture("stage-history"));var dll=new GateDetector();
            var station=new Station(store,dll,new StationOptions{Parallelism=1,TimeoutMs=30000});
            var allowWrite=new ManualResetEventSlim(false);
            int writes=0;
            store.BeforeTiffWrite=cam=>{
                if(Interlocked.Increment(ref writes)==1 && !allowWrite.Wait(15000))
                    throw new TimeoutException("驗收磁碟閘門未釋放");
            };
            var w=new MainWindow(station,Fixture("stage-samples")){ShowInTaskbar=false,ShowActivated=false};
            w.Show();
            try
            {
                var input=SampleInputs(2,500);
                var layout=new Layout{FrameHeight=500,Frames=1,Overlap=0,Rows=1,Columns=2};
                var a=new ReplaySource(station,layout,input,false,"耗時 A");
                var summary=Ui<TextBlock>(w,"MonitorTiming");
                Pump(()=>summary.Text.Contains("收圖") && summary.Text.Contains("進行中"),"觸發後顯示收圖計時");
                Thread.Sleep(125);a.Step();
                Pump(()=>dll.Calls.Count==1 && summary.Text.Contains("等候檢測") &&
                    station.Current.Cameras.Any(c=>c.Timing.Stages[(int)Stage.DetectorCall].Milliseconds>=120),"慢檢測計時");
                var calling=dll.Calls.Values.Single().Job.Camera;int queued=3-calling;
                Pump(()=>Measure(station.Current,queued,Stage.DetectorQueue).Milliseconds>=100,"等待第二支相機實際排隊滿 100 ms");
                Check(Measure(station.Current,queued,Stage.DetectorQueue).Active==1 &&
                    Measure(station.Current,queued,Stage.DetectorQueue).Milliseconds>=100 &&
                    Measure(station.Current,queued,Stage.DetectorCall).Active==0,"等候檢測與呼叫混淆");
                Pump(()=>summary.Text.Contains("檢測排隊 1 幅") && summary.Text.Contains("呼叫 DLL") && summary.Text.Split('\n').Count(l=>l.StartsWith("CAM ") && l.Contains("進行中"))==2,"監控並列兩機");
                Render(w,"UI-stage-detector");
                dll.Drain(station);
                Pump(()=>Volatile.Read(ref writes)==1 && Measure(station.Current,1,Stage.Tiff).Active==1,"TIFF 寫入開始");
                var b=new ReplaySource(station,layout,input,true,"耗時 B");b.Step();
                Pump(()=>Measure(station.Current,1,Stage.WriterQueue).Milliseconds>=125 &&
                    summary.Text.Contains(a.Id) && summary.Text.Contains(b.Id) && summary.Text.Contains("等待寫檔 2 路"),"兩盤同時顯示寫檔瓶頸");
                Check(Measure(station.Current,2,Stage.WriterQueue).Active==1 &&
                    Measure(station.Previous,1,Stage.Tiff).Active==1 && Measure(station.Previous,2,Stage.WriterQueue).Active==1 &&
                    Measure(station.Current,1,Stage.Tiff).Active==0,"寫入與等待歸盤歸機");
                summary.BringIntoView();Render(w,"UI-stage-writer");allowWrite.Set();
                Pump(()=>station.Unsaved.Length==0,"耗時封存");
                var ra=store.Read(a.Id);var rb=store.Read(b.Id);
                Check(Measure(ra,calling,Stage.DetectorCall).Milliseconds>=100 && Measure(ra,queued,Stage.DetectorQueue).Milliseconds>=100 &&
                    Measure(ra,1,Stage.Acquisition).Milliseconds>=100 && Measure(ra,1,Stage.Tiff).Milliseconds>=100 &&
                    Measure(rb,1,Stage.WriterQueue).Milliseconds>=100,"封存遺失慢階段");
                Check(ra.Cameras.All(c=>c.Timing.Stages.All(v=>v.Active==0 && v.Finished==1)) &&
                    rb.Cameras.All(c=>c.Timing.Stages[(int)Stage.DetectorCall].Finished==0 &&
                        c.Timing.Stages[(int)Stage.DetectorQueue].Finished==0),"僅取像或完成狀態錯誤");
                var acquire=ra.Timing.Stages[(int)Stage.Acquisition];
                Check(acquire.Finished==2 && acquire.Active==0 && acquire.Milliseconds>=100 &&
                    acquire.Milliseconds<ra.Cameras.Sum(c=>Measure(ra,c.Id,Stage.Acquisition).Milliseconds)-90 &&
                    rb.Timing.Stages[(int)Stage.DetectorCall].Finished==0,"整盤重疊時間重複加總");
                Page(w,2);Ui<TextBox>(w,"Query").Text=a.Id;Press(w,"SearchButton");
                var historyTiming=Ui<TextBlock>(w,"HistoryTiming");
                Pump(()=>historyTiming.Text.Contains(CameraTiming.Describe(ra.Cameras[0])),"開啟歷史 CAM1 耗時");
                Ui<ComboBox>(w,"HistoryCamera").SelectedIndex=1;
                Pump(()=>historyTiming.Text.Contains(CameraTiming.DescribeTray(ra)) && historyTiming.Text.Contains(CameraTiming.Describe(ra.Cameras[1])),"開啟歷史 CAM2 耗時");
                historyTiming.BringIntoView();Render(w,"UI-stage-history");
                File.WriteAllLines(Path.Combine(root,"timing-observed.txt"),new[]{ra,rb}.SelectMany(t=>new[]{t.External+" "+CameraTiming.DescribeTray(t)}.Concat(t.Cameras.Select(c=>t.External+" "+CameraTiming.Describe(c)))));
                var oldStore=new Archive(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","..","samples","標準樣本比對")));
                Check(oldStore.Search("").First().Cameras.All(c=>CameraTiming.Describe(c).Contains("無分段耗時紀錄")),"舊歷史相容");
                Console.WriteLine("PASS TIMING: controlled detector and TIFF stalls separated from both queues in WPF, two trays/two cameras, five archived stages, capture-only and legacy history, CAM1/CAM2 history detail.");
            }
            finally{allowWrite.Set();w.Close();}
        }
    }
}
