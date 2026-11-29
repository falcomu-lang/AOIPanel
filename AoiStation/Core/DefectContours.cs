using System.Collections.Generic;
using System.Linq;

namespace AoiStation
{
    internal static class DefectContours
    {
        // Old manifests carry a job and a per-call defect box, but no returned indices.
        // Accept a legacy match only when one group fits and no other candidate overlaps it.
        internal static List<InspectionContour> Find(DefectSource source,ContourSubmission submission,IEnumerable<DefectSource> neighbors)
        {
            var none=new List<InspectionContour>();
            if(submission?.Paths==null || submission.JobKey!=source.JobKey || submission.SendStart!=source.SendStart ||
                submission.Frame!=source.Frame || submission.IsSeamReview!=source.IsSeamReview || submission.Height!=source.Height)return none;
            var groups=submission.Paths.Where(p=>p?.DefectIndex!=null && p.Points?.Length>=2 &&
                    (!source.ObjectIndex.HasValue || p.ObjectIndex==source.ObjectIndex) &&
                    (!source.RegionIndex.HasValue || p.RegionIndex==source.RegionIndex) &&
                    (!source.DefectIndex.HasValue || p.DefectIndex==source.DefectIndex))
                .GroupBy(p=>new{p.ObjectIndex,p.RegionIndex,p.DefectIndex});
            bool indexed=source.ObjectIndex.HasValue && source.DefectIndex.HasValue;
            var matches=groups.Where(g=>indexed || g.All(path=>path.Points.All(p=>Contains(source.LocalBounds,p)))).Take(2).ToList();
            if(matches.Count!=1)return none;
            if(!indexed && neighbors.Any(n=>n!=source && n?.JobKey==source.JobKey &&
                n.LocalBounds!=null && n.LocalBounds.Touches(source.LocalBounds)))return none;
            return matches[0].ToList();
        }
        static bool Contains(Box b,ContourPoint p)=>b!=null && p!=null && p.X>=b.X && p.X<=b.Right && p.Y>=b.Y && p.Y<=b.End;

        // A common bounding box alone cannot identify two observations for a count threshold.
        internal static InspectionContour UniqueOutline(DefectSource source,ContourSubmission submission)
        {
            if(submission==null || submission.Error!=null || !source.ObjectIndex.HasValue || !source.DefectIndex.HasValue)return null;
            var paths=submission.IndexedPaths()[System.Tuple.Create(source.ObjectIndex.Value,source.RegionIndex,source.DefectIndex)].Take(2).ToArray();
            if(paths.Length!=1 || !paths[0].Closed || paths[0].Hole || !paths[0].Points.All(p=>Contains(source.LocalBounds,p)))return null;
            var points=paths[0].Points;
            double twiceArea=0;
            for(int i=0;i<points.Length;i++)
            {
                var next=points[(i+1)%points.Length];
                twiceArea+=points[i].X*next.Y-next.X*points[i].Y;
            }
            return twiceArea==0?null:paths[0];
        }

        internal static bool SameOutline(Observation first,Observation other)
        {
            var a=first.Outline?.Points;var b=other.Outline?.Points;
            if(a==null || b==null || a.Length!=b.Length)return false;
            int n=a.Length;
            for(int start=0;start<n;start++)
            {
                bool forward=true,reverse=true;
                for(int i=0;i<n && (forward || reverse);i++)
                {
                    double y=a[i].Y+first.Source.SendStart;
                    var f=b[(start+i)%n];var r=b[(start-i+n)%n];
                    forward &= a[i].X==f.X && y==f.Y+other.Source.SendStart;
                    reverse &= a[i].X==r.X && y==r.Y+other.Source.SendStart;
                }
                if(forward || reverse)return true;
            }
            return false;
        }
    }
}
