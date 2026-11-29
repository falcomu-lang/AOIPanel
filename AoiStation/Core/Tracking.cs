using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AoiStation
{
    internal class Observation
    {
        public string Job,Kind;
        public int Frame;
        public int? LastFrame;
        public Box Box;
        public DefectSource Source;
        public InspectionContour Outline;
        public decimal? LengthMm,AreaMm2;
    }
    internal class Track
    {
        public Slot Slot;
        public bool Head,Tail,Product;
        public string EmptyState="缺片";
        public bool HasIssues => Slot.Issues!=null && Slot.Issues.Count>0;
        internal void AddIssue(SlotIssue issue)
        {
            if(Slot.Issues==null)Slot.Issues=new List<SlotIssue>();
            if(!Slot.Issues.Any(i=>i.Start==issue.Start && i.End==issue.End && i.FirstFrame==issue.FirstFrame &&
                i.LastFrame==issue.LastFrame && i.Source==issue.Source && i.Reason==issue.Reason))Slot.Issues.Add(issue);
        }
        public int Pending;
        internal readonly List<SeamTarget> SeamTargets=new List<SeamTarget>();
        public readonly List<Observation> Observations=new List<Observation>();

        public void Apply(Job job, Region region,ContourSubmission contours=null)
        {
            Product=true;
            Head |= region.Stage=="Head" || region.Stage=="Full"; Tail |= region.Stage=="Tail" || region.Stage=="Full";
            foreach(var d in region.Defects)
            {
                int first=job.Frame,last=first;
                if(job.IsSeamReview)
                {
                    int half=job.Pixels.Height/2;
                    first+=d.Bounds.Y/half;
                    last+=(d.Bounds.End-1)/half;
                }
                var source=DefectSource.From(job,d.Bounds,region.Pose);
                source.ObjectIndex=region.ObjectIndex;source.RegionIndex=region.RegionIndex;source.DefectIndex=d.DefectIndex;
                Observations.Add(new Observation {Job=job.Key,Frame=first,LastFrame=last,Kind=d.Kind,Box=d.Bounds.Shift(0,job.SendStart),
                    Source=source,Outline=DefectContours.UniqueOutline(source,contours),LengthMm=d.CompleteLengthMm,AreaMm2=d.CompleteAreaMm2});
            }
        }
        public void Finish(bool captureOnly,bool verifyOutlines=false)
        {
            var missed=SeamTargets.Where(s=>s.Required && !s.Found).ToArray();
            string failure=null;
            if(HasIssues)
            {
                Slot.Issues=Slot.Issues.OrderBy(i=>i.FirstFrame).ThenBy(i=>i.Start).ThenBy(i=>i.End)
                    .ThenBy(i=>i.Source,StringComparer.Ordinal).ThenBy(i=>i.Reason,StringComparer.Ordinal).ToList();
                failure=string.Join("；",Slot.Issues.Select(i=>i.Describe()));
            }
            if(failure==null && missed.Length>0)
                failure="ERROR 待複核　"+string.Join("、",missed.Select(s=>s.StageName).Distinct())+"未確認";
            Slot.ProductSeen=captureOnly || failure!=null?(bool?)null:Product;
            if(failure!=null) { Slot.State="檢測無效"; Slot.Reason=failure; }
            else if(captureOnly) Slot.State="未檢測";
            else if(!Product) Slot.State=EmptyState;
            else if(!Head || !Tail) { Slot.State="檢測無效"; Slot.Reason="產品頭尾未收齊"; }
            else Slot.State=Observations.Count==0?"OK":"NG";
            if(Slot.ProductSeen==true && EmptyState=="預留空位")Slot.Reason="預留空位出現產品　"+Slot.Reason;
            if(Slot.State=="檢測無效" && Observations.Count>0)
            {
                string missing=string.Join("、",new[]{Head?null:"頭段",Tail?null:"尾段"}.Where(s=>s!=null));
                string stageReason=missing+"未確認";
                Slot.Reason="已發現缺陷；"+(missing.Length==0 || Slot.Reason.Contains(stageReason)?"":stageReason+"；")+Slot.Reason;
            }
            var attempts=SeamTargets.Where(s=>s.Note!=null).Select(s=>s.Note).ToArray();
            if(attempts.Length>0)Slot.Reason=string.Join("；",new[]{Slot.Reason}.Concat(attempts).Where(s=>!string.IsNullOrEmpty(s)));
            // Connected observations must share actual pixels from different submissions.
            // Comparing original boxes avoids merging nearby scratches through a growing bounding box.
            var left=Observations.ToList();
            while(left.Count>0)
            {
                var group=new List<Observation>{left[0]}; left.RemoveAt(0);
                for(int i=0;i<group.Count;i++)
                    foreach(var match in left.Where(o=>o.Job!=group[i].Job && o.Kind==group[i].Kind && o.Box.Touches(group[i].Box)).ToArray())
                    { left.Remove(match); group.Add(match); }
                var jobs=group.Select(o=>o.Job).Distinct().Count();
                bool ambiguous=group.Count>jobs;
                if(ambiguous && jobs>1)
                {
                    // Overlapping boxes for separate scratches may coincide exactly across all submissions.
                    // Split only when every source independently reported the same distinct boxes once each.
                    var boxes=group.GroupBy(o=>new{o.Box.X,o.Box.Y,o.Box.W,o.Box.H}).ToArray();
                    if(boxes.All(b=>b.Count()==jobs && b.Select(o=>o.Job).Distinct().Count()==jobs))
                    {
                        foreach(var box in boxes.OrderBy(b=>b.Key.X).ThenBy(b=>b.Key.Y))AddDefect(box,false,verifyOutlines);
                        continue;
                    }
                }
                AddDefect(group,ambiguous,verifyOutlines);
            }
        }
        void AddDefect(IEnumerable<Observation> observations,bool ambiguous,bool verifyOutlines)
        {
            var items=observations.OrderBy(o=>o.Frame).ThenBy(o=>o.Box.X).ThenBy(o=>o.Box.Y)
                .ThenBy(o=>o.Source?.IsSeamReview).ThenBy(o=>o.Job,StringComparer.Ordinal).ToList();
            if(verifyOutlines && items.Skip(1).Any(other=>!DefectContours.SameOutline(items[0],other)))ambiguous=true;
            Slot.Defects.Add(new Defect{Kind=items[0].Kind,Bounds=items.Select(o=>o.Box).Aggregate((a,b)=>a.Union(b)),
                CompleteLengthMm=WholeMeasurement(items.Select(o=>o.LengthMm)),CompleteAreaMm2=WholeMeasurement(items.Select(o=>o.AreaMm2)),
                AmbiguousObservations=ambiguous?items.Select(o=>new DefectObservation{Frame=o.Frame,Bounds=o.Box}).ToList():null,
                Sources=items.Where(o=>o.Source!=null).Select(o=>o.Source).ToList(),
                Frames=items.SelectMany(o=>Enumerable.Range(o.Frame,(o.LastFrame??o.Frame)-o.Frame+1)).Distinct().OrderBy(f=>f).ToList()});
        }
        static decimal? WholeMeasurement(IEnumerable<decimal?> values)
        {
            var available=values.Where(v=>v.HasValue).Distinct().Take(2).ToArray();
            return available.Length==1 && available[0]>0?available[0]:null;
        }
    }
    public class InputCamera
    {
        public bool AllowPreviewWithoutRecipe;
        public string ImageSource;
        public int Width; public System.Windows.Media.PixelFormat Format;
        public int CameraId;
        public bool ReloadParameters;
        public Recipe Resolve(Layout layout,int lane)
        {
            var plan=layout.ActiveCameras()?[lane];
            if(CameraId!=0 && CameraId!=layout.CameraId(lane))throw new InvalidDataException("原圖與指定相機不符");
            if(plan==null)return Archived?.Restore()??Recipe.Load(RecipePath);
            return !ReloadParameters && plan.Matches(Archived)?Archived.Restore():plan.Snapshot();
        }
        public string RecipePath; public Recipe Archived; public long? TriggerLine;
    }
    internal class Channel
    {
        public CameraRecord Record; public Raster Canvas;
        internal CameraClock.Span Acquisition,WriterWait;
        public int Cursor,LastValidEnd=-1,LastValidStart,LastSpanFrame=-1;
        public List<Track> Tracks=new List<Track>();
        internal List<SeamPair> SeamPairs;
    }
    internal class Run
    {
        public RecipePackages.ArmedRecipes ArmedRecipes;
        public FileStream Owner;
        public Tray Tray; public Channel[] Channels; public int Pending;
        public long ReservedBytes,OutputBudget;
        public bool Saving;
    }
    public class Preview
    {
        public Job Job;
        Raster raw;
        public Raster Raw
        {
            get
            {
                if(Job.Overlap==0)return Job.Pixels;
                return raw??(raw=Job.Pixels.Slice(Job.Overlap,Job.Pixels.Height-Job.Overlap));
            }
        }
    }
    internal static class Mapping
    {
        internal static List<Track> Build(Layout cfg,int camera,int cameras,int width,Recipe recipe)
        {
            var cells=recipe.Parameters.Cells;
            var plan=cfg.ActiveCameras()?.Single(p=>p.Camera==camera);
            var grid=plan?.Grid;
            if(grid!=null && (grid.Width!=width || grid.Height!=cfg.TotalLines))
                throw new InvalidDataException("CAM "+camera+" 格線校正使用 "+grid.Width+" × "+grid.Height+" 原圖，與本盤尺寸不符");
            if(cells==null)
            {
                int lane=plan==null && cfg.CameraIds!=null?Array.IndexOf(cfg.CameraIds,camera):camera-1;
                int first=lane*cfg.Columns/cameras,last=(lane+1)*cfg.Columns/cameras;
                int rows=cfg.Rows;
                if(plan!=null)
                {
                    first=cfg.ColumnOffset(camera);last=first+plan.Columns;rows=plan.Rows;
                    if(width<plan.Columns)throw new InvalidDataException("原圖寬度小於列數");
                }
                if(last==first) throw new InvalidDataException("請在各 Recipe 提供相機片位範圍或增加欄數");
                var maps=new List<CellMap>();
                for(int row=0;row<rows;row++) for(int col=first;col<last;col++)
                {
                    int y=(int)((long)row*cfg.TotalLines/rows);
                    int x=(int)((long)(col-first)*width/(last-first));
                    maps.Add(new CellMap { Row=row+1,Column=col+1,Bounds=grid?.Cell(col-first,row)??new Box {X=x,Y=y,
                        W=(int)((long)(col+1-first)*width/(last-first))-x,H=(int)((long)(row+1)*cfg.TotalLines/rows)-y} });
                }
                cells=maps.ToArray();
            }
            if(cells.Any(c=>c.Row<1 || c.Column<1 || c.Row>cfg.Rows || c.Column>cfg.Columns || c.Bounds==null || !c.Bounds.Inside(width,cfg.TotalLines)))
                throw new InvalidDataException("片位座標超出盤面／相機原圖");
            var tracks=new List<Track>();
            var reserved=new HashSet<int>(plan?.FixedEmptySlots??new int[0]);
            int offset=cfg.ColumnOffset(camera);
            foreach(var c in cells)
            {
                if(recipe.Parameters.Cells!=null && tracks.Any(t=>t.Slot.Bounds.Touches(c.Bounds))) throw new InvalidDataException("相機片位範圍重疊");
                string emptyState="缺片";
                if(plan!=null && plan.ExpectedProducts<plan.Columns*plan.Rows)
                {
                    int number=(c.Row-1)*plan.Columns+c.Column-offset;
                    if(plan.FixedEmptySlots==null)emptyState="空位";
                    else if(reserved.Contains(number))emptyState="預留空位";
                }
                tracks.Add(new Track { EmptyState=emptyState,Slot=new Slot {Camera=camera,Row=c.Row,Column=c.Column,Bounds=c.Bounds} });
            }
            return tracks;
        }
    }
}
