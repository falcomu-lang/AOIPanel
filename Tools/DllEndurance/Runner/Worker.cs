using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace AoiEndurance
{
    public sealed class Verdict
    {
        public bool Pass { get; set; }
        public string Grade { get; set; }
        public string Error { get; set; }
    }

    public delegate Verdict Inspect(byte[] pixels, Sample shape);

    // Called inside the authenticated template for a real run. The fixture uses the same loop.
    public static class Worker
    {
        public const string RunFolderVariable = "AOI_DLL_ENDURANCE_RUN";

        public static int Run(string provider, Func<string> version, Func<string,string,Inspect> create)
        {
            return Run(provider,version,create,null);
        }

        public static int Run(string provider, Func<string> version, Func<string,string,Inspect> create, Action<int,int,int> prepare)
        {
            string dir = Environment.GetEnvironmentVariable(RunFolderVariable);
            var plan = Plan.Load(Path.Combine(dir,"plan.json"));
            if (provider != plan.Provider) throw new InvalidDataException("Worker provider does not match the run.");
            var originals = plan.Images.Select(s => File.ReadAllBytes(s.File)).ToArray();
            string core = version();
            var lanes = plan.Lanes(dir);
            object factoryGate = new object();
            var watch = new Stopwatch();
            using(var cancel=new CancellationTokenSource())
            using(var start=new Barrier(lanes.Length, _=>watch.Start()))
            {
                var tasks=lanes.Select(lane=>Task.Factory.StartNew(()=>
                {
                    try
                    {
                        Directory.CreateDirectory(lane.Directory);
                        prepare?.Invoke(lane.Camera,lane.Slot,lanes.Length);
                        Inspect inspect;
                        lock(factoryGate) inspect=create(plan.Recipe,plan.Device);
                        if(inspect==null)throw new InvalidOperationException("Inspector not created.");
                        RunLane(lane,plan,originals,provider,core,inspect,start,cancel.Token);
                    }
                    catch { cancel.Cancel();throw; }
                },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default)).ToArray();
                Task.WaitAll(tasks);
                watch.Stop();
            }
            Files.Save(Path.Combine(dir,"timing.json"),new {seconds=watch.Elapsed.TotalSeconds});
            return 0;
        }

        static void RunLane(Lane lane, Plan plan, byte[][] originals, string provider, string core, Inspect inspect,
            Barrier start, CancellationToken token)
        {
            string dir=lane.Directory;
            string instanceId=Guid.NewGuid().ToString("N");
            var buffer=originals.Select(image=>new byte[image.Length]).ToArray();
            using (var process = Process.GetCurrentProcess())
            using (var log = Files.Journal(Path.Combine(dir,"calls.jsonl")))
            using (var resources = Files.Journal(Path.Combine(dir,"resources.csv")))
            {
                using(var sha=SHA256.Create())
                using(var recipe=File.OpenRead(plan.Recipe))
                    Files.Save(Path.Combine(dir,"instance.json"),new {provider,core,processId=process.Id,
                        instanceId,camera=lane.Camera,slot=lane.Slot,createdUtc=Files.Now(),
                        recipeSha256=Hex(sha.ComputeHash(recipe)),
                        images=plan.Images.Select((s,i)=>new {s.File,sha256=Hex(sha.ComputeHash(originals[i]))}).ToArray()});
                resources.WriteLine("completed,utc,private_bytes,handles");
                SampleResources(process,resources,0);
                start.SignalAndWait(token);
                for (int n=1; n<=lane.Calls; n++)
                {
                    token.ThrowIfCancellationRequested();
                    int index=(lane.Offset+n-1)%originals.Length;
                    Buffer.BlockCopy(originals[index],0,buffer[index],0,buffer[index].Length);
                    log.WriteLine(Files.Json.Serialize(new {kind="start",call=n,utc=Files.Now(),image=index}));
                    Verdict result=null;
                    string exception=null;
                    var timer=Stopwatch.StartNew();
                    try { result=inspect(buffer[index],plan.Images[index]); }
                    catch (Exception ex) { exception=ex.GetType().FullName+": "+ex.Message; }
                    timer.Stop();
                    log.WriteLine(Files.Json.Serialize(new {kind="end",call=n,utc=Files.Now(),ms=timer.Elapsed.TotalMilliseconds,result,exception}));
                    if (n%1000==0 || n==lane.Calls) SampleResources(process,resources,n);
                }
                File.WriteAllText(Path.Combine(dir,"finished"),Files.Now());
            }
        }

        static string Hex(byte[] hash)=>BitConverter.ToString(hash).Replace("-","");

        static void SampleResources(Process process, StreamWriter target, int completed)
        {
            process.Refresh();
            target.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2},{3}",
                completed,Files.Now(),process.PrivateMemorySize64,process.HandleCount));
        }
    }
}
