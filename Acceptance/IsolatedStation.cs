using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        // Drive the independently launched Release executable through its real WPF controls.
        sealed class StationControls
        {
            readonly Process app;
            internal StationControls(Process app){this.app=app;}
            internal void Until(Func<bool> condition,string step,int seconds=40)
            {
                var watch=Stopwatch.StartNew();
                while(watch.Elapsed.TotalSeconds<seconds)
                {
                    app.Refresh();
                    if(app.HasExited)throw new Exception(step+" AOI exited "+app.ExitCode);
                    try {if(condition())return;}catch(ElementNotAvailableException){}
                    Thread.Sleep(40);
                }
                throw new TimeoutException(step);
            }
            internal AutomationElement Find(AutomationProperty property,string value)
            {
                if(app.MainWindowHandle==IntPtr.Zero)return null;
                return AutomationElement.FromHandle(app.MainWindowHandle).FindFirst(TreeScope.Descendants,new PropertyCondition(property,value));
            }
            internal AutomationElement Id(string id)=>Find(AutomationElement.AutomationIdProperty,id);
            internal AutomationElement Name(string name)=>Find(AutomationElement.NameProperty,name);
            internal void Select(string name)
            {
                Until(()=>Name(name)?.TryGetCurrentPattern(SelectionItemPattern.Pattern,out _) == true,"select "+name);
                ((SelectionItemPattern)Name(name).GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            }
            internal void Click(string id)
            {
                Until(()=>Id(id)?.Current.IsEnabled==true,"click "+id);
                ((InvokePattern)Id(id).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            }
            internal void Set(string id,string value)=>((ValuePattern)Id(id).GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
            internal void SelectMode()
            {
                Until(()=>{
                    var combo=Id("Mode");
                    if(combo==null || !combo.Current.IsEnabled)return false;
                    var selected=((SelectionPattern)combo.GetCurrentPattern(SelectionPattern.Pattern)).Current.GetSelection();
                    if(selected.Any(s=>s.Current.Name=="生產檢測"))return true;
                    var expand=(ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern);
                    if(expand.Current.ExpandCollapseState==ExpandCollapseState.Collapsed)expand.Expand();
                    var item=combo.FindFirst(TreeScope.Descendants,new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem),
                        new PropertyCondition(AutomationElement.NameProperty,"生產檢測")));
                    if(item==null && combo.TryGetCurrentPattern(ItemContainerPattern.Pattern,out var container))
                        item=((ItemContainerPattern)container).FindItemByProperty(null,AutomationElement.NameProperty,"生產檢測");
                    if(item!=null && item.TryGetCurrentPattern(SelectionItemPattern.Pattern,out var pattern))
                        ((SelectionItemPattern)pattern).Select();
                    return false;
                },"select inspection mode");
            }
        }

        static void IsolatedStation(bool full=false)
        {
            foreach(var fault in new[]{"hang","crash"})IsolatedStation(fault,full);
        }

        static string IsolationSeed(Archive archive,bool full,out string[] hashes,out byte[][] firstPixels)
        {
            var camIds=new[]{1,2,3};
            string parameters=PlanFixtures();
            var layout=new Layout{Frames=40,OnlyAbnormal=false,Cameras=camIds.Select(c=>Plan(c,"全幅",parameters)).ToArray()};
            var source=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","..","samples","三機16384x20000");
            var inputs=camIds.Select(c=>ReplayInput.From(full?Raster.Load(Path.Combine(source,"CAM"+c+".tif")):Lines(120,20000,c),null)).ToArray();
            if(!full)foreach(var input in inputs)
                for(int y=0;y<20000;y++)input.Image.Bytes[y*120]=(byte)((y/500)%2);
            hashes=inputs.Select(i=>Archive.PixelHash(i.Image)).ToArray();
            firstPixels=inputs.Select(i=>Enumerable.Range(0,20000).Select(y=>i.Image.Bytes[y*i.Image.Stride]).ToArray()).ToArray();
            var seedStation=new Station(archive);
            var seed=new ReplaySource(seedStation,layout,inputs,true,"fixture-input");
            while(!seed.Done)seed.Step();
            Wait(()=>seedStation.Unsaved.Length==0 || seedStation.HasSaveFailure,"seed save",90000);
            Check(!seedStation.HasSaveFailure,"seed TIFF");
            return seed.Id;
        }

        static void IsolatedStation(string fault,bool full)
        {
            var dir=Fixture(fault);
            var trace=Directory.CreateDirectory(Path.Combine(dir,"trace")).FullName;
            var archive=new Archive(Path.Combine(dir,"History"));
            Json.Save(Path.Combine(dir,"station.json"),new StationOptions{TimeoutMs=25000});
            var seed=IsolationSeed(archive,full,out var hashes,out var firstPixels);
            if(full){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
            var start=new ProcessStartInfo(Path.Combine(root,"app","AoiStation.exe"),"--station-data \""+dir+"\""){UseShellExecute=false};
            start.EnvironmentVariables["AOI_FIXTURE_FAULT"]=fault;
            start.EnvironmentVariables["AOI_FIXTURE_TRACE"]=trace;
            if(full)start.EnvironmentVariables["AOI_FIXTURE_METRICS"]=trace;
            using(var app=Process.Start(start))
            {
                IsolationMemory memory=null;
                try
                {
                    var ui=new StationControls(app);
                    ui.Until(()=>ui.Id("DllStatus")?.Current.Name.Contains("隔離測試 DLL")==true,"fixture loaded");
                    ui.Select("歷史查閱");
                    ui.Click("ReplayHistoryButton");
                    ui.Until(()=>ui.Id("ReplayTrigger")?.Current.IsEnabled==true,"seed loaded");
                    ui.Select("現場監控");
                    ui.SelectMode();
                    ui.Set("ExternalId","A-"+fault);
                    if(full)
                    {
                        memory=new IsolationMemory(app,trace,dir);
                        OfferAtCadence(ui,dir,fault);
                    }
                    else ui.Click("TriggerButton");
                    string marker=Path.Combine(trace,"injected.txt");
                    ui.Until(()=>File.Exists(marker) && new FileInfo(marker).Length>0,"DLL fault entry CAM2/39");
                    string[] injected=File.ReadAllText(marker).Trim().Split(' ');
                    int victim=int.Parse(injected[0]);
                    string a=injected[1].Split('/')[0];
                    ui.Until(()=>AllLastFramesEntered(trace,a),"A captured frame 40 on all cameras");
                    if(!full){ui.Set("ExternalId","B-"+fault);ui.Click("TriggerButton");}
                    ui.Until(()=>archive.Search("B-"+fault).Any(),"B TIFFs published",65);
                    var second=archive.Search("B-"+fault).Single();
                    if(fault=="hang" && !full)Check(!File.Exists(archive.FileFor(a,"tray.json")) && IsAlive(victim),"B should publish while A inspector still hangs");
                    ui.Until(()=>File.Exists(archive.FileFor(a,"tray.json")),"A published after fault",50);
                    var first=archive.Read(a);
                    var trays=new[]{first,second};
                    if(full)
                    {
                        ui.Until(()=>archive.Search("C-"+fault).Any(),"C TIFFs published",90);
                        trays=new[]{first,second,archive.Search("C-"+fault).Single()};
                        memory.Finish();
                        VerifyCadence(archive,dir,fault,trays);
                        File.WriteAllText(Path.Combine(dir,"pixels.csv"),"tray,camera,frames,source_sha256,decoded_tiff_sha256"+Environment.NewLine);
                    }
                    Check(archive.Search("").Count()==trays.Length+1 && trays.Select(t=>t.Id).Distinct().Count()==trays.Length &&
                        first.External=="A-"+fault && trays.All(t=>t.Parent==seed),"one tray per trigger");
                    var calls=Directory.GetFiles(trace,"*.log").SelectMany(File.ReadAllLines).Select(x=>x.Split(' ')[1]).ToArray();
                    Check(calls.Length==120*trays.Length && calls.Distinct().Count()==calls.Length,"duplicated or missing DLL submissions");
                    var reason=fault=="hang"?"檢測回傳逾時":"檢測工作程序中斷 PID "+victim;
                    foreach(var tray in trays)
                    {
                        Check(tray.Config.Columns==9 && tray.Config.Rows==10 && tray.Slots.Count==90 && tray.Slots.All(s=>s.State=="未檢測"),"frame errors propagated to slots");
                        foreach(var c in tray.Cameras)
                        {
                            var path=archive.FileFor(tray.Id,c.Image);
                            string decoded;
                            if(full)decoded=LargeHash(path,c.Id,1);
                            else
                            {
                                var image=Raster.Load(path);
                                Check(image.Width==120 && image.Height==20000,"fixture TIFF dimensions");
                                decoded=Archive.PixelHash(image);
                            }
                            Check(c.CompleteFrames==40 && c.Inspections.Count==40 && c.InspectionSchedule.Count==40 &&
                                hashes[c.Id-1]==decoded && decoded==c.PixelSha256,"capture, TIFF or history mismatch");
                            if(full)File.AppendAllText(Path.Combine(dir,"pixels.csv"),tray.Id+","+c.Id+","+c.CompleteFrames+","+hashes[c.Id-1]+","+decoded+Environment.NewLine);
                            foreach(var span in c.InspectionSchedule)
                            {
                                var record=c.Inspections.Single(i=>i.Frame==span.Frame);
                                bool hit=tray.Id==a && c.Id==2 && span.Frame==39;
                                if(hit)Check(span.Error.Contains(reason) && record.Outcome.Error.Contains(reason) && record.Verdict=="NG" &&
                                    span.InspectorId!=null && span.InspectorCall>0,"target fault missing");
                                else Check(string.IsNullOrEmpty(span.Error) && string.IsNullOrEmpty(record.Outcome.Error) &&
                                    record.Verdict==(firstPixels[c.Id-1][record.SendStart]==1?"OK":"NG"),"healthy frame affected");
                            }
                        }
                    }
                    ui.Select("歷史查閱");ui.Set("Query",a);ui.Click("SearchButton");
                    var expander=ui.Name("本盤配方快照與相機行紀錄");
                    ((ExpandCollapsePattern)expander.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                    var failed=first.Cameras.Single(c=>c.Id==2).InspectionSchedule.Single(s=>s.Frame==39);
                    ui.Until(()=>((ValuePattern)ui.Id("HistorySnapshot").GetCurrentPattern(ValuePattern.Pattern)).Current.Value.Contains(failed.ToString()),"archived CAM2/39 in WPF history");
                    Json.Save(Path.Combine(dir,"fault.json"),new {tray=a,failed.Camera,failed.Frame,failed.RawStart,failed.RawEnd,
                        failed.InspectorId,failed.InspectorCall,failed.Error,workerPid=victim,observedUtc=failed.FinishedUtc.Value.ToString("o")});
                    Check(!IsAlive(victim),"failed child still alive");
                    var pids=Directory.GetFiles(trace,"*.log").Select(p=>int.Parse(Path.GetFileNameWithoutExtension(p))).ToArray();
                    Check(!pids.Contains(app.Id) && !app.Modules.Cast<ProcessModule>().Any(m=>m.ModuleName=="EnduranceFixture.dll"),"test DLL loaded in station");
                    Check(app.CloseMainWindow() && app.WaitForExit(10000) && app.ExitCode==0,"AOI shutdown");
                    Wait(()=>pids.All(p=>!IsAlive(p)),"orphan child");
                    if(full)VerifyTransfers(trace,dir,calls);
                    Console.WriteLine("PASS ISOLATION {0} AOI PID {1}, child {2}, A={3}, B={4}, fault={5}, worker={6} call={7}; {8} distinct submissions, {9} pixel-exact TIFFs, history by tray, normal exit, zero children.",fault,app.Id,victim,a,second.Id,failed.Error,failed.InspectorId,failed.InspectorCall,calls.Length,trays.Length*3);
                }
                finally
                {
                    try{memory?.Dispose();}
                    finally{if(!app.HasExited){app.Kill();app.WaitForExit();}}
                }
            }
        }
        static bool AllLastFramesEntered(string trace,string tray)
        {
            var rows=Directory.GetFiles(trace,"*.log").Select(path=>{
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
                using(var reader=new StreamReader(stream))return reader.ReadToEnd();
            }).ToArray();
            return Enumerable.Range(1,3).All(c=>rows.Any(r=>r.Contains(tray+"/"+c+"/40/")));
        }
        static bool IsAlive(int pid)
        {
            try {using(var p=Process.GetProcessById(pid))return !p.HasExited;}
            catch(ArgumentException){return false;}
        }
    }
}
