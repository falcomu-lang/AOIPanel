using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AoiStation;
using SeamFixture;

namespace Acceptance
{
    partial class Program
    {
        static void OwnershipReviewCase()
        {
            var store=new Archive(Fixture("OwnershipHistory"));
            var station=new Station(store,new MarkerDetector{UseRegistrationMarkers=true});
            var layout=IssueLayout(PlanFixtures(),1,0);
            var inputs=Enumerable.Range(1,2).Select(cam=>{
                var image=IssueImage(500);
                foreach(int x in new[]{10,50,90})image.Bytes[120*image.Stride+x]=(byte)(cam==1 && x==50?211:216);
                if(cam==1)foreach(int x in new[]{38,40})image.Bytes[150*image.Stride+x]=211;
                return ReplayInput.From(image,null);
            }).ToArray();
            var run=new ReplaySource(station,layout,inputs,false,"相鄰待複核紅框");
            while(!run.Done)run.Step();Saved(station);
            var t=store.Read(run.Id);
            Check(t.Slots.OrderBy(s=>s.Column).Select(s=>s.State).SequenceEqual(new[]{"OK","NG","OK","OK","OK","OK"}) &&
                t.Slots.Sum(s=>s.Defects.Count)==1 && t.Cameras[0].Unassigned.Select(o=>o.Bounds.X).SequenceEqual(new[]{38,40}),
                "機判基準與相鄰框");
            var originals=new[]{"tray.json","CAM1.tif","CAM2.tif"}.ToDictionary(n=>n,n=>File.ReadAllBytes(store.FileFor(t.Id,n)));
            var people=new[]{"測試甲","測試乙"};var notes=new[]{"靠左刮傷，已比對外形","兩格間特徵不足"};
            // Verify the review window's actual rendered red rectangles against the camera TIFF.
            var monitor=new MainWindow(station,Fixture("ownership-settings"));
            monitor.Show();
            try
            {
                var card=Ui<TrayView>(monitor,"CurrentCard");
                Pump(()=>((Button)card.FindName("OwnershipReview")).IsVisible,"監控兩筆紅框");
                DriveModal<OwnershipReviewWindow>(()=>ClickControl(card,"OwnershipReview"),d=>CheckRegistrationMarks(d,t));
            }
            finally{monitor.Close();}
            for(int pass=0;pass<2;pass++)
            {
                bool write=pass==0;
                using(var app=Process.Start(new ProcessStartInfo(typeof(App).Assembly.Location,"--history \""+store.Root+"\""){UseShellExecute=false}))
                {
                    try
                    {
                        var ui=new StationControls(app);
                        ui.Select("歷史查閱");ui.Set("Query",t.Id);ui.Click("SearchButton");
                        ui.Until(()=>ui.Name("查看歸屬待複核紅框（2 筆觀測）")!=null,"查詢盤號 "+t.Id);
                        var open=ui.Name("查看歸屬待複核紅框（2 筆觀測）");
                        ((InvokePattern)open.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                        AutomationElement dialog=null;
                        var dialogTitle=new PropertyCondition(AutomationElement.NameProperty,"歸屬待複核 · "+t.Id);
                        ui.Until(()=>{
                            dialog=AutomationElement.RootElement.FindFirst(TreeScope.Children,new AndCondition(dialogTitle,
                                new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id)))??
                                AutomationElement.FromHandle(app.MainWindowHandle).FindFirst(TreeScope.Descendants,dialogTitle);
                            return dialog!=null;
                        },"開啟指定盤號紅框");
                        Func<string,AutomationElement> control=id=>dialog.FindFirst(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.AutomationIdProperty,id));
                        foreach(int i in new[]{0,1})
                        {
                            var obs=t.Cameras[0].Unassigned[i];
                            SelectReviewItem(control("Observations"),i);
                            ui.Until(()=>control("Origin").Current.Name.Contains("("+obs.Bounds.X+", 150)") &&
                                control("Decision").Current.IsEnabled,"載入獨立原圖紅框 "+i);
                            if(write)
                            {
                                SelectReviewItem(control("Decision"),i);
                                if(i==0)SelectReviewItem(control("TargetSlot"),0);
                                ((ValuePattern)control("Reviewer").GetCurrentPattern(ValuePattern.Pattern)).SetValue(people[i]);
                                ((ValuePattern)control("Note").GetCurrentPattern(ValuePattern.Pattern)).SetValue(notes[i]);
                                ((InvokePattern)control("SaveConclusion").GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                                ui.Until(()=>control("SavedConclusion").Current.Name.Contains(people[i]),"儲存人員與結論");
                            }
                            var mark=store.Reviews(t.Id).Latest().Single(m=>m.Key==Archive.OwnershipKey(1,i));
                            string shown=control("SavedConclusion").Current.Name;
                            Check(shown.Contains(people[i]) && shown.Contains(notes[i]) && DateTimeOffset.TryParse(mark.At,out _) &&
                                shown.Contains(mark.At) && mark.Reviewer==people[i] && mark.Note==notes[i] &&
                                mark.Bounds.X==obs.Bounds.X && mark.Bounds.Y==150 && mark.Camera==1 &&
                                (i==0?mark.AssignedColumn==1 && mark.AssignedRow==1 && shown.Contains("整盤第 1 列、第 1 行"):
                                !mark.AssignedRow.HasValue && !mark.AssignedColumn.HasValue && shown.Contains("無法確認")),
                                "歷史獨立紅框明細 "+shown);
                            Console.WriteLine("PASS OWNERSHIP {0} pid={1} {2} CAM1 F1 X={3} Y=150 {4} {5} {6} {7}",
                                write?"write":"reopen",app.Id,t.Id,mark.Bounds.X,mark.Conclusion,mark.Reviewer,mark.At,mark.Note);
                        }
                        ((WindowPattern)dialog.GetCurrentPattern(WindowPattern.Pattern)).Close();
                        ui.Until(()=>ui.Id("SearchButton")?.Current.IsEnabled==true,"返回歷史");
                        Check(app.CloseMainWindow() && app.WaitForExit(12000) && app.ExitCode==0,"關閉獨立 AOI");
                    }
                    finally{if(!app.HasExited){app.Kill();app.WaitForExit(5000);}}
                }
            }
            Check(store.Reviews(t.Id).Changes.Count==2 && originals.All(p=>p.Value.SequenceEqual(File.ReadAllBytes(store.FileFor(t.Id,p.Key)))),
                "機器判定、封存像素或人工結論異動");
            Console.WriteLine("PASS OWNERSHIP IMMUTABLE: both original red boxes rendered, tray.json and both TIFF files byte-exact; six original grades, one machine defect, two camera-level observations and two human conclusions.");
        }

        static void SelectReviewItem(AutomationElement combo,int index)
        {
            var expand=(ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern);
            if(expand.Current.ExpandCollapseState==ExpandCollapseState.Collapsed)expand.Expand();
            var items=combo.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem));
            Check(items.Count>index,"複核選項未載入 "+combo.Current.AutomationId+" "+index);
            ((SelectionItemPattern)items[index].GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            if(expand.Current.ExpandCollapseState==ExpandCollapseState.Expanded)expand.Collapse();
        }
    }
}
