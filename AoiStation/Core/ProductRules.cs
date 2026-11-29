using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AoiStation
{
    public sealed class ProductScale
    {
        public int Camera {get;set;}
        public decimal? X {get;set;}
        public decimal? Y {get;set;}
    }
    public sealed class DefectRule
    {
        public string Kind {get;set;}
        public string Action {get;set;}="依門檻";
        public string Metric {get;set;}="外框寬";
        public decimal? Size {get;set;}
        public decimal? CountFloor {get;set;}
        public int? Total {get;set;}
        public decimal? WindowW {get;set;}
        public decimal? WindowH {get;set;}
        public int? Local {get;set;}
        internal void Validate()
        {
            if(!new[]{"依門檻","直接 NG","只記錄"}.Contains(Action))throw new InvalidDataException(Kind+" 處置無效");
            if(Action!="依門檻")return;
            if(!new[]{"外框寬","外框高","核心長度","核心面積"}.Contains(Metric))throw new InvalidDataException(Kind+" 量測種類無效");
            if(Size==null && Total==null && Local==null)throw new InvalidDataException(Kind+" 至少設定單一尺寸、整枚數量或區域數量");
            if(Size<=0 || Total<=0 || Local<=0 || CountFloor<0)throw new InvalidDataException(Kind+" 門檻值無效");
            if(CountFloor.HasValue && Total==null && Local==null)throw new InvalidDataException(Kind+" 計數下限須搭配數量規則");
            if(Local.HasValue ? !(WindowW>0 && WindowH>0) : WindowW.HasValue || WindowH.HasValue)
                throw new InvalidDataException(Kind+" 局部計數須同時指定區寬、區高與數量");
        }
        internal bool NeedsScale=>Action=="依門檻" && (Local.HasValue || ((Size.HasValue || CountFloor>0) && (Metric=="外框寬" || Metric=="外框高")));
        internal decimal? Measure(Defect d,ProductScale scale)
        {
            switch(Metric)
            {
                case "外框寬":return d.Bounds.W*scale?.X;
                case "外框高":return d.Bounds.H*scale?.Y;
                case "核心長度":return d.CompleteLengthMm;
                default:return d.CompleteAreaMm2;
            }
        }
    }
    public sealed class ProductRuleResult
    {
        public string Description {get;set;}
        public bool Hit {get;set;}
        public bool Unknown {get;set;}
        public int[] Defects {get;set;}
        public Box Window {get;set;}
    }
    public sealed class ProductRuleSet
    {
        public bool Enabled {get;set;}
        public List<DefectRule> Rules {get;set;}=new List<DefectRule>();
        public List<ProductScale> Scales {get;set;}=new List<ProductScale>();
        internal void Validate(IEnumerable<int> cameras)
        {
            if(!Enabled)return;
            if(Rules==null || Rules.Count==0 || Rules.Any(r=>string.IsNullOrWhiteSpace(r?.Kind) || r.Kind!=r.Kind.Trim()) ||
                Rules.Select(r=>r.Kind).Distinct(StringComparer.Ordinal).Count()!=Rules.Count)
                throw new InvalidDataException("逐片規則須有缺陷類型，且類型不可重複");
            foreach(var rule in Rules)rule.Validate();
            if(!Rules.Any(r=>r.NeedsScale))return;
            foreach(int id in cameras)
            {
                var list=Scales?.Where(s=>s?.Camera==id).ToArray();
                if(list==null || list.Length!=1 || !ValidScale(list[0].X) || !ValidScale(list[0].Y))
                    throw new InvalidDataException("逐片規則缺少有效的 CAM "+id+" X、Y 解析度（mm/px）");
            }
        }
        static bool ValidScale(decimal? n)=>n>0 && n<=decimal.MaxValue/((decimal)int.MaxValue+1);
        internal void Evaluate(Slot slot,int width,int height)
        {
            var results=slot.RuleResults=new List<ProductRuleResult>();
            slot.Defects=slot.Defects.OrderBy(d=>d.Bounds.Y).ThenBy(d=>d.Bounds.X).ThenBy(d=>d.Kind,StringComparer.Ordinal)
                .ThenBy(d=>d.Bounds.H).ThenBy(d=>d.Bounds.W).ToList();
            var scale=Scales?.FirstOrDefault(s=>s?.Camera==slot.Camera);
            foreach(var group in Enumerable.Range(1,slot.Defects.Count).GroupBy(i=>slot.Defects[i-1].Kind))
            {
                var ids=group.ToArray();
                var rule=Rules.FirstOrDefault(r=>r.Kind==group.Key);
                if(rule==null){results.Add(new ProductRuleResult{Unknown=true,Description="未設定缺陷類型："+(group.Key??"未知"),Defects=ids});continue;}
                if(rule.Action!="依門檻")
                {
                    results.Add(new ProductRuleResult{Hit=rule.Action=="直接 NG",Description=rule.Kind+" "+rule.Action,Defects=ids});
                    continue;
                }
                var uncertain=ids.Where(i=>slot.Defects[i-1].AmbiguousObservations!=null).ToArray();
                if(uncertain.Length>0)
                {
                    var submissions=uncertain.SelectMany(i=>slot.Defects[i-1].Sources).Select(s=>s.IsSeamReview?
                        "補判第 "+s.Frame+"＋"+(s.Frame+1)+" 幅":"原幅第 "+s.Frame+" 幅").Distinct();
                    results.Add(new ProductRuleResult{Unknown=true,Description=rule.Kind+" 跨幅計數待確認（"+string.Join("、",submissions)+"）",Defects=uncertain});
                    continue;
                }
                var eligible=new List<int>();
                foreach(int i in ids)
                {
                    if(rule.Size.HasValue || rule.CountFloor>0)
                    {
                        var value=rule.Measure(slot.Defects[i-1],scale);
                        if(!(value>0)){results.Add(new ProductRuleResult{Unknown=true,Description=rule.Kind+" "+rule.Metric+" 未知",Defects=new[]{i}});continue;}
                        if(rule.Size.HasValue)
                            results.Add(new ProductRuleResult{Hit=value>=rule.Size,Defects=new[]{i},Description=rule.Kind+" "+rule.Metric+
                                " "+value+" / 門檻 ≥ "+rule.Size+(rule.Metric=="核心面積"?" mm²":" mm")});
                        if(value<rule.CountFloor)continue;
                    }
                    eligible.Add(i);
                }
                if(rule.Total.HasValue)results.Add(new ProductRuleResult{Hit=eligible.Count>=rule.Total,Defects=eligible.ToArray(),
                    Description=rule.Kind+" 整枚 "+eligible.Count+" / 門檻 ≥ "+rule.Total});
                if(rule.Local.HasValue)results.Add(ProductCluster.Find(slot,eligible,rule,scale,width,height));
            }
            slot.State=results.Any(r=>r.Unknown)?"檢測無效":results.Any(r=>r.Hit)?"NG":"OK";
            var notes=results.Select(r=>r.Description+(r.Hit?" 命中":"")+(r.Defects.Length>0?"（缺陷 #"+string.Join("、",r.Defects)+"）":""));
            slot.Reason=string.Join("；",new[]{slot.Reason,results.Count==0?"逐片規則：未發現缺陷":"逐片規則"}.Concat(notes).Where(s=>!string.IsNullOrWhiteSpace(s)));
        }
    }
}
