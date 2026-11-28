using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        class GateDetector:IDetector,IDetectorWorkerFactory
        {
            public string Version {get{return "fixture-controlled-1";}}
            public void ValidateRecipe(int camera,Recipe snapshot){if(snapshot.Version=="unsupported")throw new InvalidDataException("配方版本不相容");}
            internal class Call
            {
                public Job Job;
                public TaskCompletionSource<Reply> Complete=new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            public readonly ConcurrentDictionary<string,Call> Calls;
            public GateDetector():this(new ConcurrentDictionary<string,Call>()){}
            protected GateDetector(ConcurrentDictionary<string,Call> calls){Calls=calls;}
            public virtual IDetector CreateWorker()=>new GateDetector(Calls);
            int busy;
            public async Task<Reply> InspectAsync(Job input,CancellationToken token)
            {
                Check(Interlocked.Exchange(ref busy,1)==0,"同一個檢測實例重入");
                try
                {
                    var call=new Call{Job=input};Check(Calls.TryAdd(input.Key,call),"重複工作");
                    using(token.Register(()=>call.Complete.TrySetCanceled()))
                        return await call.Complete.Task.ConfigureAwait(false);
                }
                finally {Volatile.Write(ref busy,0);}
            }
            public Call Get(string id,int cam,int frame)
            {
                Call value=null;Wait(()=>Calls.TryGetValue(id+"/"+cam+"/"+frame+"/"+((frame-1)*500),out value) ||
                    (value=Calls.Values.FirstOrDefault(c=>c.Job.TrayId==id && c.Job.Camera==cam && c.Job.Frame==frame))!=null,"未收工作 "+frame);return value;
            }
            public void Drain(Station s)
            {
                Wait(()=>{foreach(var c in Calls.Values)c.Complete.TrySetResult(Empty(c.Job));return s.Queues().Jobs==0;},"工作未清空");
            }
        }
        class Detector:IDetector
        {
            public Func<Job,Reply> Answer=Empty;
            public string Version {get{return "fixture-known-1";}}
            public void ValidateRecipe(int camera,Recipe snapshot){}
            public Task<Reply> InspectAsync(Job input,CancellationToken token){return Task.FromResult(Answer(input));}
        }
        class Sink:IResultSink
        {
            public readonly ConcurrentBag<string> Keys=new ConcurrentBag<string>();
            public void Publish(string id,Slot s){Keys.Add(id+"/"+s.Row+"/"+s.Column);}
        }
        static Reply Empty(Job j){return new Reply{Key=j.Key,Located=true};}
        static string Fixture(string name){var path=Path.Combine(root,name);Directory.CreateDirectory(path);return path;}
        static ReplayInput[] SampleInputs(int count,int h=5000)
        {
            return Enumerable.Range(1,count).Select(c=>
            {
                var a=Raster.Load(Path.Combine(root,"samples","CAM"+c+".tif"));
                return ReplayInput.From(a.Slice(0,h),Path.Combine(root,"samples","CAM"+c+".json"));
            }).ToArray();
        }
        static Raster Lines(int width,int h,int seed)
        {
            var r=new Raster(width,h,PixelFormats.Gray8);for(int i=0;i<r.Bytes.Length;i++)r.Bytes[i]=(byte)((seed+i*11)%251);
            return r;
        }
        static void T01()
        {
            string dir=Fixture("T01");var dll=new GateDetector();
            var station=new Station(new Archive(dir),dll,new StationOptions {Parallelism=64,MaxJobs=128});
            var source=new SaperaSource(station,3);var cfg=new Layout();var inputs=SampleInputs(3).Select(i=>i.Settings).ToArray();
            var a=source.Trigger(cfg,inputs,inputs.Select(i=>new TriggerBoundary{NewOrigin=0}).ToArray(),false,"T01-A");
            var edges=new TriggerBoundary[3];var old=new Raster[3];var incoming=new Raster[3];
            for(int c=0;c<3;c++)
            {
                int cut=2710+21*c;edges[c]=new TriggerBoundary{EndOld=cut,StartNew=cut+(c==0?0:9),NewOrigin=c==2?(long?)null:cut};
                old[c]=Lines(120,cut,c);incoming[c]=Lines(120,5000,30+c);
                source.Lines(c+1,0,old[c].Slice(0,2500));source.Advance(c+1,2500);
            }
            var b=source.Trigger(cfg,inputs,edges,false,"T01-B");
            for(int c=0;c<3;c++)
            {
                var edge=edges[c];int cut=(int)edge.EndOld;int skip=(int)(edge.StartNew-edge.EndOld);
                // New pixels arrive before the final old callback, on each camera separately.
                source.Lines(c+1,edge.StartNew,incoming[c].Slice(skip,5000-skip));
                source.Lines(c+1,2500,old[c].Slice(2500,cut-2500));
                source.Advance(c+1,cut+5000);
            }
            dll.Drain(station);Saved(station);var ta=station.Store.Read(a);var tb=station.Store.Read(b);
            Check(ta.Incomplete && tb.Incomplete && ta.Cameras.All(c=>c.CompleteFrames==5),"切盤進度");
            for(int c=0;c<3;c++)
            {
                var rc=ta.Cameras[c];
                Check(rc.LastValidLine==edges[c].EndOld-1,"舊末行");
                Check(Raster.Load(station.Store.FileFor(a,rc.Image)).Slice(0,old[c].Height).Bytes.SequenceEqual(old[c].Bytes),"舊盤延遲像素");
                if(c<2)
                {
                    var first=dll.Calls.Values.Where(k=>k.Job.TrayId==b && k.Job.Camera==c+1).OrderBy(k=>k.Job.RawStart).First().Job;
                    int skip=c==0?0:9;
                    Check(first.Overlap==0 && first.SendStart==skip && first.Pixels.Bytes.SequenceEqual(incoming[c].Slice(skip,500-skip).Bytes),"首幅混入舊像素");
                }
            }
            Check(ta.Slots.Where(k=>k.Row<6).All(k=>k.State=="缺片") && ta.Slots.Where(k=>k.Row>=6).All(k=>k.State=="檢測無效"),"舊盤晚到結果／受影響片位");
            Check(tb.Slots.Where(k=>k.Camera==3 || (k.Camera==2 && k.Row==1)).All(k=>k.State=="檢測無效"),"未知行界隔離");
            Check(!dll.Calls.Values.Any(k=>k.Job.TrayId==b && k.Job.Camera==3),"無起點仍送檢");
            ExactCuts(inputs,cfg);
            Console.WriteLine("PASS T01: three old last lines 2709/2730/2751; CAM2 quarantined [0,9), CAM3 unknown origin; delayed A data & results retained.");
        }
        static void ExactCuts(InputCamera[] inputs,Layout cfg)
        {
            var s=new Station(new Archive(Fixture("T01-exact")));var reader=new SaperaSource(s,3);
            var zero=inputs.Select(c=>new TriggerBoundary{NewOrigin=0}).ToArray();var a=reader.Trigger(cfg,inputs,zero,true);
            var edges=Enumerable.Range(0,3).Select(i=>new TriggerBoundary{EndOld=2725+i,NewOrigin=2725+i,StartNew=2725+i}).ToArray();
            var b=reader.Trigger(cfg,inputs,edges,true);
            for(int cam=1;cam<=3;cam++)
            {
                int cut=(int)edges[cam-1].EndOld;var stream=Lines(120,cut+5000,cam);
                reader.Lines(cam,0,stream);reader.Advance(cam,cut+5000);
                var preview=s.CameraPreviews[cam];Check(preview.Job.TrayId==b,"跨盤回呼歸屬");
            }
            Saved(s);
            foreach(var c in s.Store.Read(b).Cameras)
            {
                int cut=(int)c.TriggerLine;var expected=Lines(120,cut+5000,c.Id).Slice(cut,5000);
                Check(Raster.Load(s.Store.FileFor(b,c.Image)).Bytes.SequenceEqual(expected.Bytes),"三機精確切盤像素");
            }
            Check(s.Store.Read(a).Cameras.All(c=>c.CompleteFrames==5),"單一回呼橫跨切盤點");
        }
        static Box B(int x,int y,int w,int h){return new Box{X=x,Y=y,W=w,H=h};}
        static Region RegionAt(Job j,string stage,int x,int y,int w,int h,params Box[] defects)
        {
            return new Region{Stage=stage,Bounds=B(x,y-j.SendStart,w,h),Defects=defects.Select(b=>new Defect {Kind="刮傷",Bounds=b.Shift(0,-j.SendStart)}).ToList()};
        }
        static void T02()
        {
            foreach(int count in new[]{1,2})
            {
                var dll=new GateDetector();var sink=new Sink();string dir=Fixture("T02-"+count);
                var station=new Station(new Archive(dir),dll,new StationOptions{Parallelism=4},sink);
                var group=SampleInputs(1,300);var cfg=new Layout{FrameHeight=100,Frames=3,Overlap=20,Rows=2,Columns=1};
                var recipe=Json.Load<RecipeFile>(group[0].Settings.RecipePath);
                recipe.Cells=new[]{new CellMap {Row=1,Column=1,Bounds=B(0,0,120,193)},new CellMap{Row=2,Column=1,Bounds=B(0,193,120,107)}};
                var parameters=Fixture("input-t02-"+count);
                WriteRecipe(parameters,recipe,"t02");group[0].Settings.RecipePath=Path.Combine(parameters,"recipe.json");
                var run=new ReplaySource(station,cfg,group,false,"T02");
                while(!run.Done)run.Step();
                var first=dll.Get(run.Id,1,1);var second=dll.Get(run.Id,1,2);var third=dll.Get(run.Id,1,3);
                var r=Empty(second.Job);var marks=Enumerable.Range(0,count).Select(n=>B(9+n*3,92,2,22)).ToArray();
                r.Regions.Add(RegionAt(second.Job,"Middle",4,85,25,40,marks));
                r.Regions.Add(RegionAt(second.Job,"Tail",4,182,25,10));r.Regions.Add(RegionAt(second.Job,"Head",4,195,25,5));
                second.Complete.SetResult(r);Wait(()=>station.Queues().Jobs==2,"先回尾");Check(!station.View(()=>station.Current.Slots[0].Final),"尾到早結");
                var head=Empty(first.Job);head.Regions.Add(RegionAt(first.Job,"Head",4,12,25,88,
                    Enumerable.Range(0,count).Select(n=>B(9+n*3,92,2,8)).ToArray()));
                first.Complete.SetResult(head);Wait(()=>station.Queues().Jobs==1,"等待尾重疊");
                Check(!station.View(()=>station.Current.Slots[0].Final),"未等含尾端重疊工作");
                var last=Empty(third.Job);last.Regions.Add(RegionAt(third.Job,"Tail",4,182,25,10));last.Regions.Add(RegionAt(third.Job,"Head",4,195,25,5));
                last.Regions.Add(RegionAt(third.Job,"Tail",4,275,25,8));third.Complete.SetResult(last);Saved(station);
                var tray=station.Store.Read(run.Id);var slot=tray.Slots[0];
                Check(slot.State=="NG" && tray.Slots[1].State=="OK" && sink.Keys.Distinct().Count()==2 && sink.Keys.Count==2,"歸屬或發布次數");
                Check(slot.Defects.Count==count && slot.Defects.All(d=>d.Bounds.Y==92 && d.Bounds.H==22 && d.Frames.SequenceEqual(new[]{1,2})),"刮傷合併");
                foreach(var d in slot.Defects)Check(Raster.Load(station.Store.FileFor(run.Id,d.Crop)).Height==22,"小圖");
            }
            Console.WriteLine("PASS T02: replies 2,1,3; tail-overlap held; 1 and 2 separate scars; NG/OK in fixed slots, one publication each.");
        }
        static void WriteRecipe(string dir,RecipeFile recipe,string version)
        {
            recipe.Version=version;
            recipe.Head="head.json";recipe.Middle="middle.json";recipe.Tail="tail.json";
            foreach(var name in new[]{recipe.Head,recipe.Middle,recipe.Tail})File.WriteAllText(Path.Combine(dir,name),version+"-"+name);
            Json.Save(Path.Combine(dir,"recipe.json"),recipe);
        }
        static void T03()
        {
            string dir=Fixture("T03");var dll=new Detector();var station=new Station(new Archive(dir),dll);
            dll.Answer=j=>
            {
                Check(!(j.SendStart<3000 && j.SendStart+j.Pixels.Height>2500),"缺失像素送檢");
                var r=Empty(j);
                if(j.Frame==7)
                {
                    Check(j.SendStart==3000 && j.Overlap==0,"跨缺口重疊");
                    r.Regions.Add(RegionAt(j,"Head",4,3010,20,20,B(8,3015,3,5)));r.Regions.Add(RegionAt(j,"Tail",4,3400,20,8));
                }
                return r;
            };
            var group=SampleInputs(1);var src=group[0];src.Spans=Enumerable.Range(0,10).Select(i=>new SpanRecord{Start=i*500,Count=500,Frame=i+1,Issue=i==5?"漏拍第 6 幅":null}).ToList();
            string parent=null;
            for(int pass=0;pass<2;pass++)
            {
                var run=new ReplaySource(station,new Layout{Columns=1},group,false,"T03",parent);
                while(!run.Done)run.Step();Saved(station);var t=station.Store.Read(run.Id);var cam=t.Cameras.Single();
                Check(t.Incomplete && cam.CompleteFrames==9 && t.Slots[5].State=="檢測無效" && t.Slots[0].State=="缺片","缺口與空片混淆");
                Check(t.Slots[6].State=="NG" && t.Slots[6].Defects.Single().Bounds.Y==3015,"歷史座標");
                var img=Raster.Load(station.Store.FileFor(t.Id,cam.Image));Check(img.Height==5000 && img.Slice(2500,500).Bytes.All(v=>v==0),"缺口壓縮");
                Check(src.Image.Slice(3000,2000).Bytes.SequenceEqual(img.Slice(3000,2000).Bytes),"後四幅錯位");
                group=ReplayInput.History(station.Store,t);parent=t.Id;
            }
            Console.WriteLine("PASS T03: 9/10 valid frames, missing rows 2500..2999, frame 7 at 3000, historical and replay scar y=3015; blank slot missing.");
        }
        static void T04()
        {
            string dir=Fixture("T04");var dll=new GateDetector();var station=new Station(new Archive(dir),dll,new StationOptions{Parallelism=12});
            var cfg=new Layout{Frames=1,Rows=1,Columns=3};var group=SampleInputs(3,500);
            var a=new ReplaySource(station,cfg,group,false,"same");a.Step();Check(station.Queues().Jobs==3,"舊工作應待回傳");
            for(int c=0;c<3;c++)
            {
                var sub=Path.Combine(dir,"next"+c);Directory.CreateDirectory(sub);
                var recipe=Json.Load<RecipeFile>(group[c].Settings.RecipePath);WriteRecipe(sub,recipe,"new-"+c);
                group[c].Settings.RecipePath=Path.Combine(sub,"recipe.json");
            }
            string broken=Path.Combine(dir,"next1","tail.json");File.Move(broken,broken+".hold");string reason=null;
            try{new ReplaySource(station,cfg,group,false,"reject");}catch(InvalidDataException e){reason=e.Message;}
            Check(reason!=null && reason.Contains("CAM 2") && reason.Contains("tail.json") && station.Current.Id==a.Id,"錯誤整組已生效");
            File.Move(broken+".hold",broken);var b=new ReplaySource(station,cfg,group,false,"same");b.Step();
            File.WriteAllText(broken,"changed after trigger");dll.Drain(station);Saved(station);
            var ta=station.Store.Read(a.Id);var tb=station.Store.Read(b.Id);
            for(int i=0;i<3;i++)
            {
                Check(ta.Cameras[i].Recipe.Version=="sample-1."+i && tb.Cameras[i].Recipe.Version=="new-"+i,"混合快照");
                Check(dll.Get(a.Id,i+1,1).Job.Recipe.Hash==ta.Cameras[i].Recipe.Hash && dll.Get(b.Id,i+1,1).Job.Recipe.Hash==tb.Cameras[i].Recipe.Hash,"DLL 快照識別");
            }
            Check(System.Text.Encoding.UTF8.GetString(tb.Cameras[1].Recipe.Stages["tail.json"])=="new-1-tail.json","段檔未封存");
            Check(station.Store.Search("same").Count()==2 && File.ReadAllText(Path.Combine(dir,"events.jsonl")).Contains("CAM 2"),"觸發紀錄");
            Console.WriteLine("PASS T04: failed CAM 2 tail rejected; both runs archived all three original/new recipes and referenced bytes; old results isolated.");
        }
        static void T05()
        {
            string dir=Fixture("T05");var dll=new GateDetector();
            var station=new Station(new Archive(dir),dll,new StationOptions{MaxResidentTrays=2,SaveDelayMs=350,InspectWarning=2,SaveWarning=1,Parallelism=12});
            var cfg=new Layout{Frames=2,Rows=2,Columns=3};var group=SampleInputs(3,1000);
            var a=new ReplaySource(station,cfg,group,false,"T05-A");a.Step();a.Step();
            var b=new ReplaySource(station,cfg,group,false,"T05-B");b.Step();
            var before=station.Queues();Thread.Sleep(40);var after=station.Queues();
            Check(before.Jobs==9 && after.OldestSeconds>before.OldestSeconds && after.Warning.Contains("待檢"),"待檢計數／等待");
            Check(station.Previous.Id==a.Id && station.Current.Cameras.All(c=>c.CompleteFrames==1) && station.Previous.Cameras.All(c=>c.CompleteFrames==2) && station.Current.Slots.All(s=>!s.Final),"雙盤進度");
            try{new ReplaySource(station,cfg,group,false,"blocked");throw new Exception("容量應阻擋");}catch(InvalidOperationException e){Check(e.Message.Contains("容量"),"阻擋原因");}
            b.Step();dll.Drain(station);Wait(()=>station.Queues().Saves==2,"待存兩盤");Saved(station);
            var result=station.Queues();Check(result.Jobs==0 && result.Saves==0 && result.OldestSeconds==0 && result.Warning=="","積壓未恢復");
            var recovery=new ReplaySource(station,cfg,group,true,"recovery");recovery.Step();recovery.Step();Saved(station);
            string events=File.ReadAllText(Path.Combine(dir,"events.jsonl"));
            foreach(string token in new[]{"容量不足","容量恢復","積壓恢復","存圖積壓","待檢幅數積壓","blocked"})Check(events.Contains(token),"事件缺少 "+token);
            Check(station.Store.Search("").Count()==3,"遺失盤");
            var delayed=new GateDetector();var wide=new Station(new Archive(Fixture("T05-offscreen")),delayed,new StationOptions {Parallelism=24});
            var records=Enumerable.Range(0,3).Select(i=>
            {
                var run=new ReplaySource(wide,cfg,group,false,"offscreen");run.Step();run.Step();return run.Id;
            }).ToArray();
            Check(wide.Queues().Jobs==18 && wide.Previous.Id==records[1] && wide.History("offscreen").Count==3,"畫面外盤遺漏");
            delayed.Drain(wide);Saved(wide);Check(wide.Store.Read(records[0]).Slots.All(v=>v.Final),"畫面外未完成");
            Console.WriteLine("PASS T05: 3 cameras, A 2/2 B 1/2 frames, pending 9 then 12; oldest increased; blocked trigger logged; 2 saves then 0; recovery accepted.");
        }
    }
}
