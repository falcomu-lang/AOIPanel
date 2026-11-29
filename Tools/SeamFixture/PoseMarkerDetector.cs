using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AoiStation;

namespace SeamFixture
{
    // Only for known Gray8 fixture pixels. The expected pose and defect coordinates
    // are not passed into the detector. All returned geometry is submission-local.
    public sealed class PoseMarkerDetector : IDetector,IDetectorWorkerFactory
    {
        public string Version=>"TEST/product-pose-markers/2";
        public void ValidateRecipe(int camera,Recipe snapshot){}
        public IDetector CreateWorker()=>new PoseMarkerDetector();
        public Task<Reply> InspectAsync(Job job,CancellationToken cancellation)
        {
            var image=job.Pixels;
            int ox=-1,oy=-1,axisX=-1,axisY=-1;
            int left=image.Width,right=-1,top=image.Height,bottom=-1;
            int bodyLeft=left,bodyRight=-1,bodyTop=top,bodyBottom=-1;
            bool head=false;
            var outline=new ContourPoint[6];
            var scratch=new ContourPoint[3];
            for(int y=0;y<image.Height;y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for(int x=0;x<image.Width;x++)
                {
                    byte pixel=image.Bytes[y*image.Stride+x];
                    if(pixel>=130 && pixel<136)outline[pixel-130]=new ContourPoint{X=x,Y=y};
                    if(pixel>=150 && pixel<153)scratch[pixel-150]=new ContourPoint{X=x,Y=y};
                    if(pixel==220){head=true;continue;}
                    if(pixel==0)continue;
                    bodyLeft=Math.Min(bodyLeft,x);bodyRight=Math.Max(bodyRight,x);
                    bodyTop=Math.Min(bodyTop,y);bodyBottom=Math.Max(bodyBottom,y);
                    if(pixel==100){ox=x;oy=y;}
                    if(pixel==101){axisX=x;axisY=y;}
                    if(pixel!=211)continue;
                    left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);
                }
            }
            var reply=new Reply{Key=job.Key,Located=true};
            var paths=new List<InspectionContour>();
            if(outline.All(p=>p!=null))
                paths.Add(new InspectionContour{ObjectIndex=0,RegionIndex=0,Closed=true,Points=outline});
            if(scratch.All(p=>p!=null))
                paths.Add(new InspectionContour{ObjectIndex=0,RegionIndex=0,DefectIndex=0,Points=scratch});
            reply.Contours=paths.ToArray();
            if(right>=left)
            {
                var pose=new ProductPose{DatumId="定位孔與正向標記"};
                if(ox>=0 && axisX>=0 && (axisX!=ox || axisY!=oy))
                {
                    pose.Valid=true;pose.OriginX=ox;pose.OriginY=oy;
                    pose.AngleDeg=Math.Atan2(axisY-oy,axisX-ox)*180/Math.PI;
                }
                else pose.Reason="產品定位基準不可見";
                var region=new Region{ObjectIndex=0,RegionIndex=0,Stage=head?"Head":"Tail",Pose=pose,Bounds=new Box{
                    X=bodyLeft,Y=bodyTop,W=bodyRight-bodyLeft+1,H=bodyBottom-bodyTop+1}};
                region.Defects.Add(new Defect{DefectIndex=0,Kind="刮傷",Bounds=new Box{X=left,Y=top,W=right-left+1,H=bottom-top+1}});
                reply.Regions.Add(region);
            }
            return Task.FromResult(reply);
        }
    }
}
