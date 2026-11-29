using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;

// Test assembly only. Its counter belongs to the instance, not the caller or test plan.
namespace VisionAutoIntegration
{
    public sealed class InspectOutcome
    {
        public bool Pass;
        public string Grade,Error;
    }

    public sealed class Inspector
    {
        [ThreadStatic] static int camera,slot,limit;
        static int constructed,active,peak;
        static readonly int[] busyCameras=new int[3],peakCameras=new int[3];
        static readonly List<Inspector> instances=new List<Inspector>();
        static Barrier probe;
        int calls,busy;
        readonly int owner=Thread.CurrentThread.ManagedThreadId;
        readonly string prefix;
        readonly int cameraId,slotId;
        readonly bool checkPixels,probeFirst;
        readonly long okSum,ngSum;
        readonly Dictionary<string,string> injections;
        // Used only by the isolated station fixture, on entry inside the DLL.
        public Action BeforeInspection {get;set;}
        public static void Fault(string mode)
        {
            if(mode=="hang")Thread.Sleep(Timeout.Infinite);
            else if(mode=="crash")Environment.FailFast("AOI isolated fixture crash");
            else throw new InvalidDataException("Unknown fault.");
        }
        public static string CoreVersion => "EnduranceFixture/1";
        public Inspector(string recipePath,string device="Cpu")
        {
            if (Interlocked.Increment(ref constructed)>Math.Max(1,limit)) throw new InvalidOperationException("Excess fixture instances.");
            injections=new JavaScriptSerializer().Deserialize<Dictionary<string,string>>(File.ReadAllText(recipePath));
            cameraId=Math.Max(1,camera);
            slotId=Math.Max(1,slot);
            prefix="C"+cameraId+"I"+slotId+"/";
            instances.Add(this); // Serialized factory construction. Read after all workers exit.
            checkPixels=injections.ContainsKey("okSum");
            if(checkPixels){okSum=long.Parse(injections["okSum"]);ngSum=long.Parse(injections["ngSum"]);}
            probeFirst=injections.ContainsKey("probeFirst");
            if(probeFirst && probe==null)probe=new Barrier(limit); // Factory construction is serialized.
        }

        public static void AssignLane(int cam,int inspector,int count){camera=cam;slot=inspector;limit=count;}

        static void Peak(ref int maximum,int value)
        {
            int prior;
            do { prior=Volatile.Read(ref maximum);if(value<=prior)return; }
            while(Interlocked.CompareExchange(ref maximum,value,prior)!=prior);
        }

        public static void SaveCounters(string dir)
        {
            File.WriteAllText(Path.Combine(dir,"fixture-counters.json"),new JavaScriptSerializer().Serialize(
                new {constructed,peak,peakCameras,active,lanes=instances.ConvertAll(i=>new {camera=i.cameraId,slot=i.slotId,calls=i.calls})}));
        }

        public InspectOutcome InspectRaw(byte[] pixels,int width,int height,int stride,int channels=1)
        {
            if(Thread.CurrentThread.ManagedThreadId!=owner || Interlocked.Exchange(ref busy,1)!=0)
                throw new InvalidOperationException("Inspector thread ownership violation.");
            Peak(ref peak,Interlocked.Increment(ref active));
            Peak(ref peakCameras[cameraId-1],Interlocked.Increment(ref busyCameras[cameraId-1]));
            try{return InspectPixels(pixels);}
            finally{Interlocked.Decrement(ref busyCameras[cameraId-1]);Interlocked.Decrement(ref active);Volatile.Write(ref busy,0);}
        }

        InspectOutcome InspectPixels(byte[] pixels)
        {
            int n=++calls;
            BeforeInspection?.Invoke();
            if(n==1 && probeFirst && !probe.SignalAndWait(5000))throw new TimeoutException("Overlap probe failed.");
            bool pass=pixels[0]==1;
            if(checkPixels)
            {
                long sum=0;
                foreach(byte pixel in pixels)sum+=pixel;
                if(sum!=(pass?okSum:ngSum))throw new InvalidDataException("Input checksum mismatch.");
            }
            string error="";
            string number=n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (injections.TryGetValue(prefix+number,out string action) || injections.TryGetValue(number,out action))
            {
                switch (action)
                {
                    case "error": error="Injected error at "+n; break;
                    case "throw": throw new InvalidOperationException("Injected exception at "+n);
                    case "flip": pass=!pass; break;
                    case "slow": Thread.Sleep(500); break;
                    case "slow-error": Thread.Sleep(500); error="Injected late error at "+n; break;
                    case "exit": Environment.Exit(73); break;
                    case "hang": Thread.Sleep(Timeout.Infinite); break;
                    default: throw new InvalidDataException("Unknown fixture action.");
                }
            }
            return new InspectOutcome{Pass=pass,Grade=pass?"OK":"NG",Error=error};
        }
    }
}
