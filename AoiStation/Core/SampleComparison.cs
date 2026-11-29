using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AoiStation
{
    internal sealed class ComparisonFrame
    {
        internal int Camera,Frame,Raw,Start,Height;
        internal FrameInspection A,B;
        internal string AStatus,BStatus;
        internal bool Gap;
        internal string Difference;
        internal bool Different=>!string.IsNullOrEmpty(Difference);
        internal List<HumanMark> Human;
        internal static string Description(FrameInspection f,string status)
        {
            if(f==null)return status;
            return f.ToString()+"\n"+string.Join("\n",f.Outcome.Defects.Select(d=>
                d.Kind+"　原圖 ("+d.Bounds.X+", "+(d.Bounds.Y+f.SendStart)+")　"+d.Bounds.W+" × "+d.Bounds.H));
        }
        public override string ToString()=>string.Format("CAM {0}　幅 {1}　原幅起行 {2}　{3}行 {4}–{5}　重疊 {6} 行　{7} → {8}　{9}",
            Camera,Frame,Raw,Gap?"缺":"送檢",Start,Start+Height-1,Raw-Start,AStatus,BStatus,
            Different?Difference:A==null || B==null?"無可比判定":"相同");
    }

    public partial class Archive
    {
        static List<SpanRecord> CanonicalSpans(Tray tray,CameraRecord c)
        {
            var spans=new List<SpanRecord>();int cursor=0,h=tray.Config.FrameHeight;
            foreach(var s in c.Spans)
            {
                if(s.Start!=cursor || s.Count<1 || s.Frame!=cursor/h+1 || s.Count>h-cursor%h)
                    throw new InvalidDataException("相機行紀錄不連續");
                var prev=spans.LastOrDefault();
                if(prev!=null && prev.Frame==s.Frame && (prev.Issue==null)==(s.Issue==null))prev.Count+=s.Count;
                else spans.Add(new SpanRecord{Frame=s.Frame,Start=s.Start,Count=s.Count,Issue=s.Issue==null?null:"缺行"});
                cursor=checked(cursor+s.Count);
            }
            if(cursor!=tray.Config.TotalLines)throw new InvalidDataException("相機行紀錄長度不符");
            return spans;
        }
        internal Raster SampleImage(StandardSample sample,Tray source,CameraRecord c)
        {
            var image=Original(source,c,out var hash);
            if((hash??PixelHash(image))!=sample.Pixels[c.Id.ToString()])throw new InvalidDataException("CAM "+c.Id+" 原圖像素與標準樣本不符");
            return image;
        }
        void ValidateVersion(StandardSample sample,Tray src,Tray run)
        {
            if(run.Id!=src.Id && run.Parent!=src.Id)throw new InvalidDataException("版本來自其他樣本");
            if(run.Config.FrameHeight!=src.Config.FrameHeight || run.Config.Frames!=src.Config.Frames || run.Config.Overlap!=src.Config.Overlap ||
                !run.Cameras.Select(c=>c.Id).OrderBy(i=>i).SequenceEqual(src.Cameras.Select(c=>c.Id).OrderBy(i=>i)))
                throw new InvalidDataException("相機、分幅或重疊設定不同");
            foreach(var c in run.Cameras)
            {
                c.Recipe.Restore();
                var orig=src.Cameras.Single(o=>o.Id==c.Id);
                if(c.Format!=orig.Format || c.Width!=orig.Width || Json.Write(CanonicalSpans(run,c))!=Json.Write(CanonicalSpans(src,orig)))
                    throw new InvalidDataException("CAM "+c.Id+" 像素格式、尺寸或有效行範圍不同");
                if(c.PixelSha256!=null && c.PixelSha256!=sample.Pixels[c.Id.ToString()])
                    throw new InvalidDataException("CAM "+c.Id+" 執行時像素指紋與樣本不同");
                if(c.Image!=null)SampleImage(sample,run,c);
                else if(c.PixelSha256!=sample.Pixels[c.Id.ToString()])throw new InvalidDataException("缺少相同送檢像素的證據");
            }
        }
        static FrameInspection FindInspection(Dictionary<int,FrameInspection> pending, ComparisonFrame row)
        {
            FrameInspection f;
            if(!pending.TryGetValue(row.Raw,out f))return null;
            if(row.Gap || f.Frame!=row.Frame || f.SendStart!=row.Start || f.Height!=row.Height)
                throw new InvalidDataException("封存的送檢範圍不同 "+row.Raw);
            pending.Remove(row.Raw);
            return f;
        }
        static string Status(Tray t, FrameInspection f,bool gap)=>gap?"缺行":f!=null?f.DisplayVerdict:t.CaptureOnly?"未檢測":t.FrameOnly?"缺少回傳":"無逐幅判定";
        static IEnumerable<string> Boxes(FrameInspection f)=>f.Outcome.Defects.Select(d=>Json.Write(new{d.Kind,d.Bounds})).OrderBy(x=>x,StringComparer.Ordinal);
        internal List<ComparisonFrame> CompareRuns(string sampleId,string aId,string bId)
        {
            if(aId==bId)throw new InvalidDataException("請選擇兩筆不同的執行紀錄");
            var sample=LoadSample(sampleId);var src=Read(sampleId);var a=Read(aId);var b=Read(bId);
            ValidateVersion(sample,src,a);ValidateVersion(sample,src,b);
            if(src.Id!=aId && src.Id!=bId)foreach(var c in src.Cameras)SampleImage(sample,src,c);
            var human=Reviews(sampleId).Latest().ToList();
            var result=new List<ComparisonFrame>();
            foreach(var c in src.Cameras)
            {
                var fa=a.Cameras.Single(k=>k.Id==c.Id).Inspections.ToDictionary(f=>f.RawStart);
                var fb=b.Cameras.Single(k=>k.Id==c.Id).Inspections.ToDictionary(f=>f.RawStart);
                int validFrom=0;
                foreach(var span in CanonicalSpans(src,c))
                {
                    bool gap=span.Issue!=null;
                    int overlap=!gap && span.Start%src.Config.FrameHeight==0?Math.Min(span.Start-validFrom,src.Config.Overlap):0;
                    var row=new ComparisonFrame{Camera=c.Id,Frame=span.Frame,Raw=span.Start,Start=span.Start-overlap,Height=span.Count+overlap,Gap=gap};
                    if(gap)validFrom=span.Start+span.Count;
                    row.A=FindInspection(fa,row);row.B=FindInspection(fb,row);
                    row.AStatus=Status(a,row.A,gap);row.BStatus=Status(b,row.B,gap);
                    row.Human=human.Where(m=>m.Camera==c.Id && m.Bounds.End>row.Start && m.Bounds.Y<row.Start+row.Height).ToList();
                    var changes=new List<string>();
                    if(row.AStatus!=row.BStatus)changes.Add("判定");
                    if(row.A!=null && row.B!=null)
                    {
                        var left=row.A.Outcome;var right=row.B.Outcome;
                        if(left.Pass!=right.Pass)changes.Add("Pass");
                        if(left.Grade!=right.Grade)changes.Add("Grade");
                        if((left.Error??"")!=(right.Error??""))changes.Add("Error");
                        if(!Boxes(row.A).SequenceEqual(Boxes(row.B),StringComparer.Ordinal))changes.Add("缺陷框／類型");
                    }
                    row.Difference=string.Join("、",changes);
                    result.Add(row);
                }
                if(fa.Count+fb.Count!=0)throw new InvalidDataException("封存含未對應的送檢結果");
            }
            return result;
        }
    }
}
