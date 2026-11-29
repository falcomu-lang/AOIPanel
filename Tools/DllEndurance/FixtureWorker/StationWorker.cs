using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using AoiStation;
using VisionAutoIntegration;

internal static class StationWorker
{
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint flags);
    internal static int Run(int ownerPid)
    {
        SetErrorMode(3); // Suppress Windows fault dialogs in the disposable child.
        using(var owner=Process.GetProcessById(ownerPid))
        using(var input=new BinaryReader(Console.OpenStandardInput()))
        using(var output=new BinaryWriter(Console.OpenStandardOutput()))
        {
            owner.EnableRaisingEvents=true;
            owner.Exited+=(s,e)=>Environment.Exit(0);
            if(owner.HasExited)return 0;
            var inspector=new Inspector(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"station-fixture.json"));
            var json=new JavaScriptSerializer();
            string fault=Environment.GetEnvironmentVariable("AOI_FIXTURE_FAULT");
            string trace=Environment.GetEnvironmentVariable("AOI_FIXTURE_TRACE");
            int pid=Process.GetCurrentProcess().Id;
            string metrics=Environment.GetEnvironmentVariable("AOI_FIXTURE_METRICS");
            if(metrics!=null)File.WriteAllText(Path.Combine(metrics,pid+".worker"),ownerPid.ToString());
            output.Write(FrameProcessWire.Version);output.Flush();
            while(true)
            {
                string key;
                try {key=FrameProcessWire.ReadText(input,1024);}
                catch(EndOfStreamException){return 0;} // Owner closed stdin between frames.
                string recipeHash=FrameProcessWire.ReadText(input,256);
                int camera=input.ReadInt32(),frame=input.ReadInt32();
                int width=input.ReadInt32(),height=input.ReadInt32(),stride=input.ReadInt32(),channels=input.ReadInt32();
                if(width<1 || height<1 || (channels!=1 && channels!=3) || stride!=checked(width*channels) || recipeHash.Length==0)
                    throw new InvalidDataException("Invalid fixture request");
                int count=checked(stride*height);
                var pixels=input.ReadBytes(count);
                long received=Stopwatch.GetTimestamp();
                if(pixels.Length!=count)throw new EndOfStreamException();
                if(metrics!=null)File.AppendAllText(Path.Combine(metrics,pid+".received"),key+","+count+","+received+Environment.NewLine);
                inspector.BeforeInspection=()=>{
                    if(trace==null)return;
                    File.AppendAllText(Path.Combine(trace,pid+".log"),DateTime.UtcNow.ToString("o")+" "+key+Environment.NewLine);
                    if(frame==1)
                    {
                        File.WriteAllText(Path.Combine(trace,"cam-"+camera+".ready"),pid.ToString());
                        if(!SpinWait.SpinUntil(()=>Directory.GetFiles(trace,"cam-*.ready").Length==3,8000))
                            throw new TimeoutException("Three-camera overlap probe failed.");
                    }
                    if(camera!=2 || frame!=39 || string.IsNullOrEmpty(fault))return;
                    string claim=Path.Combine(trace,"injected.txt");
                    try
                    {
                        using(var marker=new StreamWriter(new FileStream(claim,FileMode.CreateNew,FileAccess.Write,FileShare.Read)))
                            marker.WriteLine(pid+" "+key+" "+fault);
                    }
                    catch(IOException) when(File.Exists(claim)){return;}
                    Inspector.Fault(fault);
                };
                var result=inspector.InspectRaw(pixels,width,height,stride,channels);
                FrameProcessWire.WriteText(output,json.Serialize(new {Key=key,Outcome=new {result.Grade,result.Pass,result.Error}}));
                output.Flush();
            }
        }
    }
}
