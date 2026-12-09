using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AoiStation
{
    // Only managed request data lives in the station. Each worker owns a separate process.
    public sealed class IsolatedProductDetector : IDetector,IDetectorWorkerFactory,IInspectionAreaCatalog,IDetectorDeployment,IDisposable
    {
        readonly string executable;
        readonly object controlGate=new object();
        FrameInspectorProcess control;
        readonly bool frameOnly;
        public string Version {get;}
        public bool SimulationOnly {get;}
        public IsolatedProductDetector(string executable):this(executable,false) {}
        IsolatedProductDetector(string executable,bool allowFrameAdapter)
        {
            this.executable=Path.GetFullPath(executable);
            var descriptor=Control<ProductWorker.Descriptor>("version",0,null);
            frameOnly=descriptor.FrameOnly;
            if(frameOnly && !allowFrameAdapter){Dispose();throw new InvalidDataException("此介接器只提供逐幅判定");}
            if(descriptor.LegacyFrame){Dispose();return;}
            Version=descriptor.Version;
            SimulationOnly=descriptor.SimulationOnly;
            if(string.IsNullOrWhiteSpace(Version)){Dispose();throw new InvalidDataException("無逐片 DLL 版本");}
        }
        internal static IDetector Probe(string executable)
        {
            var detector=new IsolatedProductDetector(executable,true);
            if(detector.Version==null)return null;
            if(detector.frameOnly)return new FrameAdapter(detector);
            return detector;
        }
        public void ValidateRecipe(int camera,Recipe recipe)=>Control<object>("validate",camera,recipe);
        public string[] RequiredAreas(int camera,Recipe recipe)=>Control<string[]>("areas",camera,recipe);
        public IDetector CreateWorker()=>new Worker(this);
        public Task<Reply> InspectAsync(Job job,CancellationToken token)=>throw new InvalidOperationException("請透過排程取得逐片檢測實例");
        FrameInspectorProcess Open()=>new FrameInspectorProcess(executable,"--product-worker");

        T Control<T>(string operation,int camera,Recipe recipe)
        {
            lock(controlGate)
            using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                try
                {
                    if(control==null)control=Open();
                    return Transfer<T>(control,new ProductRequest{Operation=operation,Camera=camera,Snapshot=recipe,
                        Origins=recipe?.Origins,Hash=recipe?.Hash},null,timeout.Token);
                }
                catch(OperationCanceledException){Dispose();throw new TimeoutException("逐片 DLL 載入或配方驗證逾時");}
                catch {Dispose();throw;}
            }
        }
        public void Dispose()
        {
            lock(controlGate){try {control?.Dispose();}finally {control=null;}}
        }

        static T Transfer<T>(FrameInspectorProcess process,ProductRequest request,Raster image,CancellationToken token)
        {
            return process.ProductExchange(token,(writer,reader)=>{
                string json=Json.Write(request);
                if(Encoding.UTF8.GetByteCount(json)>ProductWorker.MaxMetadata)
                    throw new InvalidDataException("逐片工作資料超過訊息上限");
                FrameProcessWire.WriteText(writer,json);
                if(image!=null)writer.Write(image.Bytes);
                writer.Flush();
                bool ok=reader.ReadBoolean();
                var response=FrameProcessWire.ReadText(reader,ProductWorker.MaxMetadata);
                if(!ok)throw new InvalidDataException(response);
                return Json.Read<T>(response);
            });
        }
        sealed class FrameAdapter : IFrameDetector,IDetectorWorkerFactory,IDetectorDeployment,IDisposable
        {
            readonly IsolatedProductDetector owner;
            internal FrameAdapter(IsolatedProductDetector owner){this.owner=owner;}
            public string Version=>owner.Version;
            public bool SimulationOnly=>owner.SimulationOnly;
            public void ValidateRecipe(int camera,Recipe recipe)=>owner.ValidateRecipe(camera,recipe);
            public IDetector CreateWorker()=>new FrameWorker(owner);
            public Task<Reply> InspectAsync(Job job,CancellationToken token)=>owner.InspectAsync(job,token);
            public void Dispose()=>owner.Dispose();
        }
        sealed class FrameWorker : Worker,IFrameDetector
        {
            internal FrameWorker(IsolatedProductDetector owner):base(owner){}
        }
        class Worker : IDetector,IDisposable
        {
            readonly IsolatedProductDetector factory;
            FrameInspectorProcess process;
            string lastHash,lastTray;
            public Worker(IsolatedProductDetector factory){this.factory=factory;}
            public string Version=>factory.Version;
            public void ValidateRecipe(int camera,Recipe recipe)=>factory.ValidateRecipe(camera,recipe);
            public Task<Reply> InspectAsync(Job job,CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if(process==null)process=factory.Open();
                bool sendRecipe=job.Recipe.Hash!=lastHash || job.TrayId!=lastTray;
                var request=new ProductRequest{Operation="inspect",Tray=job.TrayId,Camera=job.Camera,Frame=job.Frame,
                    FrameStart=job.FrameStart,RawStart=job.RawStart,SendStart=job.SendStart,Overlap=job.Overlap,
                    Seam=job.IsSeamReview,Cells=job.InspectionCells,Hash=job.Recipe.Hash,
                    Snapshot=sendRecipe?job.Recipe:null,Origins=sendRecipe?job.Recipe.Origins:null,
                    Width=job.Pixels.Width,Height=job.Pixels.Height,Format=job.Pixels.Format.ToString()};
                var reply=Transfer<Reply>(process,request,job.Pixels,token);
                if(reply==null || reply.Key!=job.Key)throw new InvalidDataException("逐片工作程序回傳識別不符");
                lastHash=job.Recipe.Hash;lastTray=job.TrayId;
                return Task.FromResult(reply);
            }
            public void Dispose()=>process?.Dispose();
        }
    }
}
