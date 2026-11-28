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
        public Box Box;
    }
    internal class Track
    {
        public Slot Slot;
        public bool Head,Tail,Product;
        public string EmptyState="缺片";
        public string Failure;
        public int Pending;
        public readonly List<Observation> Observations=new List<Observation>();

        public void Apply(Job job, Region region)
        {
            Product=true;
            Head |= region.Stage=="Head" || region.Stage=="Full"; Tail |= region.Stage=="Tail" || region.Stage=="Full";
            foreach(var d in region.Defects)
                Observations.Add(new Observation {Job=job.Key,Frame=job.Frame,Kind=d.Kind,Box=d.Bounds.Shift(0,job.SendStart)});
        }
        public void Finish(bool captureOnly)
        {
            Slot.ProductSeen=captureOnly || Failure!=null?(bool?)null:Product;
            if(Failure!=null) { Slot.State="檢測無效"; Slot.Reason=Failure; }
            else if(captureOnly) Slot.State="未檢測";
            else if(!Product) Slot.State=EmptyState;
            else if(!Head || !Tail) { Slot.State="檢測無效"; Slot.Reason="產品頭尾未收齊"; }
            else Slot.State=Observations.Count==0?"OK":"NG";
            if(Slot.ProductSeen==true && EmptyState=="預留空位")Slot.Reason="預留空位出現產品　"+Slot.Reason;
            // Connected observations must share actual pixels from different submissions.
            // Comparing original boxes avoids merging nearby scratches through a growing bounding box.
            var left=Observations.ToList();
            while(left.Count>0)
            {
                var group=new List<Observation>{left[0]}; left.RemoveAt(0);
                for(int i=0;i<group.Count;i++)
                    foreach(var match in left.Where(o=>o.Job!=group[i].Job && o.Kind==group[i].Kind && o.Box.Touches(group[i].Box)).ToArray())
                    { left.Remove(match); group.Add(match); }
                Slot.Defects.Add(new Defect { Kind=group[0].Kind,Bounds=group.Select(o=>o.Box).Aggregate((a,b)=>a.Union(b)),
                    AmbiguousObservations=group.GroupBy(o=>o.Job).Any(g=>g.Count()>1)?
                        group.OrderBy(o=>o.Frame).ThenBy(o=>o.Box.X).ThenBy(o=>o.Box.Y)
                            .Select(o=>new DefectObservation{Frame=o.Frame,Bounds=o.Box}).ToList():null,
                    Frames=group.Select(o=>o.Frame).Distinct().OrderBy(f=>f).ToList() });
            }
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
    }
    internal class Run
    {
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
