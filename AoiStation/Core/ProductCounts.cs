using System;
using System.Linq;
using System.Collections.Generic;

namespace AoiStation
{
    public sealed class ProductCounts
    {
        public int Positions, Expected;
        public int? Observed, Missing;
        public int Unexpected;
        public string Status;

        public static ProductCounts For(Tray tray, int? camera=null)
        {
            var counts=new ProductCounts {Observed=0,Missing=0};
            bool uninspected=tray.CaptureOnly || tray.FrameOnly;
            bool pending=false;
            foreach(var group in tray.Slots.Where(s=>!camera.HasValue || s.Camera==camera).GroupBy(s=>s.Camera))
            {
                var plan=tray.Config.Cameras?.FirstOrDefault(p=>p.Camera==group.Key);
                int positions=group.Count(),expected=plan?.ExpectedProducts??positions;
                counts.Positions+=positions;counts.Expected+=expected;
                int observed=0,missingFixed=0;
                bool unknown=false;
                int offset=tray.Config.ColumnOffset(group.Key);
                var reserved=new HashSet<int>(plan?.FixedEmptySlots??new int[0]);
                foreach(var slot in group)
                {
                    // Older archives store only verdicts. Never infer presence from frame results.
                    bool? seen=slot.ProductSeen;
                    if(!seen.HasValue)
                    {
                        if(slot.State=="OK" || slot.State=="NG")seen=true;
                        else if(slot.State=="空位" || slot.State=="缺片" || slot.State=="預留空位")seen=false;
                    }
                    if(!slot.Final)pending=true;
                    if(!seen.HasValue){unknown=true;continue;}
                    bool isReserved=plan!=null && reserved.Contains((slot.Row-1)*plan.Columns+slot.Column-offset);
                    if(seen.Value)
                    {
                        observed++;
                        if(isReserved)counts.Unexpected++;
                    }
                    else if(!isReserved)missingFixed++;
                }
                if(unknown || uninspected){counts.Observed=null;counts.Missing=null;}
                else
                {
                    counts.Observed+=observed;
                    counts.Missing+=plan?.FixedEmptySlots==null?Math.Max(0,expected-observed):missingFixed;
                    if(plan?.FixedEmptySlots==null)counts.Unexpected+=Math.Max(0,observed-expected);
                }
            }
            counts.Status=uninspected?"未檢測":pending?"待結算":counts.Observed.HasValue?"已結算":"未確認";
            return counts;
        }

        public static string DisplayState(Tray tray,Slot slot)
        {
            if(tray.CaptureOnly && !slot.Final)return "未檢測";
            // An older variable-layout archive recorded every verified empty cell as missing.
            if(slot.State=="缺片" && !slot.ProductSeen.HasValue)
            {
                var plan=tray.Config.Cameras?.FirstOrDefault(p=>p.Camera==slot.Camera);
                if(plan!=null && plan.FixedEmptySlots==null && plan.ExpectedProducts<plan.Columns*plan.Rows)return "空位";
            }
            return slot.State;
        }

        public string Description()
        {
            return "格位 "+Positions+"　預計 "+Expected+" 片　實見 "+(Observed?.ToString()??Status)+
                "　缺片 "+(Missing?.ToString()??Status)+(Unexpected==0?"":"　額外產品 "+Unexpected);
        }

        public static bool SuspectMissing(Tray tray, Slot slot)
        {
            return !tray.CaptureOnly && !tray.FrameOnly && slot.Final && slot.ProductSeen == false &&
                slot.State == "缺片";
        }

        public static string ReviewHint(Tray tray, Slot slot)
        {
            var camera = tray.Cameras.First(c => c.Id == slot.Camera);
            var missing = camera.Spans.FirstOrDefault(s => s.Issue != null && s.Start < slot.Bounds.End &&
                (long)s.Start + s.Count > slot.Bounds.Y);
            if (missing != null) return "影像不完整，缺行 " + missing.Start + "～" + (missing.Start + missing.Count - 1);
            if (!RowsCovered(camera,slot.Bounds)) return tray.Closed ? "無完整有效行紀錄" : "待收圖";
            if (slot.State == "檢測無效") return "無有效片位判定";
            var plan = tray.Config.Cameras?.FirstOrDefault(p => p.Camera == slot.Camera);
            int local = slot.Column - tray.Config.ColumnOffset(slot.Camera);
            if (plan?.FixedEmptySlots?.Contains((slot.Row-1)*plan.Columns+local) == true)
                return slot.ProductSeen == true ? "預留空位出現產品" : "配方預留空位";
            if (tray.CaptureOnly || tray.FrameOnly) return "無逐片辨識證據，可依原圖人工複核";
            if (!slot.Final) return "等待逐片結果";
            if (SuspectMissing(tray, slot)) return "疑似缺片：已定位且有效範圍內未回傳產品";
            if (slot.State == "空位") return "可變空位，依本機預計片數結算短少";
            return slot.ProductSeen == true ? "已回傳產品位置" : "請查看原圖與判定紀錄";
        }
        internal static bool RowsCovered(CameraRecord camera, Box bounds)
        {
            int next=bounds.Y;
            foreach(var span in camera.Spans)
            {
                long end=(long)span.Start+span.Count;
                if(end<=next)continue;
                if(span.Start>next || span.Issue!=null)return false;
                if(end>=bounds.End)return true;
                next=(int)end;
            }
            return false;
        }

        internal static string ManualPresenceHint(Tray tray, Slot slot, HumanMark mark)
        {
            if(mark.Status!="人工確認空位" || slot.State=="檢測無效")return mark.Status;
            var plan=tray.Config.Cameras?.FirstOrDefault(p=>p.Camera==slot.Camera);
            if(plan!=null && plan.ExpectedProducts<plan.Columns*plan.Rows)
            {
                if(plan.FixedEmptySlots==null)return mark.Status+"（可變空位）";
                int number=(slot.Row-1)*plan.Columns+slot.Column-tray.Config.ColumnOffset(slot.Camera);
                if(plan.FixedEmptySlots.Contains(number))return mark.Status+"（配方預留）";
            }
            return mark.Status+"，應放產品，疑似缺片";
        }
    }
}
