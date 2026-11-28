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
    }
}
