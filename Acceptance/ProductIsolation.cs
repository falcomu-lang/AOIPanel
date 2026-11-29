using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void ProductIsolationHistory()
        {
            foreach(string fault in new[]{"crash","hang","late"})
            {
                var appPath=ProductTestHost(root,fault);
                string dir=Path.Combine(root,fault);
                var archive=new Archive(Path.Combine(dir,"History"));
                var tray=archive.Search(fault+"-0").Single();
                var slot=tray.Slots.Single(s=>s.Camera==2 && s.Row==1);
                var failed=tray.Cameras.Single(c=>c.Id==2).InspectionSchedule.Single(s=>s.SeamTargets!=null);
                using(var app=Process.Start(new ProcessStartInfo(appPath,"--station-data \""+dir+"\""){UseShellExecute=false}))
                {
                    try
                    {
                        var ui=new StationControls(app);
                        ui.Until(()=>ui.Id("DllStatus")?.Current.Name.Contains("TEST/isolated-products")==true,"實際入口載入逐片介接器");
                        ui.Select("歷史查閱");ui.Set("Query",tray.Id);ui.Click("SearchButton");
                        string button=string.Format("第 {0} 列／第 {1} 行　CAM {2}　{3} {4}",slot.Column,slot.Row,slot.Camera,slot.Reason,slot.State);
                        ui.Until(()=>ui.Name(button)!=null,"歷史查閱 CAM 2 無效片位");
                        ((InvokePattern)ui.Name(button).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                        ui.Until(()=>ui.Id("DefectList")?.FindAll(TreeScope.Descendants,
                            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem)).Count==1,"已知刮傷仍在歷史清單");
                        ((ExpandCollapsePattern)ui.Name("本盤配方快照與相機行紀錄").GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                        ui.Until(()=>((ValuePattern)ui.Id("HistorySnapshot").GetCurrentPattern(ValuePattern.Pattern)).Current.Value.Contains(failed.ToString()),"CAM 2 補判原幅號與故障");
                        Check(app.CloseMainWindow() && app.WaitForExit(10000) && app.ExitCode==0,"關閉歷史查閱");
                        Console.WriteLine("PASS PRODUCT-HISTORY "+fault+" "+tray.Id+" CAM2 2+3, selected invalid slot and retained scratch");
                    }
                    finally {if(!app.HasExited){app.Kill();app.WaitForExit();}}
                }
            }
        }

        static string ProductTestHost(string dir,string fault)=>Path.Combine(dir,fault=="late"?"legacy-app":"app","AoiStation.exe");

        // Simulate a delayed managed completion AFTER a genuine child has returned its answer.
        sealed class DelayedProductReply : IDetector,IDetectorWorkerFactory,IDisposable
        {
            readonly IDetector inner;
            internal readonly ManualResetEventSlim Received,Release,Returned;
            internal DelayedProductReply(IDetector inner,DelayedProductReply parent=null)
            {
                this.inner=inner;
                Received=parent?.Received??new ManualResetEventSlim();
                Release=parent?.Release??new ManualResetEventSlim();
                Returned=parent?.Returned??new ManualResetEventSlim();
            }
            public string Version=>inner.Version;
            public IDetector CreateWorker()=>new DelayedProductReply(((IDetectorWorkerFactory)inner).CreateWorker(),this);
            public void ValidateRecipe(int camera,Recipe recipe)=>inner.ValidateRecipe(camera,recipe);
            public async Task<Reply> InspectAsync(Job job,CancellationToken token)
            {
                var result=await inner.InspectAsync(job,token);
                if(job.Camera==2 && job.IsSeamReview && job.Pixels.Bytes[11]==7)
                {
                    Received.Set();
                    if(!Release.Wait(45000))throw new TimeoutException("測試未釋放舊盤回傳");
                    Returned.Set();
                }
                return result;
            }
            public void Dispose()=>(inner as IDisposable)?.Dispose();
        }

        static void ProductIsolation(bool full)
        {
            string fault=Environment.GetEnvironmentVariable("AOI_PRODUCT_TEST_FAULT");
            string trace=Directory.CreateDirectory(Path.Combine(root,"trace")).FullName;
            Environment.SetEnvironmentVariable("AOI_PRODUCT_TEST_TRACE",trace);
            string app=ProductTestHost(Directory.GetParent(root).FullName,fault);
            var adapter=new IsolatedProductDetector(app);
            var delayed=fault=="late"?new DelayedProductReply(adapter):null;
            var store=new Archive(Path.Combine(root,"History"));
            var station=new Station(store,(IDetector)delayed??adapter,new StationOptions{TimeoutMs=full?20000:4500});
            string parameters=PlanFixtures();
            int width=full?16384:12,height=full?20000:2000;
            var plans=Enumerable.Range(1,3).Select(c=>{
                var plan=Plan(c,"頭中尾",parameters);
                plan.Columns=1;plan.Rows=2;plan.ExpectedProducts=2;plan.SeamReviewLines=120;
                plan.Grid=new GridCalibration{Width=width,Height=height,Rows=2,Columns=1,
                    First=B(0,600,width,455),Last=B(0,1060,width,640)};
                return plan;
            }).ToArray();
            var layout=new Layout{Cameras=plans,Frames=height/500,FrameHeight=500,Overlap=0,OnlyAbnormal=false};
            var inputs=plans.Select(c=>{
                var im=new Raster(width,height,PixelFormats.Gray8);
                var sample=SeamImage(7,true);
                // Include camera, line and column in the full-width input, including outside the fixture strip.
                byte[] row=new byte[width];
                for(int x=12;x<width;x++)row[x]=(byte)(x*31+c.Camera);
                for(int y=0;y<height;y++)
                {
                    Buffer.BlockCopy(row,0,im.Bytes,y*width,width);
                    if(y<2000)Buffer.BlockCopy(sample.Bytes,y*12,im.Bytes,y*width,12);
                    im.Bytes[y*width]=(byte)(y+c.Camera);
                    if(width>16){im.Bytes[y*width+12]=(byte)(y>>8);im.Bytes[y*width+13]=(byte)y;}
                }
                return ReplayInput.From(im,null);
            }).ToArray();
            var hashes=new List<string[]>();var ids=new List<string>();
            var offers=new List<object>();Stopwatch clock=null;
            using(var parent=Process.GetCurrentProcess())
            using(var memory=new IsolationMemory(parent,trace,root,"AoiStation"))
            {
                for(int i=0;i<(full?3:2);i++)
                {
                    foreach(var input in inputs)
                    {
                        for(int y=500;y<1500;y++)input.Image.Bytes[y*width+11]=(byte)(i==0?7:23);
                        for(int y=1018;y<1027;y++)
                            for(int x=5;x<=7;x++)input.Image.Bytes[y*width+x]=(byte)(x==5+i?211:0);
                    }
                    hashes.Add(inputs.Select(input=>Archive.PixelHash(input.Image)).ToArray());
                    if(clock==null)clock=Stopwatch.StartNew();
                    if(full)Thread.Sleep((int)Math.Max(0,i*12000-clock.ElapsedMilliseconds));
                    long offer=clock.ElapsedMilliseconds;
                    var run=new ReplaySource(station,layout,inputs,false,fault+"-"+i);
                    long accepted=clock.ElapsedMilliseconds;
                    ids.Add(run.Id);
                    run.Step();
                    long first=clock.ElapsedMilliseconds;
                    var firstUtc=DateTime.UtcNow;
                    offers.Add(new {tray=run.Id,dueMs=full?i*12000:offer,offerMs=offer,acceptedMs=accepted,firstFrameAllMs=first});
                    if(full)Check(Math.Abs(i*12000-offer)<500,"全尺寸觸發偏離節拍 "+offer);
                    if(i==1 && delayed!=null)
                    {
                        Check(store.Read(ids[0]).Slots.Any(s=>s.HasIncompleteDefects()),"舊盤結算後才釋放");
                        var releaseUtc=DateTime.UtcNow;
                        delayed.Release.Set();
                        Wait(()=>delayed.Returned.IsSet,"等待舊盤有效回答回到排程");
                        Json.Save(Path.Combine(root,"late-return.json"),new {oldTray=ids[0],newTray=run.Id,
                            newTrayFirstFrameUtc=firstUtc.ToString("o"),releaseUtc=releaseUtc.ToString("o"),replyObservedUtc=DateTime.UtcNow.ToString("o"),
                            oldResultFinalBeforeRelease=true});
                    }
                    while(!run.Done)run.Step();
                    if(i==0)
                    {
                        Wait(()=>File.Exists(Path.Combine(trace,"injected.txt")),"故障未注入",30000);
                        if(delayed!=null)
                        {
                            Wait(()=>delayed.Received.IsSet,"未收到可辨識原盤的有效回答");
                            Wait(()=>!station.Unsaved.Contains(run.Id),"等待舊盤逾時結算",30000);
                        }
                    }
                }
                Wait(()=>station.Unsaved.Length==0 || station.HasSaveFailure,"封存逾時",90000);
                Check(!station.HasSaveFailure,station.LastEvent);
                memory.Finish();
            }
            Json.Save(Path.Combine(root,"trigger.json"),offers);
            var archive=new Archive(store.Root);
            var records=new List<object>();
            Check(archive.Search("").Count()==ids.Count,"觸發與盤數不符");
            var failed=archive.Read(ids[0]).Cameras.Single(c=>c.Id==2).InspectionSchedule.Single(s=>s.SeamTargets!=null);
            string why=fault=="crash"?"檢測工作程序中斷":"檢測回傳逾時";
            Check(failed.Error?.Contains(why)==true && failed.Frame==2 && failed.RawStart==500 && failed.RawEnd==1500,"故障範圍 "+failed);
            if(fault=="hang")Check(archive.Read(ids[1]).Cameras.All(c=>c.InspectionSchedule.Single(s=>s.Frame==1 && s.SeamTargets==null).FinishedUtc<failed.FinishedUtc),"舊盤逾時前，新盤未執行");
            for(int i=0;i<ids.Count;i++)
            {
                var tray=archive.Read(ids[i]);
                foreach(var cam in tray.Cameras)
                {
                    bool hit=i==0 && cam.Id==2;
                    var upper=tray.Slots.Single(s=>s.Camera==cam.Id && s.Row==1);
                    var lower=tray.Slots.Single(s=>s.Camera==cam.Id && s.Row==2);
                    var defect=upper.Defects.Single();
                    Check(upper.State==(hit?"檢測無效":"NG") && lower.State==(hit?"檢測無效":"OK") &&
                        lower.Defects.Count==0 && defect.Bounds.X==5+i && defect.Bounds.Y==1018 &&
                        defect.Bounds.W==1 && defect.Bounds.H==9 && defect.Sources.Count==(hit?1:2),"片位、原圖座標或來源錯誤 "+tray.Id+" CAM "+cam.Id+" "+upper.Reason);
                    Check(defect.Sources.Single(s=>!s.IsSeamReview).JobKey==tray.Id+"/"+cam.Id+"/3/1000","原幅來源鍵");
                    Check(!hit || (upper.Reason.Contains(why) && upper.Reason.Contains("ERROR 待複核") &&
                        lower.Reason.Contains(why) && !ProductCounts.SuspectMissing(tray,upper)),"故障被當成缺片或缺少原因");
                    Check(cam.CompleteFrames==layout.Frames && cam.InspectionSchedule.Count==layout.Frames+1 &&
                        cam.InspectionSchedule.Count(s=>s.Error!=null)==(hit?1:0),"有幅遺失或健康幅誤判");
                    var image=Raster.Load(archive.FileFor(tray.Id,cam.Image));
                    string pixels=Archive.PixelHash(image);
                    Check(image.Width==width && image.Height==height && pixels==hashes[i][cam.Id-1] && cam.PixelSha256==pixels,"TIFF 像素錯誤");
                    records.Add(new {tray=tray.Id,camera=cam.Id,frames=cam.CompleteFrames,upper=upper.State,
                        lower=lower.State,upper.Reason,defect.Bounds,defect.Sources,sourceHash=hashes[i][cam.Id-1],decodedHash=pixels});
                }
            }
            Json.Save(Path.Combine(root,"results.json"),new {width,height,fault,failed,records});
            long peak=File.ReadLines(Path.Combine(root,"memory.csv")).Skip(1).Max(s=>long.Parse(s.Split(',')[4]));
            Console.WriteLine("PASS PRODUCT-ISOLATION {0} {1}x{2}, {3} trays, {4} pixel-exact TIFFs, sampled group peak {5:F1} MiB",fault,width,height,ids.Count,ids.Count*3,peak/1048576.0);
        }
    }
}
