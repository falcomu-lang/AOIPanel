using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void OfflineRecovery()
        {
            CallbackOrders();
            RecipeAndHistory();
            AmbiguousScar();
            MemoryBudget();
            DiskRecovery();
        }

        static void CallbackOrders()
        {
            var profile=new DeviceProfile();
            var cfg=new Layout{Cameras=Enumerable.Range(1,3).Select(id=>Plan(id,"全幅",root)).ToArray()};
            var inputs=new List<InputCamera>();
            foreach(var c in profile.Cameras)
            {
                c.Server="test"+c.Id;c.Ccf=Path.Combine(Fixture("order-settings"),c.Server+".ccf");File.WriteAllText(c.Ccf,"fixture");
                inputs.Add(new InputCamera{CameraId=c.Id,Format=PixelFormats.Gray8,Width=3});
            }
            profile.Wheel.SetCompare=true;
            var rig=new FixtureRig();int trays=0,orders=0;long origin=0,clock=0;
            var images=inputs.ToDictionary(i=>i.CameraId,i=>Lines(3,cfg.TotalLines,i.CameraId));
            using(var t=new DeviceTransport(rig,profile,100))
            {
                t.Milliseconds=()=>clock;
                var arrived=new HashSet<int>();
                t.Triggered+=b=>{Check(b.All(e=>e.NewOrigin==origin),"盤起點");trays++;};
                t.Lines+=(c,y,p)=>Check(y==origin && arrived.Add(c) && p.Bytes.SequenceEqual(images[c].Bytes),"影像跨盤、重複或錯機");
                t.Watermark+=(c,y)=>Check(y==origin+cfg.TotalLines,"水位");
                t.Arm(cfg,inputs.ToArray());t.Start(cfg.Clock);
                foreach(var order in Orders(new List<int>(),new int[3]))
                {
                    arrived.Clear();
                    foreach(int code in order)
                        if(code>0)rig.Edge(code);else rig.Pixels(-code,0,images[-code]);
                    Check(trays==++orders && arrived.Count==3 && t.Fault==null && !t.InTray,"回呼順序 "+string.Join(",",order));
                    origin+=cfg.TotalLines;
                }
                Check(orders==90 && rig.WheelTriggers==90,"排列數或米輪動作");
                rig.Edge(2);rig.Pixels(2,0,images[2]);clock=101;t.CheckTimeout();
                Check(t.Fault.Contains("CAM 1") && t.Fault.Contains("CAM 3") && !t.Fault.Contains("CAM 2") && trays==90,"主機無回呼被開盤");
                t.Stop();
            }
            Console.WriteLine("PASS ORDER: all 90 legal three-lane edge/image interleavings; one tray and one wheel action per pulse, exact lane bytes, no leader timeout isolated.");
        }
        static IEnumerable<int[]> Orders(List<int> prefix,int[] progress)
        {
            if(prefix.Count==6){yield return prefix.ToArray();yield break;}
            for(int i=0;i<3;i++)
            {
                if(progress[i]==2)continue;
                prefix.Add(progress[i]++==0?i+1:-(i+1));
                foreach(var result in Orders(prefix,progress))yield return result;
                progress[i]--;prefix.RemoveAt(prefix.Count-1);
            }
        }
        static void RecipeAndHistory()
        {
            string src=Fixture("recipe-source"),dir=Path.Combine(src,"調機資料");
            Directory.CreateDirectory(Path.Combine(dir,"樣板"));
            string asset=Path.Combine(dir,"樣板","標記.bin"),entry=Path.Combine(dir,"全幅.json");
            File.WriteAllText(entry,"{\"template\":\"樣板/標記.bin\"}");File.WriteAllBytes(asset,new byte[]{1,2,3});
            var plan=Plan(1,"全幅",dir);
            var cfg=new Layout{Cameras=new[]{plan},Frames=1,FrameHeight=500,OnlyAbnormal=false};
            var archive=new Archive(Fixture("package-history"));var s=new Station(archive);
            var image=ReplayInput.From(Lines(120,500,3),null);
            Func<Tray> capture=()=>{var run=new ReplaySource(s,cfg,new[]{image},true,"LOT-GOOD");run.Step();Saved(s);return archive.Read(run.Id);};
            var a=capture();File.WriteAllBytes(asset,new byte[]{9,8,7});var b=capture();
            Check(a.Cameras[0].Recipe.Hash!=b.Cameras[0].Recipe.Hash,"單改樣板仍為同版");
            Directory.Move(dir,Path.Combine(src,"原始已移走"));
            foreach(var tray in new[]{a,b})
            {
                var input=ReplayInput.History(archive,tray);
                string actual=input[0].Settings.Archived.ParameterPath(entry);
                byte expected=(byte)(tray==a?1:9);
                Check(File.Exists(actual) && File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(actual),"樣板","標記.bin"))[0]==expected,"歷史選錯樣板");
                var replay=new ReplaySource(s,tray.Config,input,true,"回放",tray.Id);replay.Step();Saved(s);
                Check(archive.Read(replay.Id).Cameras[0].Recipe.Hash==tray.Cameras[0].Recipe.Hash,"歷史重放改版");
            }
            var imported=ReplayInput.History(archive,b);
            var other=new Station(new Archive(Fixture("imported-history")));
            var copied=new ReplaySource(other,b.Config,imported,true,"匯入",b.Id);copied.Step();Saved(other);
            var local=ReplayInput.History(other.Store,other.Store.Read(copied.Id))[0].Settings.Archived.ParameterPath(entry);
            Check(local.StartsWith(other.Store.Root) && File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(local),"樣板","標記.bin"))[0]==9,"移站匯入未複製配方資源");
            var original=ReplayInput.History(archive,a)[0].Settings.Archived.ParameterPath(entry);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(original),"樣板","標記.bin"),"tampered");
            try{ReplayInput.History(archive,a);throw new Exception("損壞樣板仍可回放");}catch(InvalidDataException){}
            string broken=Directory.CreateDirectory(Path.Combine(archive.Root,"broken")).FullName;
            File.WriteAllText(Path.Combine(broken,"tray.json"),"{");
            Directory.CreateDirectory(Path.Combine(archive.Root,"power-loss"));
            var issues=new List<string>();
            Check(archive.Search("LOT-GOOD",(id,e)=>issues.Add(id)).Count()==2 &&
                issues.OrderBy(i=>i).SequenceEqual(new[]{"broken","power-loss"}),"單筆壞檔中斷查詢或漏報");
            Check(s.HistoryRows("LOT-GOOD",null).Count==2,"索引初次查詢");
            string manifest=archive.FileFor(a.Id,"tray.json");string saved=File.ReadAllText(manifest);
            var invalid=Json.Read<Tray>(saved);invalid.Cameras[0].Spans.Add(null);Json.Save(manifest,invalid);
            issues.Clear();
            Check(s.HistoryRows("LOT-GOOD",(id,e)=>issues.Add(id)).Count==1 && issues.Contains(a.Id),"索引沿用已壞盤");
            File.WriteAllText(manifest,saved);
            Check(s.HistoryRows("LOT-GOOD",null).Count==2,"修好後未恢復查詢");
            Console.WriteLine("PASS ARCHIVE: nested template-only change creates a new version, source removed, both trays replayed, tampered asset rejected, two interrupted records isolated.");
        }
        static void AmbiguousScar()
        {
            var track=new Track{Product=true,Head=true,Tail=true,Slot=new Slot()};
            foreach(var obs in new[]{new Observation{Job="a",Frame=1,Box=B(10,95,2,2)},new Observation{Job="a",Frame=1,Box=B(14,95,2,2)},
                new Observation{Job="b",Frame=2,Box=B(10,95,6,2)}})
            {obs.Kind="刮傷";track.Observations.Add(obs);}
            track.Finish(false);
            var slot=Json.Copy(track.Slot);
            var d=slot.Defects.Single();
            Check(slot.State=="NG" && d.Caption().Contains("計數待確認") && d.AmbiguousObservations.Select(o=>o.Bounds.X).SequenceEqual(new[]{10,14,10}) &&
                d.AmbiguousObservations.Select(o=>o.Frame).SequenceEqual(new[]{1,1,2}),"跨幅歧義遺失");
            Console.WriteLine("PASS AMBIGUITY: two separate boxes bridged by one box; NG preserved, count flagged for review, all three source boxes and frames archived.");
        }
        static void DiskRecovery()
        {
            var inputs=SampleInputs(1,500);
            var cfg=new Layout{Frames=1,Rows=1,Columns=1};
            var s=new Station(new Archive(Fixture("disk-budget")),null,new StationOptions{MinFreeDiskBytes=1000});
            long required=1000+Station.TrayDiskBytes(cfg,inputs.Select(i=>i.Settings).ToArray());
            long free=required-1;s.FreeDiskBytes=()=>System.Threading.Interlocked.Read(ref free);
            try{new ReplaySource(s,cfg,inputs,true,"low");throw new Exception("低磁碟仍開盤");}catch(InvalidOperationException){}
            System.Threading.Interlocked.Exchange(ref free,required);
            var run=new ReplaySource(s,cfg,inputs,true,"retry");
            System.Threading.Interlocked.Exchange(ref free,250);run.Step();
            Wait(()=>s.HasSaveFailure,"低磁碟寫檔未攔阻");
            Check(!s.Store.Search("").Any() && s.Unsaved.Single()==run.Id,"寫入失敗被發布");
            System.Threading.Interlocked.Exchange(ref free,required);s.Retry(run.Id);Saved(s);
            Check(Raster.Load(s.Store.FileFor(run.Id,"CAM1.tif")).Bytes.SequenceEqual(inputs[0].Image.Bytes),"重試影像不同");
            Console.WriteLine("PASS DISK: configured floor 1000; one byte below estimated need blocked, exact need admitted, 250 held save, space restored and retry published the same tray and pixels.");
        }
        static void MemoryBudget()
        {
            var inputs=SampleInputs(1,500);var cfg=new Layout{Frames=1,Columns=1,Rows=1,OnlyAbnormal=false};
            long reserve=Station.TrayBufferBytes(cfg,inputs.Select(i=>i.Settings).ToArray());
            var dll=new GateDetector();
            var s=new Station(new Archive(Fixture("budget")),dll,new StationOptions{MaxBytes=reserve*2,Parallelism=1});
            var a=new ReplaySource(s,cfg,inputs,false,"A");a.Step();dll.Get(a.Id,1,1);
            try{new ReplaySource(s,cfg,inputs,false,"B");throw new Exception("超過工作緩衝預算仍開盤");}catch(InvalidOperationException){}
            dll.Drain(s);Saved(s);
            var b=new ReplaySource(s,cfg,inputs,true,"C");b.Step();Saved(s);
            Check(s.Store.Search("").Count()==2,"緩衝釋放後仍未恢復");
            Console.WriteLine("PASS BUFFER: queued detector copies blocked the next tray at the byte limit; completion released capacity and a subsequent tray saved.");
        }
    }
}
