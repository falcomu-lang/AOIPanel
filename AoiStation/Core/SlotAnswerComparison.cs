using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AoiStation
{
    public sealed class SlotAnswers
    {
        public int Version {get;set;}
        public int Camera {get;set;}
        public string PixelSha256 {get;set;}
        public AnswerCell[] Slots {get;set;}
    }
    public sealed class AnswerCell
    {
        public int Row {get;set;}
        public int Column {get;set;}
        public string Grade {get;set;}
        public AnswerDefect[] Defects {get;set;}
    }
    public sealed class AnswerDefect
    {
        public string Id {get;set;}
        public string Kind {get;set;}
        public Box Bounds {get;set;}
    }
    internal sealed class AnswerFinding
    {
        internal string Status,Label;
        internal Box Bounds;
        public override string ToString()=>Status+"　"+Label+"　TIFF ("+Bounds.X+", "+Bounds.Y+")　"+Bounds.W+" × "+Bounds.H;
    }
    internal sealed class ComparedSlot
    {
        internal Slot Actual;
        internal AnswerCell Expected;
        internal readonly List<AnswerFinding> Findings=new List<AnswerFinding>();
        public override string ToString()=>"CAM "+Actual.Camera+"　第 "+Actual.Column+" 列、第 "+Actual.Row+" 行　預期 "+
            Expected.Defects.Length+"／"+Expected.Grade+"　實際 "+Actual.Defects.Count+"／"+Actual.State+"　"+
            (Actual.State==Expected.Grade && Findings.All(f=>f.Status=="相符")?"相符":"有差異");
    }
    public partial class Archive
    {
        static void ValidateAnswers(SlotAnswers file,StandardSample sample,Tray source)
        {
            if(file==null || file.Version!=1 || file.Slots==null || file.Slots.Length==0 ||
                !sample.Pixels.TryGetValue(file.Camera.ToString(),out var hash) ||
                !string.Equals(hash,file.PixelSha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("逐片答案的格式、相機或 TIFF 像素指紋與標準樣本不符");
            var cam=source.Cameras.Single(c=>c.Id==file.Camera);
            var cells=new HashSet<Tuple<int,int>>();
            var locations=new HashSet<Tuple<string,int,int,int,int>>();
            foreach(var s in file.Slots)
            {
                if(s==null || !cells.Add(Tuple.Create(s.Row,s.Column)) || !source.Slots.Any(v=>v.Camera==file.Camera && v.Row==s.Row && v.Column==s.Column) ||
                    s.Grade!="OK" && s.Grade!="NG" || s.Defects==null)
                    throw new InvalidDataException("答案的片位、預期 OK／NG 或缺陷清單無效");
                var ids=new HashSet<string>(StringComparer.Ordinal);
                foreach(var d in s.Defects)
                    if(d==null || string.IsNullOrWhiteSpace(d.Kind) || string.IsNullOrWhiteSpace(d.Id) || !ids.Add(d.Id) ||
                        d.Bounds==null || !d.Bounds.Inside(cam.Width,source.Config.TotalLines) || !locations.Add(BoxKey(d.Kind,d.Bounds)))
                        throw new InvalidDataException("答案缺陷的類型、編號或 TIFF 座標無效，或同類答案框完全重合而無法區分");
            }
        }
        internal void ImportAnswers(string id,string path)
        {
            var file=Json.Load<SlotAnswers>(path);
            var sample=LoadSample(id);var source=Read(id);
            ValidateAnswers(file,sample,source);
            using(var guard=new FileStream(FileFor(id,"review.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None))
                Publish(FileFor(id,"slot-answers-CAM"+file.Camera+".json"),file);
        }
        sealed class ObservedBox
        {
            internal Slot Owner;
            internal Defect Defect;
            internal Box Box;
            internal bool Used;
        }
        static Box ObservedBounds(Defect d,Dictionary<string,ContourSubmission> submissions)
        {
            Box result=null;
            foreach(var s in d.Sources??Enumerable.Empty<DefectSource>())
            {
                if(!submissions.TryGetValue(s.JobKey,out var entry))return d.Bounds;
                var outline=DefectContours.UniqueOutline(s,entry);
                if(outline==null)return d.Bounds;
                int x=(int)Math.Floor(outline.Points.Min(p=>p.X)),y=(int)Math.Floor(outline.Points.Min(p=>p.Y));
                var b=new Box{X=x,Y=y+s.SendStart,W=(int)Math.Ceiling(outline.Points.Max(p=>p.X))-x,H=(int)Math.Ceiling(outline.Points.Max(p=>p.Y))-y};
                if(result!=null && !SameBox(result,b))return d.Bounds;
                result=b;
            }
            return result??d.Bounds;
        }
        static bool SameBox(Box a,Box b)=>a.X==b.X && a.Y==b.Y && a.W==b.W && a.H==b.H;
        static Tuple<string,int,int,int,int> BoxKey(string kind,Box box)=>Tuple.Create(kind,box.X,box.Y,box.W,box.H);
        internal List<ComparedSlot> CompareSlotAnswers(string sampleId,string runId)
        {
            var sample=LoadSample(sampleId);var source=Read(sampleId);var run=Read(runId);
            ValidateVersion(sample,source,run);
            if(run.CaptureOnly || run.FrameOnly)throw new InvalidDataException("此版本只有取像或逐幅結果，請選逐片檢測版本");
            var result=new List<ComparedSlot>();
            foreach(var cam in run.Cameras)
            {
                string path=FileFor(sampleId,"slot-answers-CAM"+cam.Id+".json");
                if(!File.Exists(path))continue;
                var answers=Json.Load<SlotAnswers>(path);ValidateAnswers(answers,sample,source);
                if(answers.Camera!=cam.Id)throw new InvalidDataException("答案相機不符");
                var subs=(cam.ContourSubmissions??new List<ContourSubmission>()).ToDictionary(s=>s.JobKey);
                var slots=run.Slots.Where(s=>s.Camera==cam.Id).ToList();
                var observed=slots.SelectMany(s=>s.Defects.Select(d=>new ObservedBox{Owner=s,Defect=d,Box=ObservedBounds(d,subs)})).ToList();
                var indexed=observed.Where(o=>o.Defect.AmbiguousObservations==null).ToLookup(o=>BoxKey(o.Defect.Kind,o.Box));
                var rows=new Dictionary<Slot,ComparedSlot>();
                var missing=new List<KeyValuePair<ComparedSlot,AnswerDefect>>();
                foreach(var cell in answers.Slots)
                {
                    var actual=slots.SingleOrDefault(s=>s.Row==cell.Row && s.Column==cell.Column);
                    if(actual==null)throw new InvalidDataException("執行版本缺少答案片位");
                    var row=new ComparedSlot{Actual=actual,Expected=cell};rows.Add(actual,row);result.Add(row);
                    foreach(var target in cell.Defects)
                    {
                        var hit=indexed[BoxKey(target.Kind,target.Bounds)].FirstOrDefault(o=>!o.Used && o.Owner==actual);
                        if(hit==null){missing.Add(new KeyValuePair<ComparedSlot,AnswerDefect>(row,target));continue;}
                        hit.Used=true;
                        row.Findings.Add(new AnswerFinding{Status="相符",Label=target.Id+" "+target.Kind,Bounds=target.Bounds});
                    }
                }
                // Match correct ownership first; each actual observation can satisfy one answer only.
                foreach(var pair in missing)
                {
                    var row=pair.Key;var target=pair.Value;
                    var other=indexed[BoxKey(target.Kind,target.Bounds)].Where(o=>!o.Used && o.Owner!=row.Actual).Take(2).ToArray();
                    var item=new AnswerFinding{Status="漏檢",Label=target.Id+" "+target.Kind,Bounds=target.Bounds};
                    if(other.Length==1)
                    {
                        var o=other[0];o.Used=true;
                        item.Status="歸錯片位";item.Label+=" → 第 "+o.Owner.Column+" 列、第 "+o.Owner.Row+" 行";
                        if(rows.TryGetValue(o.Owner,out var dest))dest.Findings.Add(item);
                    }
                    row.Findings.Add(item);
                }
                foreach(var o in observed.Where(o=>!o.Used))
                    if(rows.TryGetValue(o.Owner,out var row))row.Findings.Add(new AnswerFinding{
                        Status=o.Defect.AmbiguousObservations==null?"多檢":"待複核",Label=o.Defect.Kind,Bounds=o.Box});
            }
            if(result.Count==0)throw new InvalidDataException("請先匯入此標準樣本的逐片答案 JSON");
            return result;
        }
    }
}
