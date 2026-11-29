using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using AoiStation;
using SeamFixture;

namespace IsolationFixture
{
    // Fiducials and scratches are encoded in the first 12 columns of every test image.
    public sealed class ProductFixture : IDetector,IInspectionAreaCatalog
    {
        readonly MarkerDetector marker=new MarkerDetector{ScratchBoxPadding=0};
        [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
        public string Version=>"TEST/isolated-products/1";
        public void ValidateRecipe(int camera,Recipe recipe)
        {
            string trace=Environment.GetEnvironmentVariable("AOI_PRODUCT_TEST_TRACE");
            if(trace!=null)File.WriteAllText(Path.Combine(trace,Process.GetCurrentProcess().Id+".worker"),"validate");
            if(recipe.GetCameraPlan()?.Camera!=camera)throw new InvalidDataException("測試配方相機不符");
            foreach(var stage in recipe.Packages.Keys)
                if(!File.Exists(recipe.ParameterPath(stage)))throw new FileNotFoundException(stage);
        }
        public string[] RequiredAreas(int camera,Recipe recipe)=>new[]{"surface"};
        public async Task<Reply> InspectAsync(Job job,CancellationToken token)
        {
            string dir=Environment.GetEnvironmentVariable("AOI_PRODUCT_TEST_TRACE");
            int pid=Process.GetCurrentProcess().Id;
            File.WriteAllText(Path.Combine(dir,pid+".worker"),job.Key);
            if(job.Camera==2 && job.IsSeamReview && job.Pixels.Bytes[11]==7)
            {
                string fault=Environment.GetEnvironmentVariable("AOI_PRODUCT_TEST_FAULT");
                File.WriteAllText(Path.Combine(dir,"injected.txt"),pid+" "+job.Key);
                if(fault=="hang")Thread.Sleep(Timeout.Infinite);
                if(fault=="crash"){SetErrorMode(3);Environment.FailFast("CAM 2 product seam fixture");}
            }
            var strip=new Raster(12,job.Pixels.Height,PixelFormats.Gray8);
            for(int y=0;y<strip.Height;y++)Buffer.BlockCopy(job.Pixels.Bytes,y*job.Pixels.Stride,strip.Bytes,y*12,12);
            var submission=new Job{TrayId=job.TrayId,Camera=job.Camera,Frame=job.Frame,RawStart=job.RawStart,
                SendStart=job.SendStart,IsSeamReview=job.IsSeamReview,Recipe=job.Recipe,Pixels=strip};
            var reply=await marker.InspectAsync(submission,token).ConfigureAwait(false);
            reply.AreaReceipts=Array.ConvertAll(job.InspectionCells??new InspectionCell[0],
                c=>new AreaReceipt{Row=c.Row,Column=c.Column,Area="surface",Completed=true});
            return reply;
        }
    }
}
