using System.Collections.Generic;
using System.Linq;

namespace AoiStation
{
    public sealed class ContourPoint
    {
        public double X {get;set;}=double.NaN;
        public double Y {get;set;}=double.NaN;
    }

    // Object and defect indices are local to one detector call. Vertices follow
    // the path in order, in original pixel-edge coordinates of that submission.
    public sealed class InspectionContour
    {
        public int ObjectIndex {get;set;}=-1;
        public int? RegionIndex {get;set;}
        public int? DefectIndex {get;set;}
        public bool Closed {get;set;}
        public bool Hole {get;set;}
        public ContourPoint[] Points {get;set;}
    }

    public sealed class ContourSubmission
    {
        public string JobKey {get;set;}
        public int Frame {get;set;}
        public int SendStart {get;set;}
        public int Height {get;set;}
        public bool IsSeamReview {get;set;}
        public List<InspectionContour> Paths {get;set;}=new List<InspectionContour>();
        public string Error {get;set;}
        // Built on demand after validation; used only within the station's result-processing lock.
        internal ILookup<System.Tuple<int,int?,int?>,InspectionContour> IndexedPaths()
        {
            return index??(index=Paths.ToLookup(p=>System.Tuple.Create(p.ObjectIndex,p.RegionIndex,p.DefectIndex)));
        }
        ILookup<System.Tuple<int,int?,int?>,InspectionContour> index;

        internal static ContourSubmission Capture(Job job,InspectionContour[] paths)
        {
            if(paths==null)return null;
            var submission=new ContourSubmission{JobKey=job.Key,Frame=job.Frame,SendStart=job.SendStart,
                Height=job.Pixels.Height,IsSeamReview=job.IsSeamReview};
            var errors=new List<int>();
            for(int i=0;i<paths.Length;i++)
            {
                var c=paths[i];
                if(c?.Points==null || c.ObjectIndex<0 || c.RegionIndex<0 || c.DefectIndex<0 ||
                    (c.Hole && !c.Closed) || c.Points.Length<(c.Closed?3:2) ||
                    !c.Points.All(p=>p!=null && p.X>=0 && p.X<=job.Pixels.Width && p.Y>=0 && p.Y<=job.Pixels.Height))
                {
                    errors.Add(i);
                    continue;
                }
                submission.Paths.Add(new InspectionContour{ObjectIndex=c.ObjectIndex,RegionIndex=c.RegionIndex,
                    DefectIndex=c.DefectIndex,Closed=c.Closed,Hole=c.Hole,
                    Points=c.Points.Select(p=>new ContourPoint{X=p.X,Y=p.Y}).ToArray()});
            }
            if(errors.Count>0)submission.Error="輪廓點或識別無效，索引 "+string.Join("、",errors);
            return submission;
        }
    }
}
