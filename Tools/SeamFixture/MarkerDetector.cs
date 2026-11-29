using System;
using System.Threading;
using System.Threading.Tasks;
using AoiStation;

namespace SeamFixture
{
    // Synthetic Gray8 fiducials. Both endpoints must actually occur inside this submission.
    public sealed class MarkerDetector : IDetector,IDetectorWorkerFactory
    {
        public string Version => "TEST/seam-markers/1";
        public Func<Job,Task> OnInput {get;set;}
        public int? ScratchBoxPadding {get;set;}
        public bool UseRegistrationMarkers {get;set;}
        public Action<Job,Reply> OnReply {get;set;}
        public void ValidateRecipe(int camera,Recipe snapshot) {}
        public IDetector CreateWorker() => new MarkerDetector{OnInput=OnInput,OnReply=OnReply,ScratchBoxPadding=ScratchBoxPadding,
            UseRegistrationMarkers=UseRegistrationMarkers};
        public async Task<Reply> InspectAsync(Job job,CancellationToken cancellation)
        {
            if(OnInput!=null)await OnInput(job).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if(UseRegistrationMarkers)
            {
                if(job.Pixels.Bytes[2]==209 || (job.Camera==1 && job.IsSeamReview && job.CameraPlan.Mode=="頭尾"))
                    await Task.Delay(Timeout.Infinite,cancellation).ConfigureAwait(false);
                return RegistrationReply(job);
            }
            var reply=new Reply{Key=job.Key,Located=true};
            Region firstTail=null;
            for(int x=1;x<=4;x++)
            {
                int start=-1;
                for(int y=0;y<job.Pixels.Height;y++)
                {
                    byte pixel=job.Pixels.Bytes[y*job.Pixels.Stride+x];
                    if(pixel==101)start=y;
                    if(pixel!=201 || start<0)continue;
                    int center=(start+y)/2;
                    var box=new Box{X=x,Y=center,W=1,H=1};
                    var region=new Region{Bounds=box,Stage=x==1 || x==3?"Head":"Tail"};
                    if(x==2)
                    {
                        firstTail=region;
                        if(!ScratchBoxPadding.HasValue)region.Defects.Add(new Defect{Kind="測試尾端記號",Bounds=box});
                    }
                    reply.Regions.Add(region);
                    start=-1;
                }
            }
            if(ScratchBoxPadding.HasValue)ReadScratches(job,reply,firstTail,ScratchBoxPadding.Value);
            OnReply?.Invoke(job,reply);
            return reply;
        }

        // Each row carries signed offsets in its first two pixels. Marks live in raw camera coordinates.
        static Reply RegistrationReply(Job job)
        {
            var image=job.Pixels;
            var reply=new Reply{Key=job.Key,Located=true,OffsetX=image.Bytes[0]-128,OffsetY=image.Bytes[1]-128};
            if(image.Bytes[3]==201){reply.Located=false;reply.Error="測試整幅定位失敗";}
            for(int y=0;y<image.Height;y++)
                for(int x=2;x<image.Width;x++)
                {
                    byte mark=image.Bytes[y*image.Stride+x];
                    if(mark<210 || mark>217)continue;
                    if(mark==215){reply.Located=false;reply.Error="測試定位標記遺失";}
                    var box=new Box{X=x,Y=y,W=mark==212?2:mark==217?5:1,H=1};
                    var region=new Region{Bounds=box,Stage=mark==210?"Head":mark==214?"Tail":"Full"};
                    if(mark!=214 && mark!=216)region.Defects.Add(new Defect{Kind="刮傷",Bounds=mark==213?
                        new Box{X=x,Y=y,W=2,H=1}:mark==217?new Box{X=x+4,Y=y,W=1,H=1}:box});
                    reply.Regions.Add(region);
                }
            return reply;
        }

        // Fixture input encodes each scratch as a vertical line of value 211 in its own column.
        // Read from the submitted pixels, including when the submission starts at a different row.
        static void ReadScratches(Job job,Reply reply,Region tail,int padding)
        {
            var region=tail??new Region{Stage="Middle"};
            for(int x=5;x<job.Pixels.Width-1;x++)
            {
                int first=-1,last=-1;
                for(int y=0;y<job.Pixels.Height;y++)
                {
                    if(job.Pixels.Bytes[y*job.Pixels.Stride+x]!=211)continue;
                    if(first<0)first=y;
                    last=y;
                }
                if(first<0)continue;
                var box=new Box{X=x-padding,Y=first,W=1+2*padding,H=last-first+1};
                region.Defects.Add(new Defect{Kind="刮傷",Bounds=box});
                region.Bounds=region.Bounds?.Union(box)??box;
            }
            if(job.IsSeamReview)region.Defects.Reverse();
            if(tail==null && region.Defects.Count>0)reply.Regions.Add(region);
        }
    }
}
