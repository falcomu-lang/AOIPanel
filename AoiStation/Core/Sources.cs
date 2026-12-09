using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AoiStation
{
    // Both acquisition adapters deliver ordered effective scan lines through this port.
    public interface ILineConsumer
    {
        void Receive(string id,int camera,int start,Raster pixels);
        void Gap(string id,int camera,int exclusiveEnd,string reason);
        void Seal(string id,string reason);
    }
    public class ReplayInput
    {
        public Raster Image;
        public string ImagePath;
        public List<SpanRecord> Spans;
        public InputCamera Settings;
        internal bool Loose;
        internal static int NamedCamera(string path)=>InputOrigin.Camera(path);
        public static ReplayInput[] Files(string[] images,string[] recipes)
        {
            if(images.Length!=recipes.Length || images.Length<1 || images.Length>3) throw new InvalidDataException("請依 CAM 順序選取 1～3 張原圖");
            InputOrigin.CheckLoose(images);
            var ids=images.Select(NamedCamera).ToArray();
            if(ids.Where(id=>id!=0).GroupBy(id=>id).Any(g=>g.Count()>1))
                throw new InvalidDataException("同盤每支相機只能載入一張原圖，請核對重複的 CAM 檔名");
            return images.Select((path,i)=>{
                var input=From(Raster.Load(path),recipes[i]);
                input.Loose=true;input.Settings.AllowPreviewWithoutRecipe=!File.Exists(recipes[i]);input.Settings.ImageSource=Path.GetFullPath(path);input.Settings.CameraId=ids[i];input.ImagePath=Path.GetFullPath(path);
                return input;
            }).ToArray();
        }
        public static ReplayInput From(Raster image,string path)
        {
            return new ReplayInput {Image=image,Settings=new InputCamera {Width=image.Width,Format=image.Format,RecipePath=path,TriggerLine=0}};
        }
        internal void ValidateGeometry(Layout layout,int camera)
        {
            if(Image.Height!=layout.TotalLines)throw new InvalidDataException("CAM "+camera+" 原圖高度 "+Image.Height+"，設定為 "+layout.TotalLines+" 行");
            if(Spans==null)return;
            int end=0;
            foreach(var s in Spans)
            {
                if(s.Start!=end || s.Count<=0 || s.Frame!=s.Start/layout.FrameHeight+1 || s.Count>layout.FrameHeight-s.Start%layout.FrameHeight)
                    throw new InvalidDataException("CAM "+camera+" 歷史有效行表或原始幅序錯誤");
                end=checked(end+s.Count);
            }
            if(end!=layout.TotalLines)throw new InvalidDataException("CAM "+camera+" 歷史行表長度錯誤");
        }
        public static ReplayInput[] History(Archive archive,Tray t)
        {
            return t.Cameras.Select(c=>
            {
                if(c.Image==null) throw new InvalidOperationException(t.ImagePolicy);
                var input=From(archive.Original(t,c),null);
                input.ImagePath=archive.FileFor(t.Id,c.Image);input.Settings.CameraId=c.Id; input.Spans=c.Spans; input.Settings.Archived=c.Recipe.Restore();
                RecipePackages.Bind(input.Settings.Archived,archive.Root);
                return input;
            }).ToArray();
        }
    }
    public class ReplaySource
    {
        readonly Station output;
        readonly ReplayInput[] inputs;
        readonly Layout cfg;
        public readonly string Id;
        public int NextFrame {get;private set;}
        public bool Done {get {return NextFrame==cfg.Frames;} }
        public ReplaySource(Station station,Layout config,ReplayInput[] cameras,bool capture,string external,string parent=null)
        {
            try
            {
                InputOrigin.CheckGroup(cameras,capture);
                config=config.ForInputs(cameras.Select(i=>i.Settings).ToArray());
                for(int i=0;i<cameras.Length;i++)cameras[i].ValidateGeometry(config,config.CameraId(i));
            } catch(Exception e){station.Rejected(external,e.Message);throw;}
            cfg=Json.Copy(config); inputs=cameras.ToArray(); output=station;
            Id=station.Trigger(cfg,inputs.Select(i=>i.Settings).ToArray(),capture,external,parent);
        }
        public void Step()
        {
            if(Done) return;
            int start=NextFrame*cfg.FrameHeight,end=start+cfg.FrameHeight;
            for(int c=0;c<inputs.Length;c++)
            {
                var input=inputs[c];
                int first=Math.Max(start,output.ReceivedThrough(Id,cfg.CameraId(c)));
                if(first>=end)continue;
                if(input.Spans==null) output.ReceiveRows(Id,cfg.CameraId(c),first,input.Image,first,end-first);
                else foreach(var s in input.Spans.Where(s=>s.Start<end && s.Start+s.Count>first))
                {
                    int a=Math.Max(first,s.Start),b=Math.Min(end,s.Start+s.Count);
                    if(s.Issue==null) output.ReceiveRows(Id,cfg.CameraId(c),a,input.Image,a,b-a);
                    else output.Gap(Id,cfg.CameraId(c),b,s.Issue);
                }
            }
            NextFrame++; if(Done) output.Seal(Id,"回放結束");
        }
    }
    // Hardware bridge supplies per-camera physical line evidence in either clock mode.
    // EndOld and StartNew are verified limits. [EndOld,StartNew) is quarantined.
    public class TriggerBoundary
    {
        public long EndOld,StartNew;
        public long? NewOrigin;
    }
    public interface ISaperaTransport : IDisposable
    {
        event Action<TriggerBoundary[]> Triggered;
        event Action<int,long,Raster> Lines;
        event Action<int,long> Watermark;
        void Arm(Layout layout,InputCamera[] verifiedCameras);
        void Start(string clockMode); void Stop();
    }
    public class SaperaSource
    {
        class Epoch
        {
            public string Id; public int Camera; public long? Origin; public long First,End,Cursor,UncertainEnd;
            public bool Finished; public int Height;
        }
        class Chunk { public long Start; public Raster Pixels; }
        readonly Station station;
        readonly List<Epoch>[] lanes;
        readonly List<Chunk>[] buffers;
        readonly long[] advanced;
        readonly long bufferLimit;
        readonly bool simulated;
        long buffered;
        readonly object gate=new object();
        public SaperaSource(Station station,int count,long callbackBufferBytes=256L*1024*1024)
            : this(station,count,false,callbackBufferBytes) {}
        internal SaperaSource(Station station,int count,bool simulated,long callbackBufferBytes=256L*1024*1024)
        {
            if(count<1 || count>3 || callbackBufferBytes<=0)throw new ArgumentOutOfRangeException();
            this.station=station;this.simulated=simulated;bufferLimit=callbackBufferBytes;
            lanes=Enumerable.Range(0,count).Select(_=>new List<Epoch>()).ToArray();
            buffers=lanes.Select(_=>new List<Chunk>()).ToArray(); advanced=Enumerable.Repeat(long.MinValue,count).ToArray();
        }
        public string[] OpenTrays {get {lock(gate)return lanes.SelectMany(l=>l).Select(e=>e.Id).Distinct().ToArray();}}
        void CutPrevious(TriggerBoundary[] edges,string external)
        {
                if(edges==null || edges.Length!=lanes.Length)
                {station.Rejected(external,"相機行界數量不符");throw new InvalidDataException("相機行界數量不符");}
                for(int c=0;c<edges.Length;c++)
                {
                    var b=edges[c];
                    if(b==null && lanes[c].Count==0)continue;
                    if(b==null || b.EndOld<advanced[c] || b.StartNew<b.EndOld || (b.NewOrigin.HasValue && (b.NewOrigin<b.EndOld || b.NewOrigin>b.StartNew)))
                    {
                        string reason="CAM "+(c+1)+" 觸發行界無效，或水位已越過觸發點";
                        station.Rejected(external,reason);throw new InvalidDataException(reason);
                    }
                }
                for(int c=0;c<edges.Length;c++)
                {
                    var b=edges[c];
                    if(lanes[c].Count>0)
                    {
                        var old=lanes[c].Last();old.End=Math.Min(old.End,b.EndOld);old.UncertainEnd=b.StartNew;
                        station.Boundary(old.Id,old.Camera,b.EndOld,null);
                    }
                }
        }
        public void Reject(TriggerBoundary[] edges,string reason,string external="")
        {
            lock(gate)
            {
                CutPrevious(edges,external);station.Rejected(external,reason);
                for(int c=0;c<lanes.Length;c++)Drain(c,advanced[c]);
            }
        }
        public string Trigger(Layout cfg,InputCamera[] inputs,TriggerBoundary[] edges,bool capture,string external="")
            =>TriggerWithTrace(cfg,inputs,edges,capture,external,null);
        internal string TriggerWithTrace(Layout cfg,InputCamera[] inputs,TriggerBoundary[] edges,bool capture,string external,BurstRecorder recorder,RecipePackages.ArmedRecipes armed=null)
        {
            var issue=capture?null:station.EquipmentInspectionIssue(simulated);
            if(issue!=null){station.Rejected(external,issue);throw new InvalidOperationException(issue);}
            lock(gate)
            {
                CutPrevious(edges,external);
                int[] physical;
                try
                {
                    cfg=cfg.ForInputs(inputs);
                    physical=Enumerable.Range(0,inputs.Length).Select(i=>cfg.CameraId(i)-1).ToArray();
                    for(int i=0;i<inputs.Length;i++)
                    {
                        int lane=physical[i];
                        if(lane>=edges.Length || edges[lane]==null)
                            throw new InvalidDataException("缺少 CAM "+(lane+1)+" 觸發行界");
                        inputs[i].TriggerLine=edges[lane].NewOrigin;
                    }
                }
                catch(Exception ex){station.Rejected(external,ex.Message);throw;}
                string id;
                try { id=station.TriggerWithTrace(cfg,inputs,capture,external,null,false,recorder,armed); }
                catch { for(int c=0;c<lanes.Length;c++) Drain(c,advanced[c]); throw; }
                foreach(int c in physical)
                {
                    var b=edges[c];
                    lanes[c].Add(new Epoch {Id=id,Camera=c+1,Origin=b.NewOrigin,First=b.StartNew,Cursor=b.NewOrigin??b.StartNew,
                        Height=cfg.TotalLines,End=b.NewOrigin.HasValue?checked(b.NewOrigin.Value+cfg.TotalLines):b.StartNew});
                    station.Boundary(id,c+1,null,b.StartNew);
                    station.Note(id,"CAM "+(c+1)+" 舊盤有效截止(不含) "+b.EndOld+"；新盤可信首行 "+b.StartNew+"；原點 "+(b.NewOrigin.HasValue?b.NewOrigin.ToString():"未知，取像異常"));
                }
                for(int c=0;c<lanes.Length;c++)Drain(c,advanced[c]);
                return id;
            }
        }
        public void Lines(int camera,long first,Raster pixels)
        {
            lock(gate)
            {
                int c=camera-1;
                if(first<advanced[c]) {station.Note(null,"CAM "+camera+" 水位後遲到／重複行 "+first); throw new InvalidDataException("超過已確認水位");}
                if(buffers[c].Any(p=>p.Start<checked(first+pixels.Height) && first<p.Start+p.Pixels.Height)) throw new InvalidDataException("實機回呼行範圍重複");
                if(pixels.Bytes.LongLength>bufferLimit-buffered)
                {
                    string id=string.Join(",",lanes[c].Where(e=>!e.Finished && e.First<first+pixels.Height && e.End>first).Select(e=>e.Id));
                    station.Note(id,"CAM "+camera+" 回呼容量不足 [CallbackBufferBytes] 位元組 "+buffered+"/"+bufferLimit+
                        "，本次需要 "+pixels.Bytes.LongLength+"，漏收實體行 "+first+"–"+(first+pixels.Height-1));return;
                }
                buffers[c].Add(new Chunk {Start=first,Pixels=pixels});buffered+=pixels.Bytes.LongLength;
            }
        }
        // Exclusive watermark certifies every earlier callback has arrived or was lost.
        public void Advance(int camera,long watermark)
        {
            lock(gate)
            {
                int c=camera-1;
                if(watermark<advanced[c]) throw new InvalidDataException("相機水位倒退");
                advanced[c]=watermark; Drain(c,watermark);
                foreach(var p in buffers[c].Where(p=>p.Start+p.Pixels.Height<=watermark).ToArray())
                {buffered-=p.Pixels.Bytes.LongLength;buffers[c].Remove(p);}
            }
        }
        void Drain(int c,long watermark)
        {
            foreach(var e in lanes[c].Where(e=>!e.Finished).ToArray())
            {
                if(!e.Origin.HasValue)
                {station.Gap(e.Id,e.Camera,e.Height,"取像異常：新盤起點無法確認"); e.Finished=true;}
                else
                {
                    long origin=e.Origin.Value,limit=Math.Min(e.End,watermark);
                    if(limit>e.Cursor)
                    {
                        long known=Math.Min(limit,e.First);
                        if(known>e.Cursor) {station.Gap(e.Id,e.Camera,(int)(known-origin),"行界歸屬不明"); e.Cursor=known;}
                        foreach(var p in buffers[c].OrderBy(p=>p.Start))
                        {
                            long a=Math.Max(e.Cursor,p.Start),b=Math.Min(limit,p.Start+p.Pixels.Height);
                            if(b<=a) continue;
                            station.Receive(e.Id,e.Camera,(int)(a-origin),p.Pixels.Slice((int)(a-p.Start),(int)(b-a)));
                            e.Cursor=b;
                        }
                        if(limit>e.Cursor) {station.Gap(e.Id,e.Camera,(int)(limit-origin),"取像漏行"); e.Cursor=limit;}
                    }
                    if(watermark>=e.End)
                    {
                        if(e.UncertainEnd>e.End && e.Cursor<origin+e.Height)
                            station.Gap(e.Id,e.Camera,(int)(Math.Min(origin+e.Height,e.UncertainEnd)-origin),"切盤行界歸屬不明");
                        station.Gap(e.Id,e.Camera,e.Height,"切盤行界／提前換盤"); e.Finished=true;
                    }
                }
                if(e.Finished && lanes.SelectMany(l=>l).Where(x=>x.Id==e.Id).All(x=>x.Finished))
                {
                    station.Seal(e.Id); foreach(var lane in lanes) lane.RemoveAll(x=>x.Id==e.Id);
                }
            }
        }
    }
}
