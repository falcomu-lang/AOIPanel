using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static string Receipt(string stage)=>Path.Combine(root,"interrupt-"+stage+".txt");
        static void HaltWriter(string id,string stage)
        {
            var receipt=Receipt(stage);
            File.WriteAllText(receipt+".part",id);
            File.Move(receipt+".part",receipt);
            Thread.Sleep(60000);
            throw new TimeoutException("驗收父程序未於檢查點終止寫入程序");
        }
        static void WriterChild(string stage,Action<string,string> checkpoint=null)
        {
            bool injectPartialRecord=checkpoint==null;
            checkpoint=checkpoint??HaltWriter;
            var store=new Archive(Fixture("interruption-history"));var station=new Station(store);
            var group=SampleInputs(2,500);var cfg=new Layout{FrameHeight=250,Frames=2,Overlap=0,Rows=1,Columns=2};
            string id=station.Trigger(cfg,group.Select(i=>i.Settings).ToArray(),true,stage);
            if(stage=="receiving")
            {
                station.ReceiveRows(id,1,0,group[0].Image,0,40);
                station.ReceiveRows(id,1,65,group[0].Image,65,10);
                if(injectPartialRecord)
                    using(var tail=new FileStream(store.FileFor(id,"CAM1.rows"),FileMode.Append,FileAccess.Write,FileShare.Read))
                    {tail.Write(new byte[7],0,7);tail.Flush(true);}
                checkpoint(id,stage);return;
            }
            if(stage=="cam1")store.BeforeTiffWrite=cam=>{if(cam==2)checkpoint(id,stage);};
            else if(stage=="tiffs")store.BeforePrepare=()=>checkpoint(id,stage);
            else if(stage=="prepared")store.BeforePublish=()=>checkpoint(id,stage);
            else throw new ArgumentException(stage);
            foreach(var c in new[]{1,2})station.Receive(id,c,0,group[c-1].Image);
            station.Seal(id);
            while(station.Unsaved.Length!=0 && !station.HasSaveFailure)Thread.Sleep(100);
            throw new InvalidOperationException("未停在指定寫入點："+station.LastEvent);
        }
        static ProcessStartInfo TestProcess(string option)=>new ProcessStartInfo{
            FileName=typeof(Program).Assembly.Location,Arguments="\""+root+"\" "+option,
            UseShellExecute=false,CreateNoWindow=true};
        static void RetryInterruptedStep()
        {
            var store=new Archive(Fixture("retry-rows"));var station=new Station(store);
            var inputs=SampleInputs(2,500);
            var layout=new Layout{Frames=1,FrameHeight=500,Overlap=0,Rows=1,Columns=2};
            var replay=new ReplaySource(station,layout,inputs,true,"逐機重試");
            string obstacle=store.FileFor(replay.Id,"CAM2.rows");Directory.CreateDirectory(obstacle);
            bool failed=false;
            try{replay.Step();}catch(UnauthorizedAccessException){failed=true;}
            Check(failed && replay.NextFrame==0 && station.ReceivedThrough(replay.Id,1)==500 &&
                station.ReceivedThrough(replay.Id,2)==0,"行紀錄失敗時的逐機游標");
            Directory.Delete(obstacle);replay.Step();Saved(station);
            var saved=ReplayInput.History(store,store.Read(replay.Id));
            for(int i=0;i<2;i++)Check(saved[i].Image.Bytes.SequenceEqual(inputs[i].Image.Bytes) &&
                saved[i].Spans.Count==1,"重試後有重複或遺失行");
            Console.WriteLine("PASS ROW RETRY: CAM2 journal write blocked, same replay step resumed without duplicating CAM1; both TIFFs byte-matched.");
        }
        static void TriggerDuringRowWrite()
        {
            var store=new Archive(Fixture("overlapping-row-write"));var station=new Station(store);
            var source=SampleInputs(1,500)[0];
            var cfg=new Layout{FrameHeight=250,Frames=2,Overlap=0,Rows=1,Columns=1};
            var camera=new[]{source.Settings};
            string first=station.Trigger(cfg,camera,true,"A");
            using(var held=new ManualResetEventSlim(false))
            using(var release=new ManualResetEventSlim(false))
            using(var requesting=new ManualResetEventSlim(false))
            {
                store.BeforeRowFlush=c=>{held.Set();if(!release.Wait(6000))throw new TimeoutException("行紀錄閘門");};
                var rows=System.Threading.Tasks.Task.Run(()=>station.ReceiveRows(first,1,0,source.Image,0,250));
                string second;
                try
                {
                    Check(held.Wait(3000),"未進入第一盤寫入");
                    var next=System.Threading.Tasks.Task.Run(()=>{requesting.Set();return station.Trigger(cfg,camera,true,"B");});
                    Check(requesting.Wait(2000) && !next.Wait(100) && station.ReceivedThrough(first,1)==0,"共用觸發超前未落盤影像");
                    release.Set();rows.GetAwaiter().GetResult();second=next.GetAwaiter().GetResult();
                }
                finally{release.Set();rows.GetAwaiter().GetResult();store.BeforeRowFlush=null;}
                station.Receive(second,1,0,source.Image);station.Seal(second);Saved(station);
            }
            var tray=store.Read(first);var cam=tray.Cameras.Single();
            var restored=Raster.Load(store.FileFor(first,cam.Image));int valid=250*restored.Stride;
            Check(cam.Spans.First().Count==250 && cam.Spans.First().Issue==null &&
                cam.Spans.Last().Start==250 && cam.Spans.Last().Issue!=null &&
                restored.Bytes.Take(valid).SequenceEqual(source.Image.Bytes.Take(valid)) && restored.Bytes.Skip(valid).All(b=>b==0),
                "提前切盤漏掉或錯配正在落盤的行");
            Console.WriteLine("PASS ROW ORDER: new trigger waited for pending journal flush; 250 committed rows retained on A, remaining gap preserved.");
        }
        static void CrashCases()
        {
            var store=new Archive(Fixture("interruption-history"));
            foreach(string stage in new[]{"receiving","cam1","tiffs","prepared"})
            using(var worker=Process.Start(TestProcess("--writer="+stage)))
            {
                try
                {
                    Wait(()=>worker.HasExited || File.Exists(Receipt(stage)),"等待寫入檢查點 "+stage,25000);
                    Check(!worker.HasExited && store.Interrupted(stage,null).Count==0,"誤列其他程序仍工作的盤");
                }
                finally{if(!worker.HasExited)worker.Kill();Check(worker.WaitForExit(8000),"寫入程序未停止");}
            }
            using(var verifier=Process.Start(TestProcess("--reopen")))
                Check(verifier.WaitForExit(40000) && verifier.ExitCode==0,"全新程序中斷對帳失敗");
            Console.WriteLine("PASS CRASH: four separate writer processes killed during receipt, after CAM1 TIFF, after all TIFFs and after preparation before publication; fresh process reconciled all 4 IDs and byte-verified exports.");
        }
        static void RestartAudit()
        {
            var store=new Archive(Fixture("interruption-history"));var rows=store.Interrupted("",null);
            Check(rows.Count==4 && !store.Search("").Any(),"中斷盤遺失或誤報完成");
            foreach(var stage in new[]{"receiving","cam1","tiffs","prepared"})
            {
                string id=File.ReadAllText(Receipt(stage));
                Check(rows.Single(r=>r.External==stage).Id==id && store.Interrupted(id,null).Count==1,"重啟流水號或條碼查詢");
                AuditRecoveredPixels(store,id,stage);
                if(stage=="prepared")
                {
                    string file=store.FileFor(id,"CAM2.tif");byte[] original=File.ReadAllBytes(file);
                    try{File.AppendAllText(file,"tamper");Check(!store.Recover(id).Ready,"損壞 TIFF 開放發布");
                        bool blocked=false;try{store.FinishRecovered(id);}catch(InvalidDataException){blocked=true;}Check(blocked,"損壞 TIFF 被發布");}
                    finally{File.WriteAllBytes(file,original);}
                }
            }
        }
        static void AuditRecoveredPixels(Archive store,string id,string stage,bool injectedPartialRecord=true)
        {
                var inputs=SampleInputs(2,500);
                var report=store.Recover(id,true);
                File.WriteAllText(Path.Combine(root,"audit-"+stage+".txt"),report.Describe());
                var a=report.Cameras.Single(c=>c.Camera==1);var b=report.Cameras.Single(c=>c.Camera==2);
                Check(a.TiffVerified==(stage!="receiving") && b.TiffVerified==(stage=="prepared" || stage=="tiffs") && report.Ready==(stage=="prepared"),"TIFF 與發布狀態 "+stage);
                Check(a.Valid.Sum(v=>v.Count)==(stage=="receiving"?50:500) && b.Valid.Sum(v=>v.Count)==(stage=="receiving"?0:500),"可恢復行 "+stage);
                if(stage=="receiving")Check(a.Valid.Count==2 && a.Valid[0].Start==0 && a.Valid[0].Count==40 &&
                    a.Valid[1].Start==65 && a.Valid[1].Count==10 && (!injectedPartialRecord || a.Error.Contains("未寫完")),"斷續行座標");
                var path=report.ExportPath;
                foreach(var c in report.Cameras)
                {
                    string file=Path.Combine(path,"CAM"+c.Camera+".tif");
                    if(c.Valid.Count==0){Check(!File.Exists(file),"無證據相機產生影像");continue;}
                    bool quarantined=false;
                    try{ReplayInput.Files(new[]{file},new string[]{null});}catch(InvalidDataException){quarantined=true;}
                    Check(quarantined,"還原的 TIFF 被當成一般原圖");
                    var expected=inputs[c.Camera-1].Image;var recovered=Raster.Load(file);
                    Check(recovered.Width==expected.Width && recovered.Height==expected.Height && recovered.Stride==expected.Stride,"復原影像尺寸 "+stage);
                    for(int y=0;y<500;y++)
                    {
                        bool valid=c.Valid.Any(v=>y>=v.Start && y<v.Start+v.Count);
                        for(int x=0;x<expected.Stride;x++)
                            Check(recovered.Bytes[y*expected.Stride+x]==(valid?expected.Bytes[y*expected.Stride+x]:0),"復原像素錯位");
                    }
                }
        }
        static void OriginAndRecoveryWindow()
        {
            var store=new Archive(Fixture("interruption-history"));var detector=new GateDetector();
            var s=new Station(store,detector);var w=new MainWindow(s,Fixture("origin-ui")){ShowInTaskbar=false,ShowActivated=false};
            w.Show();
            try
            {
                var missing=Fixture("raw-A");var other=Fixture("raw-B");
                string a=Path.Combine(missing,"CAM1.tif"),b=Path.Combine(other,"CAM2.tif");
                File.Copy(Path.Combine(root,"samples","CAM1.tif"),a);File.Copy(Path.Combine(root,"samples","CAM2.tif"),b);
                var reason=Ui<TextBlock>(w,"NextReady");var trigger=Ui<Button>(w,"TriggerButton");
                Action<string[]> load=paths=>{w.ChooseFiles=(f,m)=>paths;Press(w,"ImagesButton");};
                Action<string> blocked=why=>{
                    Pump(()=>!trigger.IsEnabled && !Ui<Button>(w,"ReplayTrigger").IsEnabled && reason.Text.Contains(why),"輸入提示 "+why);
                    var before=s.Current;trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,trigger));
                    Check(s.Current==before && detector.Calls.Count==0,"繞過送檢阻擋 "+why);
                    File.AppendAllText(Path.Combine(root,"origin-gates.txt"),reason.Text+"\n");
                };
                Ui<ComboBox>(w,"Mode").SelectedIndex=1;load(new[]{a});blocked("缺少檢測配方");
                Ui<ComboBox>(w,"Mode").SelectedIndex=0;Pump(()=>trigger.IsEnabled,"允許缺配方僅取像");
                Press(w,"TriggerButton");Pump(()=>s.Current!=null && s.Current.Closed && s.Unsaved.Length==0,"無配方預覽封存");
                var capture=store.Read(s.Current.Id);
                Check(capture.Cameras.Single().Recipe.IsCapturePlaceholder && capture.Cameras.Single().InputPath==a && capture.CaptureOnly,"冒用範例配方或遺失來源");
                bool blockedHistory=false;
                try{new ReplaySource(s,capture.Config,ReplayInput.History(store,capture),false,"缺配方回放",capture.Id);}
                catch(InvalidDataException ex){blockedHistory=ex.Message.Contains("缺少檢測配方");}
                Check(blockedHistory && detector.Calls.Count==0,"僅取像歷史的空配方可繞過送檢阻擋");
                Ui<ComboBox>(w,"Mode").SelectedIndex=1;
                load(new[]{a,b});blocked("混選不同盤");
                var one=Path.Combine(missing,"LOT1_CAM1.tif");var two=Path.Combine(missing,"LOT2_CAM2.tif");
                File.Copy(a,one);File.Copy(b,two);load(new[]{one,two});blocked("混選不同盤號");
                string firstId=File.ReadAllText(Receipt("cam1"));
                load(new[]{store.FileFor(firstId,"CAM1.tif")});blocked("封存未完成");
                load(new[]{Path.Combine(root,"samples","CAM1.tif")});Pump(()=>trigger.IsEnabled,"正確原圖與配方可恢復就緒");
                Page(w,2);
                var list=Ui<ComboBox>(w,"InterruptedList");var detail=Ui<TextBox>(w,"RecoveryDetail");
                Pump(()=>list.Items.Count==4,"歷史顯示四筆中斷盤");
                foreach(string stage in new[]{"receiving","cam1","tiffs","prepared"})
                {
                    list.SelectedItem=list.Items.OfType<InterruptedRow>().Single(r=>r.External==stage);
                    var id=File.ReadAllText(Receipt(stage));
                    Pump(()=>detail.Text.StartsWith(id) && Ui<Button>(w,"ExportRecovery").IsEnabled,"歷史對帳 "+stage);
                    Check(Ui<Button>(w,"PublishRecovery").IsEnabled==(stage=="prepared"),"發布按鈕 "+stage);
                    Press(w,"ExportRecovery");Pump(()=>detail.Text.Contains("已輸出至"),"由歷史實際還原影像");
                }
                detail.BringIntoView();Render(w,"UI-interrupted-history");Press(w,"PublishRecovery");
                Pump(()=>File.Exists(store.FileFor(File.ReadAllText(Receipt("prepared")),"tray.json")) && list.Items.Count==0,"復原原盤發布並依盤號查回");
                string restored=File.ReadAllText(Receipt("prepared"));
                var tray=store.Read(restored);Check(tray.External=="prepared" && tray.Slots.All(v=>v.State=="未檢測") &&
                    store.Interrupted("",null).Count==3 && ReplayInput.History(store,tray).Length==2,"發布後完整性");
                Console.WriteLine("PASS WPF-ORIGIN/RECOVERY: missing recipe capture-only, two mixed tray cases and unpublished TIFF blocked with 0 detector calls; all 4 interruptions visible, exports and checksum-verified publication from history.");
            }
            finally{w.Close();}
        }
    }
}
