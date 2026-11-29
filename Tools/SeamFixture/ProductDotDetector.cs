using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Collections.Generic;
using AoiStation;

namespace SeamFixture
{
    // Test images use one bright pixel per known dot, with two products side by side.
    public sealed class ProductDotDetector : IDetector,IInspectionAreaCatalog
    {
        public string Version=>"TEST/product-dots/1";
        public void ValidateRecipe(int camera,Recipe recipe){}
        public string[] RequiredAreas(int camera,Recipe recipe)=>new[]{"表面","邊緣"};
        public Task<Reply> InspectAsync(Job job,CancellationToken token)
        {
            var reply=new Reply{Key=job.Key,Located=true};
            reply.AreaReceipts=job.InspectionCells?.SelectMany(c=>RequiredAreas(job.Camera,job.Recipe)
                .Select(area=>new AreaReceipt{Row=c.Row,Column=c.Column,Area=area,Completed=true})).ToArray();
            var paths=new List<InspectionContour>();
            var img=job.Pixels;
            for(int col=0;col<2;col++)
            {
                int w=img.Width/2;
                var region=new Region{Stage=job.Frame==1?"Head":"Tail",Bounds=new Box{X=col*w,Y=0,W=w,H=img.Height}};
                region.ObjectIndex=col;region.RegionIndex=0;
                for(int y=0;y<img.Height;y++)
                    for(int x=col*w;x<(col+1)*w;x++)
                    {
                        byte code=img.Bytes[y*img.Stride+x];
                        if(code!=251 && code!=252)continue;
                        int index=region.Defects.Count;
                        paths.Add(new InspectionContour{ObjectIndex=col,RegionIndex=0,DefectIndex=index,Closed=true,
                            Points=new[]{new ContourPoint{X=x,Y=y},new ContourPoint{X=x+1,Y=y},new ContourPoint{X=x+1,Y=y+1},new ContourPoint{X=x,Y=y+1}}});
                        region.Defects.Add(new Defect{Kind="黑點",DefectIndex=index,Bounds=new Box{X=x,Y=y,W=1,H=1},
                            CompleteAreaMm2=code==251?(decimal?)0.01m:null});
                    }
                reply.Regions.Add(region);
            }
            reply.Contours=paths.ToArray();
            return Task.FromResult(reply);
        }
    }
}
