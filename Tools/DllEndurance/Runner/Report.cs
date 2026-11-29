using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AoiEndurance
{
    internal sealed class Event
    {
        public string kind {get;set;}
        public int call {get;set;}
        public string utc {get;set;}
        public int image {get;set;}
        public double ms {get;set;}
        public Verdict result {get;set;}
        public string exception {get;set;}
    }

    internal static class Report
    {
        sealed class Totals
        {
            public int camera,slot,planned,attempted,finished,abnormal,longestConsecutive;
            public string instanceId;
            public double dllMs;
            public bool completed;
        }

        internal static int Write(string dir,Plan plan,Lane[] lanes,string started,string observed,int exitCode,Lane stalled,long peakBytes)
        {
            if(plan.InspectorsPerCamera==0)
            {
                var one=WriteLane(lanes[0],plan,started,observed,exitCode,stalled,null);
                return !one.completed?3:one.abnormal>0?2:0;
            }
            Totals[] counts;
            using(var all=Files.Journal(Path.Combine(dir,"anomalies.jsonl")))
                counts=lanes.Select(l=>WriteLane(l,plan,started,observed,exitCode,stalled,all)).ToArray();
            int attempts=counts.Sum(l=>l.attempted), abnormal=counts.Sum(l=>l.abnormal);
            string timing=Path.Combine(dir,"timing.json");
            double? seconds=File.Exists(timing)?Files.Json.Deserialize<Dictionary<string,double>>(File.ReadAllText(timing))["seconds"]:(double?)null;
            bool complete=exitCode==0 && stalled==null && counts.All(l=>l.completed) && seconds>0;
            Files.Save(Path.Combine(dir,"summary.json"),new {provider=plan.Provider,startedUtc=started,exitObservedUtc=observed,
                planned=plan.Calls,attempted=attempts,finished=counts.Sum(l=>l.finished),abnormal,
                abnormalPercent=attempts==0?(decimal?)null:100m*abnormal/attempts,completed=complete,
                inspectorsPerCamera=plan.InspectorsPerCamera,lanes=counts,seconds,callsPerSecond=counts.Sum(l=>l.finished)/seconds,
                sampledPeakPrivateBytes=peakBytes,workerExitCode=exitCode,watchdogStops=stalled==null?0:1,
                unexpectedWorkerExits=stalled==null && !complete && counts.Any(l=>l.instanceId!=null)?1:0});
            Console.WriteLine("{0} inspectors: {1}/{2} attempts, {3} anomalies, {4:F2} s",lanes.Length,attempts,plan.Calls,abnormal,seconds);
            return !complete?3:abnormal>0?2:0;
        }

        static Totals WriteLane(Lane lane, Plan plan, string started, string observed, int exitCode,Lane stalled,StreamWriter combined)
        {
            string dir=lane.Directory;
            Directory.CreateDirectory(dir);
            bool stopped=stalled!=null;
            string manifest=Path.Combine(dir,"instance.json");
            string instanceId=File.Exists(manifest)?(string)Files.Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(manifest))["instanceId"]:null;
            double dllMs=0;
            int attempts=0,ends=0,abnormal=0,streak=0,longest=0;
            var reasons=new Dictionary<string,int>();
            Event pending=null;
            object first=null,last=null;
            bool unexpected=exitCode!=0 && !stopped;
            string path=Path.Combine(dir,"calls.jsonl");
            using(var anomalies=Files.Journal(Path.Combine(dir,"anomalies.jsonl")))
            {
                Action<Event,List<string>> finish=(end,tags)=>{
                    if(tags.Count==0)streak=0;
                    else
                    {
                        abnormal++;
                        longest=Math.Max(longest,++streak);
                        foreach(string tag in tags)
                        {
                            reasons.TryGetValue(tag,out int previous);
                            reasons[tag]=previous+1;
                        }
                        var sample=plan.Images[pending.image];
                        string deadline=tags.Contains("Timeout") || tags.Contains("WatchdogTimeout") ?
                            DateTimeOffset.Parse(pending.utc).AddMilliseconds(plan.TimeoutMs).ToString("o"):null;
                        last=new {camera=lane.Camera,slot=lane.Slot,instanceId,call=pending.call,workloadId=lane.Offset+pending.call,
                            startUtc=pending.utc,observedUtc=end?.utc??observed,deadlineUtc=deadline,
                            returnedUtc=end?.utc,elapsedMs=end==null?(double?)null:end.ms,
                            image=sample.File,expectedPass=sample.ExpectedPass,expectedGrade=sample.ExpectedGrade,
                            result=end?.result,exception=end?.exception,reasons=tags};
                        if(first==null)first=last;
                        var line=Files.Json.Serialize(last);
                        anomalies.WriteLine(line);
                        combined?.WriteLine(line);
                    }
                    pending=null;
                };

                if(File.Exists(path))
                using(var input=File.OpenRead(path))
                using(var reader=new StreamReader(input))
                {
                    bool partial=false;
                    if(input.Length>0){input.Seek(-1,SeekOrigin.End);partial=input.ReadByte()!=10;input.Position=0;}
                    string line;
                    while((line=reader.ReadLine())!=null)
                    {
                        if(partial && reader.EndOfStream && (unexpected || stopped))break;
                        var e=Files.Json.Deserialize<Event>(line);
                        if(e==null || !DateTimeOffset.TryParse(e.utc,out _))throw new InvalidDataException("Invalid journal timestamp.");
                        if(e.kind=="start")
                        {
                            if(pending!=null || e.call!=attempts+1 || e.call>lane.Calls || e.image!=(lane.Offset+attempts)%plan.Images.Length)
                                throw new InvalidDataException("Unexpected call start or image at "+e.call);
                            attempts++;pending=e;
                        }
                        else
                        {
                            if(e.kind!="end" || pending==null || e.call!=pending.call)
                                throw new InvalidDataException("Unpaired completion "+e.call);
                            ends++;
                            dllMs+=e.ms;
                            var tags=new List<string>();
                            if(e.ms>=plan.TimeoutMs)tags.Add("Timeout");
                            if(e.exception!=null)tags.Add("Exception");
                            else if(e.result==null)tags.Add("NoResult");
                            else if(!string.IsNullOrEmpty(e.result.Error))tags.Add("DllError");
                            else if(e.result.Pass!=plan.Images[pending.image].ExpectedPass || e.result.Grade!=plan.Images[pending.image].ExpectedGrade)
                                tags.Add("VerdictMismatch");
                            finish(e,tags);
                        }
                    }
                }
                if(pending!=null)finish(null,new List<string>{stalled==lane?"WatchdogTimeout":stopped?"PeerWatchdogStop":"WorkerExit"});
            }
            bool complete=attempts==lane.Calls && ends==attempts && (combined!=null || (exitCode==0 && !stopped));
            decimal? rate=attempts==0?(decimal?)null:100m*abnormal/attempts;
            bool initialized=File.Exists(Path.Combine(dir,"instance.json"));
            Files.Save(Path.Combine(dir,"summary.json"),new {provider=plan.Provider,startedUtc=started,exitObservedUtc=observed,
                camera=lane.Camera,slot=lane.Slot,instanceId,planned=lane.Calls,attempted=attempts,finished=ends,abnormal,abnormalPercent=rate,longestConsecutive=longest,
                firstAnomaly=first,lastAnomaly=last,byReason=reasons,completed=complete,workerExitCode=exitCode,
                initialized,unexpectedWorkerExits=initialized && !complete && !stopped?1:0,watchdogStops=stalled==lane?1:0});
            if(combined==null)Console.WriteLine("Planned {0}, attempted {1}, finished {2}, abnormal {3}, rate {4}% (worker exit {5})",
                lane.Calls,attempts,ends,abnormal,rate,exitCode);
            return new Totals{camera=lane.Camera,slot=lane.Slot,instanceId=instanceId,planned=lane.Calls,attempted=attempts,
                finished=ends,abnormal=abnormal,longestConsecutive=longest,dllMs=dllMs,completed=complete};
        }
    }
}
