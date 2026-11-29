using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace AoiEndurance
{
    internal static class Program
    {
        static int Main(string[] args)
        {
            try
            {
                if (args.Length<2 || args.Length>3)
                    throw new ArgumentException("DllEndurance.exe <plan.json> <new-output-folder> [authenticated-worker.exe]");
                var plan=Plan.Load(args[0]);
                if ((plan.Provider=="VisionAuto") != (args.Length==3))
                    throw new ArgumentException("VisionAuto requires the authenticated template worker. Fixture uses its own worker.");
                string worker=plan.Provider=="Fixture" ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"FixtureWorker.exe") : Path.GetFullPath(args[2]);
                if (!File.Exists(worker)) throw new FileNotFoundException("Worker missing",worker);
                var dir=Path.GetFullPath(args[1]);
                if (Directory.Exists(dir)) throw new IOException("Choose a new run folder: "+dir);
                Directory.CreateDirectory(dir);
                using (var claim=new FileStream(Path.Combine(dir,"run.lock"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    Files.Save(Path.Combine(dir,"plan.json"),plan);
                    var start=new ProcessStartInfo(worker){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(worker)};
                    start.EnvironmentVariables[Worker.RunFolderVariable]=dir;
                    string started=Files.Now();
                    Console.WriteLine("Run: "+dir);
                    Lane stalled=null;
                    var lanes=plan.Lanes(dir);
                    long peakBytes=0;
                    int exitCode;
                    using (var child=Process.Start(start))
                    {
                        try
                        {
                            // A flushed start/end changes file length even if Windows caches its mtime.
                            var watches=lanes.Select(l=>new ProgressWatch(l)).ToArray();
                            using(var samples=Files.Journal(Path.Combine(dir,"worker-memory.csv")))
                            {
                                samples.WriteLine("utc,private_bytes");
                                while (!child.WaitForExit(100))
                                {
                                    child.Refresh();
                                    try
                                    {
                                        long bytes=child.PrivateMemorySize64;
                                        peakBytes=Math.Max(peakBytes,bytes);
                                        samples.WriteLine(Files.Now()+","+bytes);
                                    }
                                    catch(InvalidOperationException) when(child.HasExited){break;}
                                    catch(Win32Exception) when(child.HasExited){break;}
                                    var idle=watches.FirstOrDefault(w=>w.Stalled(plan.AbortAfterMs));
                                    if(idle!=null)
                                    {
                                        if(StopOwnedWorker(child))stalled=idle.Lane;
                                        break;
                                    }
                                }
                            }
                            child.WaitForExit();
                            exitCode=child.ExitCode;
                        }
                        finally
                        {
                            if (StopOwnedWorker(child)) child.WaitForExit();
                        }
                    }
                    return Report.Write(dir,plan,lanes,started,Files.Now(),exitCode,stalled,peakBytes);
                }
            }
            catch(Exception ex){Console.Error.WriteLine(ex.Message);return 3;}
        }

        sealed class ProgressWatch
        {
            internal readonly Lane Lane;
            readonly FileInfo journal;
            readonly Stopwatch idle=Stopwatch.StartNew();
            long previous=-1;
            bool complete;
            internal ProgressWatch(Lane lane)
            {
                Lane=lane;journal=new FileInfo(Path.Combine(lane.Directory,"calls.jsonl"));
            }
            internal bool Stalled(int limit)
            {
                if(complete)return false;
                journal.Refresh();
                long length=journal.Exists?journal.Length:0;
                if(length!=previous){previous=length;idle.Restart();return false;}
                complete=File.Exists(Path.Combine(Lane.Directory,"finished"));
                return !complete && idle.ElapsedMilliseconds>=(length==0?Math.Max(120000,limit):limit);
            }
        }

        static bool StopOwnedWorker(Process child)
        {
            if(child.HasExited)return false;
            try { child.Kill();return true; }
            catch(InvalidOperationException) when(child.HasExited){return false;}
            catch(Win32Exception) when(child.HasExited){return false;}
        }
    }
}
