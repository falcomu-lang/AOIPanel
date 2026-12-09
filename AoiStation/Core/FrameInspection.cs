using System;
using System.Collections.Generic;
using System.Linq;

namespace AoiStation
{
    // A frame-only adapter returns Reply.Outcome instead of localized product regions.
    public interface IFrameDetector : IDetector {}
    // This adapter can run entirely inside the station's isolated inspection worker.
    public interface IIsolatedFrameDetector : IFrameDetector {}
    public interface IDetectorDeployment { bool SimulationOnly {get;} }

    internal static class DetectorDeployment
    {
        // Older VisionAuto SDK adapters predate the capability and report STUB in their version.
        internal static bool IsSimulationOnly(IDetector detector) =>
            detector is IDetectorDeployment deployment ? deployment.SimulationOnly :
            detector?.Version?.IndexOf("STUB",StringComparison.OrdinalIgnoreCase)>=0;
    }

    public class FrameOutcome
    {
        public bool Pass {get;set;}
        public string Grade {get;set;}
        public string Error {get;set;}
        public int ObjectCount {get;set;}
        public double ElapsedMs {get;set;}
        public string AoiResultJson {get;set;}
        // Coordinates are local to the submitted image, including its overlap.
        public List<Defect> Defects {get;set;}=new List<Defect>();
    }
    public class FrameInspection
    {
        public int Frame {get;set;}
        public int RawStart {get;set;}
        public int SendStart {get;set;}
        public int Height {get;set;}
        public FrameOutcome Outcome {get;set;}
        // Recorded at inspection time. Historical trays retain the contract in force when acquired.
        public string PassGradeConflict {get;set;}
        // Persist the disposition separately: older trays already recorded conflicts as diagnostics.
        public bool NeedsGradeReview {get;set;}
        public string Verdict {get {return !NeedsGradeReview && Outcome.Pass && string.IsNullOrEmpty(Outcome.Error)?"OK":"NG";}}
        internal string DisplayVerdict=>NeedsGradeReview?"NG（待複判）":Verdict;
        public override string ToString()
        {
            return string.Format("幅 {0}　行 {1}–{2}　{3}　Grade {4}　缺陷 {5}　{6:0.##} ms　Pass {8}　Error {7}",
                Frame,SendStart,SendStart+Height-1,DisplayVerdict,Outcome.Grade??"—",Outcome.Defects.Count,Outcome.ElapsedMs,string.IsNullOrEmpty(Outcome.Error)?"—":Outcome.Error,Outcome.Pass)
                +(NeedsGradeReview?"　"+PassGradeConflict:"");
        }
        internal static FrameInspection From(Job job,FrameOutcome outcome,string failure)
        {
            if(failure==null && outcome==null)failure="缺少逐幅結果";
            if(failure==null && string.IsNullOrEmpty(outcome.Error) &&
                !(new[]{"OK","WARN","NG","REVIEW"}.Contains(outcome.Grade)))failure="未知檢測 Grade："+outcome.Grade;
            if(failure==null && (outcome.Defects==null || outcome.Defects.Any(d=>d?.Bounds==null || !d.Bounds.Inside(job.Pixels.Width,job.Pixels.Height))))
                failure=string.IsNullOrEmpty(outcome.Error)?"缺陷範圍無效":outcome.Error;
            bool conflict=failure==null && ((outcome.Pass && outcome.Grade=="NG") || (!outcome.Pass && outcome.Grade=="OK"));
            return new FrameInspection {Frame=job.Frame,RawStart=job.RawStart,SendStart=job.SendStart,Height=job.Pixels.Height,
                NeedsGradeReview=conflict,PassGradeConflict=conflict
                    ?"DLL 回傳矛盾：Pass="+(outcome.Pass?"true":"false")+"、Grade="+outcome.Grade:null,
                Outcome=failure==null?Json.Copy(outcome):new FrameOutcome {Error=failure,Grade=outcome?.Grade,AoiResultJson=outcome?.AoiResultJson}};
        }
    }
}
