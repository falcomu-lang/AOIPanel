using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        static void SlotAudit()
        {
            string samples=Path.GetFullPath(Path.Combine("samples","DLL刮傷核對"));
            var image=Raster.Load(Path.Combine(samples,"inputs","S2.tif"));
            var archive=new Archive(Fixture("slot-audit-history"));
            var detector=new ReleaseGuardDetector();
            var station=new Station(archive,detector);
            string parameters=Fixture("slot-audit-parameters");
            foreach(string stage in new[]{"頭","中","尾"})File.WriteAllText(Path.Combine(parameters,stage+".json"),"{}");
            var plan=Plan(2,"頭中尾",parameters);
            plan.Rows=2;plan.Columns=1;plan.ExpectedProducts=2;plan.SeamReviewLines=120;
            plan.Grid=new GridCalibration{Width=12,Height=2000,Rows=2,Columns=1,First=B(0,600,12,455),Last=B(0,1060,12,640)};
            var layout=new Layout{Frames=4,FrameHeight=500,Overlap=0,Cameras=new[]{plan},ProductRules=new ProductRuleSet{Enabled=true}};
            layout.ProductRules.Rules.Add(new DefectRule{Kind="刮傷",Total=2});
            var ids=new Dictionary<string,string>();string parent=null;
            foreach(string scenario in new[]{"reference","silent-filter","double-a","misroute","duplicate-reference"})
            {
                detector.Scenario=scenario;
                var run=new ReplaySource(station,layout,new[]{ReplayInput.From(image,null)},false,scenario,parent);
                while(!run.Done)run.Step();Saved(station);ids.Add(scenario,run.Id);
                if(parent==null)parent=run.Id;
            }
            archive.MakeSample(parent,"雙刮傷 S2");
            var w=new MainWindow(new Station(new Archive(archive.Root)),null){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                Page(w,3);Ui<Expander>(w,"StandardPanel").IsExpanded=true;
                var versions=Ui<ComboBox>(w,"VersionA");
                Pump(()=>versions.Items.Count==5,"樣本五個版本");
                w.ChooseFiles=(f,m)=>new[]{Path.Combine(samples,"S2.answers.json")};Press(w,"ImportSlotAnswers");
                Check(Ui<TextBlock>(w,"AnswerStatus").Text.Contains("已儲存"),"答案匯入");
                w.ChooseFiles=(f,m)=>new[]{Path.Combine(samples,"S1.answers.json")};Press(w,"ImportSlotAnswers");
                Check(Ui<TextBlock>(w,"AnswerStatus").Text.Contains("指紋"),"異圖未阻擋");
                foreach(string scenario in new[]{"reference","silent-filter","double-a"})
                {
                    versions.SelectedItem=versions.Items.Cast<HistoryRow>().Single(v=>v.Id==ids[scenario]);Press(w,"CompareSlots");
                    var cells=Ui<ComboBox>(w,"AnswerSlots");var lines=Ui<ListBox>(w,"AnswerFindings");
                    var marks=(Canvas)Ui<ImageViewer>(w,"AnswerImage").FindName("Marks");
                    try {Pump(()=>cells.Items.Count==2 && marks.Children.Count>0,"逐片結果與 TIFF");}
                    catch(TimeoutException ex)
                    {
                        throw new TimeoutException(scenario+" "+Ui<TextBlock>(w,"AnswerStatus").Text+
                            " slots="+cells.Items.Count+" marks="+marks.Children.Count,ex);
                    }
                    var row=(ComparedSlot)cells.SelectedItem;
                    int expected=scenario=="silent-filter"?1:2;bool extra=scenario=="double-a";
                    Check(row.Expected.Defects.Length==2 && row.Actual.Defects.Count==expected &&
                        row.Actual.State==(expected==2?"NG":"OK") && row.Findings.Count(f=>f.Status=="相符")==(scenario=="reference"?2:1) &&
                        row.Findings.Count(f=>f.Status=="多檢" && f.Bounds.X==5)==(extra?1:0) &&
                        row.Findings.Count(f=>f.Status=="漏檢" && f.Label=="B 刮傷" && f.Bounds.X==7 && f.Bounds.Y==1018)==(scenario=="reference"?0:1),"逐條一對一 "+scenario);
                    Console.WriteLine("SLOT-AUDIT "+scenario+" "+ids[scenario]+" "+row+" "+string.Join(" | ",row.Findings));
                    if(extra)
                    {
                        lines.SelectedItem=row.Findings.Single(f=>f.Status=="漏檢");lines.BringIntoView();w.UpdateLayout();
                        Check(marks.Children.OfType<System.Windows.Shapes.Rectangle>().Any(r=>r.Stroke==Brushes.Orange),"漏檢定位框");
                        Render(w,"slot-answers");
                    }
                    cells.SelectedIndex=1;
                    Check(((ComparedSlot)cells.SelectedItem).Findings.Count==0,"相鄰片位多算");
                }
                Page(w,2);
                foreach(string scenario in new[]{"misroute","duplicate-reference"})
                {
                    Ui<TextBox>(w,"Query").Text=ids[scenario];Press(w,"SearchButton");
                    var card=Ui<TrayView>(w,"HistoricalCard");var grid=(UniformGrid)card.FindName("Cells");
                    Pump(()=>((TextBlock)card.FindName("Number")).Text.Contains(ids[scenario]) && grid.Children.OfType<Button>().Count()==2,"歷史逐區盤號");
                    grid.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var panel=Ui<Expander>(w,"AreaPanel");panel.IsExpanded=true;
                    Ui<ComboBox>(w,"AreaFrames").SelectedItem="原幅 4";
                    var rows=Ui<ListBox>(w,"AreaRows").Items.Cast<string>().ToArray();
                    var tray=archive.Read(ids[scenario]);
                    Check(rows.Any(s=>s.Contains("表面　完成")) && rows.All(s=>s.StartsWith("原幅 4")) &&
                        tray.Slots[0].State=="NG" && tray.Slots[1].State=="檢測無效","應檢區與片位狀態");
                    if(scenario=="misroute")
                    {
                        Check(rows.Any(s=>s.Contains("缺少完成回報")) && rows.Any(s=>s.Contains("側面") && s.Contains("未知區名")) &&
                            rows.Any(s=>s.Contains("第 1 行") && s.Contains("非本次要求片位")),"錯片位或未知區未保留");
                        panel.BringIntoView();w.UpdateLayout();Render(w,"slot-area-history");
                    }
                    else Check(rows.Any(s=>s.Contains("重複回報（完成、完成）")),"重複回報明細");
                    Console.WriteLine("AREA-AUDIT "+scenario+" "+tray.Id+" "+string.Join(" | ",rows));
                }
            }finally{w.Close();}
            var restored=new Archive(archive.Root);
            Check(restored.CompareSlotAnswers(parent,ids["double-a"])[0].Findings.Any(s=>s.Status=="漏檢"),"重開已存答案");
            var moved=restored.Read(ids["reference"]);var first=moved.Slots[0];var second=moved.Slots[1];
            second.Defects.Add(first.Defects[1]);first.Defects.RemoveAt(1);
            // Independent synthetic child archive to exercise an upstream misassignment with unchanged TIFF geometry.
            string child=ids["silent-filter"];moved.Id=child;moved.Parent=parent;
            // Use a separate archive, so all evidence from the real detector runs remains immutable.
            var cloned=Fixture("slot-audit-mapping");
            foreach(var folder in Directory.GetDirectories(archive.Root))
                foreach(var file in Directory.GetFiles(folder,"*",SearchOption.AllDirectories).Where(f=>Path.GetFileName(f)!="owner.lock"))
                {
                    string dest=Path.Combine(cloned,file.Substring(archive.Root.Length+1));Directory.CreateDirectory(Path.GetDirectoryName(dest));File.Copy(file,dest);
                }
            var mapping=new Archive(cloned);Json.Save(mapping.FileFor(child,"tray.json"),moved);
            var different=mapping.CompareSlotAnswers(parent,child);
            Check(different.All(row=>row.Findings.Any(f=>f.Status=="歸錯片位" && f.Label.StartsWith("B "))),"錯歸片位");
            Console.WriteLine("PASS SLOT-AUDIT: five detector trays, three one-to-one comparisons, persisted answers, synthetic wrong assignment and per-area WPF history.");
        }
    }
}
