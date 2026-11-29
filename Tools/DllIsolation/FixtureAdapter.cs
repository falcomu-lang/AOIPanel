using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AoiStation;

namespace IsolationFixture
{
    // This plugin is deployed only into the acceptance copy of AoiStation.exe.
    public sealed class FixtureAdapter : IFrameDetector,IDetectorWorkerFactory
    {
        public string Version=>"隔離測試 DLL / 1";
        static string Host=>Path.Combine(Path.GetDirectoryName(typeof(FixtureAdapter).Assembly.Location),"FixtureWorker.exe");
        public void ValidateRecipe(int camera,Recipe recipe)
        {
            if(!File.Exists(Host) || string.IsNullOrEmpty(recipe?.Hash))
                throw new InvalidDataException("缺少隔離測試工作程序或配方快照");
        }
        public IDetector CreateWorker()=>new Child(this);
        public Task<Reply> InspectAsync(Job job,CancellationToken token)=>throw new InvalidOperationException("Use a worker");

        sealed class Child:IFrameDetector,IDisposable
        {
            readonly FixtureAdapter factory;
            FrameInspectorProcess process;
            readonly string metrics=Environment.GetEnvironmentVariable("AOI_FIXTURE_METRICS");
            internal Child(FixtureAdapter factory){this.factory=factory;}
            public string Version=>factory.Version;
            public void ValidateRecipe(int camera,Recipe recipe)=>factory.ValidateRecipe(camera,recipe);
            public Task<Reply> InspectAsync(Job job,CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if(process==null)process=new FrameInspectorProcess(Host);
                if(metrics==null)return Task.FromResult(process.Inspect(job,token));
                return Task.FromResult(process.Inspect(job,token,(pid,start,flush)=>
                    File.AppendAllText(Path.Combine(metrics,pid+".sent"),job.Key+","+job.Pixels.Bytes.Length+","+start+","+flush+Environment.NewLine)));
            }
            public void Dispose()=>process?.Dispose();
        }
    }
}
