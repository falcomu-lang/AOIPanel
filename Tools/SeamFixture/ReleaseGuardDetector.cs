using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AoiStation;

namespace SeamFixture
{
    public sealed class ReleaseGuardDetector : IDetector,IInspectionAreaCatalog
    {
        readonly MarkerDetector markers=new MarkerDetector{ScratchBoxPadding=0};
        public string Scenario {get;set;}
        public string Version=>Scenario=="reference"?"TEST/scratch-reference/1":"TEST/release-guard/1";
        public void ValidateRecipe(int camera,Recipe recipe){}
        public string[] RequiredAreas(int camera,Recipe recipe)=>new[]{"表面","邊緣"};
        public async Task<Reply> InspectAsync(Job job,CancellationToken token)
        {
            var reply=await markers.InspectAsync(job,token);
            var receipts=(job.InspectionCells??new InspectionCell[0]).SelectMany(cell=>RequiredAreas(job.Camera,job.Recipe)
                .Select(area=>new AreaReceipt{Row=cell.Row,Column=cell.Column,Area=area,Completed=true})).ToList();
            if(job.Frame==4)
            {
                var edge=receipts.Single(r=>r.Row==2 && r.Area=="邊緣");
                if(Scenario=="missing")receipts.Remove(edge);
                if(Scenario=="duplicate" || Scenario=="duplicate-reference")receipts.Add(edge);
                if(Scenario=="incomplete")edge.Completed=false;
                if(Scenario=="missing-all")receipts.Clear();
                if(Scenario=="misroute"){edge.Row=1;receipts.Add(new AreaReceipt{Row=2,Column=1,Area="側面",Completed=true});}
            }
            reply.AreaReceipts=receipts.ToArray();
            var region=reply.Regions.SingleOrDefault(r=>r.Defects.Count>0);
            if(region==null)return reply;
            if(Scenario=="double-a")
            {
                var a=region.Defects.Single(d=>d.Bounds.X==5);
                region.Defects.Clear();
                if(!job.IsSeamReview){region.Defects.Add(a);region.Defects.Add(new Defect{Kind=a.Kind,Bounds=a.Bounds});}
            }
            if(Scenario=="reference" || Scenario=="double-a" || Scenario=="misroute" || Scenario=="duplicate-reference")
            {
                region.ObjectIndex=0;region.RegionIndex=0;
                var paths=new List<InspectionContour>();
                foreach(var candidate in region.Defects)
                {
                    candidate.DefectIndex=paths.Count;
                    paths.Add(Outline(candidate.Bounds,paths.Count));
                }
                reply.Contours=paths.ToArray();
                return reply;
            }
            // The TIFF has two stripes. Simulate a detector that sees only one in each submission.
            int x=Scenario=="different" && job.IsSeamReview?7:5;
            var defect=region.Defects.Single(d=>d.Bounds.X==x);
            region.Defects.Clear();region.Defects.Add(defect);
            int y=defect.Bounds.Y,h=defect.Bounds.H;
            defect.Bounds=new Box{X=5,Y=y,W=3,H=h};defect.DefectIndex=0;
            region.Bounds=region.Bounds.Union(defect.Bounds);region.ObjectIndex=0;region.RegionIndex=0;
            if(Scenario!="no-contour" || !job.IsSeamReview)
                reply.Contours=new[]{Outline(new Box{X=x,Y=y,W=1,H=h},0)};
            if(reply.Contours!=null && job.IsSeamReview)
                System.Array.Reverse(reply.Contours[0].Points);
            return reply;
        }
        static InspectionContour Outline(Box b,int index)
        {
            return new InspectionContour{ObjectIndex=0,RegionIndex=0,DefectIndex=index,Closed=true,Points=new[]{
                new ContourPoint{X=b.X,Y=b.Y},new ContourPoint{X=b.Right,Y=b.Y},
                new ContourPoint{X=b.Right,Y=b.End},new ContourPoint{X=b.X,Y=b.End}}};
        }
    }
}
