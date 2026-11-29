using System;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using AoiStation;
using SeamFixture;

namespace Acceptance
{
    partial class Program
    {
        static void GradeConflictWindow()
        {
            foreach(bool pass in new[]{true,false})
            {
                string label=pass?"true-NG":"false-OK";
                string dir=Fixture(label);
                var station=new Station(new Archive(dir),new GradeConflictDetector(pass));
                var window=new MainWindow(station,null){ShowActivated=false,ShowInTaskbar=false};
                string id;
                string summary;
                window.Show();
                try
                {
                    Page(window,0);
                    var run=new ReplaySource(station,new Layout{OnlyAbnormal=true},SampleInputs(2),false,label);
                    id=run.Id;
                    while(!run.Done)run.Step();
                    Saved(station);
                    var card=Ui<TrayView>(window,"CurrentCard");
                    var field=(TextBlock)card.FindName("Summary");
                    Pump(()=>field.Text.Contains("OK 0　NG 20（待複判 20）"),"監控逐幅數量");
                    summary=field.Text;
                    Render(window,label+"-monitor");
                }
                finally {window.Close();}
                var reopened=new Station(new Archive(dir));
                var saved=reopened.Store.Read(id);
                var history=new MainWindow(reopened,null){ShowActivated=false,ShowInTaskbar=false};
                history.Show();
                try
                {
                    Page(history,2);
                    var list=Ui<ListBox>(history,"HistoryFrames");
                    Pump(()=>list.Items.Count==10,"重開逐幅歷史");
                    var first=saved.Cameras.First().Inspections.OrderBy(f=>f.Frame).First();
                    Check(list.Items.Cast<object>().All(f=>f.ToString().Contains("NG（待複判）") && f.ToString().Contains("DLL 回傳矛盾")),"封存與歷史呈現不符");
                    string detail="DLL 回傳矛盾：Pass="+(pass?"true、Grade=NG":"false、Grade=OK");
                    foreach(var camera in saved.Cameras)
                        Check(camera.Inspections.Select(f=>f.Frame).OrderBy(n=>n).SequenceEqual(Enumerable.Range(1,10)) &&
                            camera.Inspections.All(f=>f.Verdict=="NG" && f.NeedsGradeReview && f.PassGradeConflict==detail && f.Outcome.Pass==pass &&
                                f.Outcome.Grade==(pass?"NG":"OK") && f.Outcome.Error=="" && f.Outcome.ObjectCount==1 &&
                                f.Outcome.ElapsedMs==2.5),"封存的矛盾原因或 DLL 原始資料不符");
                    Check(saved.Cameras.Count==2 && saved.Cameras.All(c=>c.Inspections.Count==10) &&
                        saved.Slots.All(s=>s.State=="未檢測"),"逐幅數量／片位判定");
                    var expected=SampleInputs(2);
                    var replay=ReplayInput.History(reopened.Store,saved);
                    for(int i=0;i<2;i++)
                        Check(replay[i].Image.Bytes.SequenceEqual(expected[i].Image.Bytes),"僅異常盤 TIFF 像素 CAM "+(i+1));
                    var old=Json.Read<FrameInspection>("{\"Frame\":1,\"PassGradeConflict\":\"legacy\",\"Outcome\":{\"Pass\":true,\"Grade\":\"NG\"}}");
                    Check(old.Verdict=="OK" && !old.NeedsGradeReview,"舊盤被回溯改判");
                    string record=label+" tray="+id+Environment.NewLine+summary+Environment.NewLine+first+Environment.NewLine+saved.ImagePolicy+
                        Environment.NewLine+"CAM 1、2 各 10 幅封存原因："+first.PassGradeConflict;
                    Console.WriteLine(record);
                    File.WriteAllText(Path.Combine(root,label+".txt"),record);
                    Render(history,label+"-history");
                }
                finally {history.Close();}
            }
        }
    }
}
