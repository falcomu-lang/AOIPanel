using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void VisionAutoStartup()
        {
            var archive=new Archive(Path.Combine(root,"history"));
            var record=archive.Search("A").Single();
            foreach(var folder in new[]{"offline","staged","app"})
            {
                string exe=Path.Combine(root,folder,"AoiStation.exe");
                var start=new ProcessStartInfo(exe,"--station-data \""+Path.Combine(root,"ui-"+folder)+
                    "\" --history \""+Path.Combine(root,"history")+"\""){UseShellExecute=false};
                start.EnvironmentVariables.Remove("VISIONAUTO_PASSWORD");
                using(var app=Process.Start(start))
                {
                    try
                    {
                        var ui=new StationControls(app);
                        string label=folder=="app"?"TEST/VisionAuto-contract":folder=="offline"?"缺少 DetectorAdapter":"尚待接入範本啟動驗證";
                        ui.Until(()=>ui.Id("DllStatus")?.Current.Name.Contains(label)==true,"無密碼啟動 "+folder);
                        ui.Select("歷史查閱");ui.Set("Query",record.Id);ui.Click("SearchButton");
                        ui.Until(()=>ui.Id("HistoryFrames")?.FindAll(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem)).Count==2,"兩筆逐幅歷史 "+folder);
                        if(folder=="app")
                        {
                            ui.Click("ReplayHistoryButton");
                            ui.Until(()=>ui.Id("ReplayTrigger")?.Current.IsEnabled==true,"回放原盤");
                            ui.Select("現場監控");ui.SelectMode();ui.Set("ExternalId","WPF-CONTRACT");
                            ui.Click("TriggerButton");
                            ui.Until(()=>archive.Search("WPF-CONTRACT").Count()==1,"監控觸發與封存");
                            var replay=archive.Search("WPF-CONTRACT").Single();
                            var frames=replay.Cameras.Single().Inspections.OrderBy(f=>f.Frame).ToArray();
                            Check(replay.Parent==record.Id && frames.Length==2 && frames[0].Verdict=="OK" && frames[1].Verdict=="NG" &&
                                frames[1].Outcome.Defects.Single().Bounds.Y+frames[1].SendStart==453,"監控送檢與重開歷史不符");
                            Console.WriteLine("PASS WPF VisionAuto monitor trigger "+replay.Id+", first frame OK, second NG at TIFF y=453");
                        }
                        Check(app.CloseMainWindow() && app.WaitForExit(10000) && app.ExitCode==0,"關閉 "+folder);
                        Console.WriteLine("PASS WPF VisionAuto "+folder+" opened without password; queried both frames "+record.Id);
                    }
                    finally {if(!app.HasExited){app.Kill();app.WaitForExit();}}
                }
            }
        }
        static void VisionAutoContract()
        {
            string path=Path.Combine(root,"app","AoiStation.exe");
            var adapter=IsolatedProductDetector.Probe(path);
            try
            {
                Check(adapter is IFrameDetector && adapter.Version=="TEST/VisionAuto-contract","隔離逐幅工廠");
                var dir=Fixture("外部配方與樣板");
                var plan=Plan(1,"全幅",dir);
                Json.Save(plan.Full,"基準.bin");
                File.WriteAllBytes(Path.Combine(dir,"基準.bin"),new byte[]{8});
                var recipe=plan.Snapshot();
                adapter.ValidateRecipe(1,recipe);
                var bad=Plan(1,"全幅",Fixture("故障配方"));
                Json.Save(bad.Full,"找不到.bin");
                try {adapter.ValidateRecipe(1,bad.Snapshot());throw new Exception("換配方漏擋");}
                catch(InvalidDataException e){Check(e.Message.Contains("CAM 1") && e.Message.Contains("找不到.bin"),e.Message);}
                var archive=new Archive(Fixture("history"));
                var station=new Station(archive,adapter,new StationOptions{PerCameraParallelism=1,Parallelism=1});
                var layout=new Layout{Frames=2,FrameHeight=500,Overlap=50,Cameras=new[]{bad},OnlyAbnormal=true};
                var image=new Raster(120,1000,PixelFormats.Gray8);
                image.Bytes[450*image.Stride]=1;
                var inputs=new[]{ReplayInput.From(image,null)};
                try {new ReplaySource(station,layout,inputs,false,"B");throw new Exception("建構配方漏擋");}
                catch(InvalidDataException e){Check(e.Message.Contains("找不到.bin") && station.Current==null,"預檢失敗仍開盤");}
                layout.Cameras=new[]{plan};
                var run=new ReplaySource(station,layout,inputs,false,"A");
                while(!run.Done)run.Step();Saved(station);
                var saved=new Archive(archive.Root).Read(run.Id);
                var frames=saved.Cameras.Single().Inspections.OrderBy(f=>f.Frame).ToArray();
                var mark=frames[1].Outcome.Defects.Single().Bounds;
                Check(frames[0].Verdict=="OK" && frames[1].Verdict=="NG" && frames[1].SendStart==450 &&
                    mark.X==4 && mark.Y+450==453 && mark.W==3 && mark.H==4 && saved.Slots.All(s=>s.State=="未檢測"),"逐幅判定及 TIFF 框");
                var original=Json.Read<Dictionary<string,object>>(frames[1].Outcome.AoiResultJson);
                var contours=saved.Cameras.Single().ContourSubmissions.Single(s=>s.Frame==2);
                var tip=contours.Paths.Single(p=>p.DefectIndex==0).Points.First();
                Check(contours.Error==null && contours.Paths.Count==2 && tip.X==4.25 && tip.Y+contours.SendStart==453.5 &&
                    contours.Paths.Any(p=>p.DefectIndex==null),"缺陷及產品輪廓未對回原 TIFF");
                Check((int)original["Calls"]==2 && (int)original["Loads"]==1 && frames[1].Outcome.AoiResultJson.Contains("\"BodyX\":null"),"實例或未知本體座標");
                var worker=((IDetectorWorkerFactory)adapter).CreateWorker();
                using((IDisposable)worker)
                {
                    foreach(int h in new[]{500,550,1000,1050,2000})
                    {
                        var pixels=new Raster(120,h,PixelFormats.Bgr24);
                        var job=new Job{TrayId=run.Id,Camera=1,Frame=1,Pixels=pixels,Recipe=recipe,SendStart=17};
                        pixels.Bytes[0]=2;
                        var error=worker.InspectAsync(job,CancellationToken.None).GetAwaiter().GetResult().Outcome;
                        var detail=Json.Read<Dictionary<string,object>>(error.AoiResultJson);
                        Check(FrameInspection.From(job,error,null).Verdict=="NG" && error.Error.Contains("LocateFailed") &&
                            (int)detail["Height"]==h && (int)detail["Channels"]==3 && (int)detail["SendStart"]==17,"高度、BGR 或異常回傳");
                        pixels.Bytes[0]=4;
                        var unknown=worker.InspectAsync(job,CancellationToken.None).GetAwaiter().GetResult().Outcome;
                        Check(unknown.Defects.Count==0 && FrameInspection.From(job,unknown,null).Verdict=="NG","未知座標當成零");
                        if(h!=2000)continue;
                        pixels.Bytes[0]=3;
                        try {worker.InspectAsync(job,CancellationToken.None).GetAwaiter().GetResult();throw new Exception("錯誤行號被接受");}
                        catch(InvalidDataException e){Check(e.Message.Contains("SendStart"),e.Message);}
                    }
                }
                Console.WriteLine("PASS VisionAuto contract: two recipe preflight failures blocked, new valid tray "+run.Id+
                    "; OK/NG, TIFF (4,453,3,4), same Inspector, five heights, gray/BGR, nulls, errors and mismatched origins.");
            }
            finally {((IDisposable)adapter)?.Dispose();}
        }
    }
}
