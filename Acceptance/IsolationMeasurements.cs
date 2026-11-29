using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void OfferAtCadence(StationControls ui,string dir,string fault)
        {
            var trigger=(InvokePattern)ui.Id("TriggerButton").GetCurrentPattern(InvokePattern.Pattern);
            using(var file=File.CreateText(Path.Combine(dir,"offers.csv")))
            {
                file.AutoFlush=true;
                file.WriteLine("external,due_ms,dispatch_ms,utc");
                var clock=Stopwatch.StartNew();
                for(int i=0;i<3;i++)
                {
                    string external=(char)('A'+i)+"-"+fault;
                    long due=12000L*i;
                    if(i>0)
                    {
                        Thread.Sleep((int)Math.Max(0,due-1500-clock.ElapsedMilliseconds));
                        ui.Set("ExternalId",external);
                        Thread.Sleep((int)Math.Max(0,due-clock.ElapsedMilliseconds));
                    }
                    long dispatch=clock.ElapsedMilliseconds;
                    file.WriteLine("{0},{1},{2},{3:o}",external,due,dispatch,DateTimeOffset.UtcNow);
                    trigger.Invoke(); // A single offer at the deadline, with no readiness wait or retry.
                    Check(Math.Abs(dispatch-due)<500,"scheduled offer outside 500 ms");
                }
            }
        }
        static void VerifyCadence(Archive archive,string dir,string fault,Tray[] trays)
        {
            var events=File.ReadAllLines(Path.Combine(archive.Root,"events.jsonl")).Select(Json.Read<Dictionary<string,string>>).ToArray();
            var accepted=trays.Select(t=>DateTimeOffset.Parse(events.Single(e=>e["tray"]==t.Id && e["message"]=="收到共用觸發 "+t.External)["at"])).ToArray();
            using(var rows=File.CreateText(Path.Combine(dir,"cadence.csv")))
            {
                rows.WriteLine("external,tray,accepted,interval_ms,published");
                for(int i=0;i<trays.Length;i++)
                {
                    double gap=i==0?0:(accepted[i]-accepted[i-1]).TotalMilliseconds;
                    string published=events.Single(e=>e["tray"]==trays[i].Id && e["message"]=="已保存")["at"];
                    rows.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2:o},{3:F3},{4}",trays[i].External,trays[i].Id,accepted[i],gap,published));
                    if(i>0)Check(Math.Abs(gap-12000)<500,"actual trigger interval "+gap);
                }
            }
            if(fault=="hang")
            {
                var timeout=trays[0].Cameras.Single(c=>c.Id==2).InspectionSchedule.Single(s=>s.Frame==39).FinishedUtc.Value;
                Check(trays[1].Cameras.All(c=>c.InspectionSchedule.Single(s=>s.Frame==1).FinishedUtc<timeout),"B did not process images during A hang");
            }
        }

        sealed class IsolationMemory:IDisposable
        {
            readonly ManualResetEventSlim stop=new ManualResetEventSlim(false);
            readonly Task sampler;
            internal IsolationMemory(Process app,string trace,string dir,string workerName="FixtureWorker")
            {
                sampler=Task.Factory.StartNew(()=>Sample(app.Id,trace,dir,workerName),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            }
            void Sample(int owner,string trace,string dir,string workerName)
            {
                var clock=Stopwatch.StartNew();
                using(var parent=Process.GetProcessById(owner))
                using(var csv=File.CreateText(Path.Combine(dir,"memory.csv")))
                {
                    csv.WriteLine("ms,utc,station_private,workers_private,group_private,station_ws,workers_ws,group_ws,live_workers");
                    do
                    {
                        parent.Refresh();
                        if(parent.HasExited)break;
                        long childPrivate=0,childWs=0;
                        int count=0;
                        foreach(var path in Directory.GetFiles(trace,"*.worker"))
                        {
                            int pid=int.Parse(Path.GetFileNameWithoutExtension(path));
                            try
                            {
                                using(var child=Process.GetProcessById(pid))
                                {
                                    if(child.HasExited || child.ProcessName!=workerName)continue;
                                    long bytes=child.PrivateMemorySize64,ws=child.WorkingSet64;
                                    childPrivate+=bytes;childWs+=ws;count++;
                                }
                            }
                            catch(ArgumentException){} // Worker already exited.
                            catch(InvalidOperationException){}
                        }
                        long main=parent.PrivateMemorySize64,mainWs=parent.WorkingSet64;
                        csv.WriteLine("{0},{1:o},{2},{3},{4},{5},{6},{7},{8}",clock.ElapsedMilliseconds,DateTimeOffset.UtcNow,
                            main,childPrivate,main+childPrivate,mainWs,childWs,mainWs+childWs,count);
                    }while(!stop.Wait(100));
                }
            }
            internal void Finish(){stop.Set();sampler.GetAwaiter().GetResult();}
            public void Dispose(){try{Finish();}finally{stop.Dispose();}}
        }
        static void VerifyTransfers(string trace,string dir,string[] keys)
        {
            var received=Directory.GetFiles(trace,"*.received").SelectMany(path=>File.ReadAllLines(path)
                .Select(line=>new {pid=Path.GetFileNameWithoutExtension(path),parts=line.Split(',')})).ToDictionary(r=>r.parts[0]);
            var times=new List<double>();
            var seen=new HashSet<string>();
            using(var file=File.CreateText(Path.Combine(dir,"transfers.csv")))
            {
                file.WriteLine("job,worker_pid,bytes,send_tick,flush_tick,received_tick,qpc_hz,delivery_ms,write_ms");
                foreach(var path in Directory.GetFiles(trace,"*.sent"))
                foreach(var line in File.ReadAllLines(path))
                {
                    var s=line.Split(',');var r=received[s[0]];
                    long start=long.Parse(s[2]),flush=long.Parse(s[3]),end=long.Parse(r.parts[2]);
                    int frame=int.Parse(s[0].Split('/')[2]);
                    Check(seen.Add(s[0]) && s[1]==r.parts[1] && int.Parse(s[1])==16384*(frame==1?500:550) &&
                        r.pid==Path.GetFileNameWithoutExtension(path) && end>=start && flush>=start,"IPC transfer mismatch "+s[0]);
                    double ms=(end-start)*1000.0/Stopwatch.Frequency;
                    times.Add(ms);
                    file.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2},{3},{4},{5},{6},{7:F6},{8:F6}",
                        s[0],r.pid,s[1],start,flush,end,Stopwatch.Frequency,ms,(flush-start)*1000.0/Stopwatch.Frequency));
                }
            }
            Check(received.Count==keys.Length && seen.SetEquals(keys),"IPC sample loss");
            times.Sort();
            double median=times[(int)Math.Ceiling(times.Count*.5)-1],p95=times[(int)Math.Ceiling(times.Count*.95)-1];
            var memory=File.ReadLines(Path.Combine(dir,"memory.csv")).Skip(1).Select(s=>s.Split(',')).ToArray();
            Check(memory.Length>=2 && memory.Max(s=>int.Parse(s[8]))>=3,"missing three-camera memory samples");
            long main=memory.Max(s=>long.Parse(s[2])),workers=memory.Max(s=>long.Parse(s[3])),group=memory.Max(s=>long.Parse(s[4]));
            using(var summary=File.CreateText(Path.Combine(dir,"metrics-summary.csv")))
            {
                summary.WriteLine("case,transfers,p50_ms,p95_ms,max_ms,station_peak_private_bytes,workers_peak_private_bytes,group_peak_private_bytes,memory_samples");
                summary.WriteLine(string.Format(CultureInfo.InvariantCulture,"{0},{1},{2:F6},{3:F6},{4:F6},{5},{6},{7},{8}",
                    Path.GetFileName(dir),times.Count,median,p95,times.Last(),main,workers,group,memory.Length));
            }
            Console.WriteLine("IPC {0}: n={1}, p50={2:F2} ms, p95={3:F2} ms, max={4:F2} ms; sampled group peak {5:F1} MiB",
                Path.GetFileName(dir),times.Count,median,p95,times.Last(),group/1048576.0);
        }
    }
}
