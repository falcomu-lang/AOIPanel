using System.Collections.Generic;
using System.Linq;

namespace AoiStation
{
    // A frame-only adapter returns Reply.Outcome instead of localized product regions.
    public interface IFrameDetector : IDetector {}

    public class FrameOutcome
    {
        public bool Pass {get;set;}
        public string Grade {get;set;}
        public string Error {get;set;}
        public int ObjectCount {get;set;}
        public double ElapsedMs {get;set;}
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
        public string Verdict {get {return Outcome.Pass && string.IsNullOrEmpty(Outcome.Error)?"OK":"NG";}}
        public override string ToString()
        {
            return string.Format("幅 {0}　行 {1}–{2}　{3}　Grade {4}　缺陷 {5}　{6:0.##} ms　Pass {8}　Error {7}",
                Frame,SendStart,SendStart+Height-1,Verdict,Outcome.Grade??"—",Outcome.Defects.Count,Outcome.ElapsedMs,string.IsNullOrEmpty(Outcome.Error)?"—":Outcome.Error,Outcome.Pass);
        }
        internal static FrameInspection From(Job job,FrameOutcome outcome,string failure)
        {
            if(failure==null && outcome==null)failure="缺少逐幅結果";
            if(failure==null && string.IsNullOrEmpty(outcome.Error) &&
                !(new[]{"OK","WARN","NG","REVIEW"}.Contains(outcome.Grade)))failure="未知檢測 Grade："+outcome.Grade;
            if(failure==null && (outcome.Defects==null || outcome.Defects.Any(d=>d?.Bounds==null || !d.Bounds.Inside(job.Pixels.Width,job.Pixels.Height))))
                failure=string.IsNullOrEmpty(outcome.Error)?"缺陷範圍無效":outcome.Error;
            return new FrameInspection {Frame=job.Frame,RawStart=job.RawStart,SendStart=job.SendStart,Height=job.Pixels.Height,
                Outcome=failure==null?Json.Copy(outcome):new FrameOutcome {Error=failure,Grade=outcome?.Grade}};
        }
    }
}
