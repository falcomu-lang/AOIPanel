using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AoiStation;

namespace SeamFixture
{
    // Fixture stripes share a gray level and span the same rows without crossing.
    public sealed class ScratchOutlineFixture : IDetector, IDetectorWorkerFactory
    {
        readonly PoseMarkerDetector marker=new PoseMarkerDetector();
        public string Version=>"TEST/scratch-pixel-outline/2";
        public void ValidateRecipe(int camera,Recipe snapshot)=>marker.ValidateRecipe(camera,snapshot);
        public IDetector CreateWorker()=>new ScratchOutlineFixture();

        public async Task<Reply> InspectAsync(Job job,CancellationToken token)
        {
            var reply=await marker.InspectAsync(job,token).ConfigureAwait(false);
            if(reply.Regions.Count==0)return reply;
            var region=reply.Regions.Single();
            var bounds=region.Defects.Single().Bounds;
            var stripes=new List<Stripe>();
            var pixels=job.Pixels;
            for(int y=bounds.Y;y<bounds.End;y++)
            {
                token.ThrowIfCancellationRequested();
                int count=0,x=bounds.X;
                while(x<bounds.Right)
                {
                    if(pixels.Bytes[y*pixels.Stride+x]!=211){x++;continue;}
                    int start=x++;
                    while(x<bounds.Right && pixels.Bytes[y*pixels.Stride+x]==211)x++;
                    if(y==bounds.Y)stripes.Add(new Stripe());
                    if(count>=stripes.Count)throw new InvalidOperationException("測試刮傷數量跨行改變");
                    stripes[count++].AddRow(start,x,y);
                }
                if(count!=stripes.Count)throw new InvalidOperationException("測試刮傷中間有空行");
            }
            if(job.IsSeamReview)stripes.Reverse();
            region.Defects.Clear();
            var paths=new List<InspectionContour>();
            foreach(var stripe in stripes)
            {
                int index=paths.Count;
                var points=stripe.Points();
                int x=(int)points.Min(p=>p.X);
                region.Defects.Add(new Defect{Kind="刮傷",DefectIndex=index,Bounds=new Box{
                    X=x,W=(int)points.Max(p=>p.X)-x,Y=bounds.Y,H=bounds.H}});
                paths.Add(new InspectionContour{ObjectIndex=0,RegionIndex=0,DefectIndex=index,Closed=true,Points=points});
            }
            reply.Contours=paths.ToArray();
            return reply;
        }

        sealed class Stripe
        {
            readonly List<ContourPoint> left=new List<ContourPoint>(),right=new List<ContourPoint>();
            public void AddRow(int start,int end,int y)
            {
                left.Add(new ContourPoint{X=start,Y=y});
                left.Add(new ContourPoint{X=start,Y=y+1});
                right.Add(new ContourPoint{X=end,Y=y});
                right.Add(new ContourPoint{X=end,Y=y+1});
            }
            public ContourPoint[] Points()=>left.Concat(right.AsEnumerable().Reverse()).ToArray();
        }
    }
}
