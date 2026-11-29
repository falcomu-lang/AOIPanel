using System;
using System.Collections.Generic;
using System.Linq;

namespace AoiStation
{
    internal static class ProductCluster
    {
        // Each leaf is a possible top edge at a defect center. A center contributes
        // to every top edge in [centerY-height, centerY]. Sweep the right edge in X.
        sealed class WindowCounts
        {
            readonly int[] maximum,added;
            readonly int leaves;
            internal WindowCounts(int count)
            {
                leaves=count; maximum=new int[checked(4*count)];added=new int[maximum.Length];
            }
            internal int Peak=>maximum[1];
            internal int Top
            {
                get
                {
                    int node=1,left=0,right=leaves-1;
                    while(left<right)
                    {
                        int mid=left+(right-left)/2;
                        if(maximum[node*2]>=maximum[node*2+1]){node*=2;right=mid;}
                        else {node=node*2+1;left=mid+1;}
                    }
                    return left;
                }
            }
            internal void Change(int first,int last,int delta)=>Update(1,0,leaves-1,first,last,delta);
            void Update(int node,int left,int right,int first,int last,int delta)
            {
                if(first<=left && right<=last){added[node]+=delta;maximum[node]+=delta;return;}
                int mid=left+(right-left)/2;
                if(first<=mid)Update(node*2,left,mid,first,last,delta);
                if(last>mid)Update(node*2+1,mid+1,right,first,last,delta);
                maximum[node]=added[node]+Math.Max(maximum[node*2],maximum[node*2+1]);
            }
        }
        static decimal Pixels(decimal mm,decimal scale,int extent)=>mm>=extent*scale?extent:mm/scale;
        internal static ProductRuleResult Find(Slot slot,List<int> ids,DefectRule rule,ProductScale scale,int width,int height)
        {
            int peak=0;var witnesses=new int[0];Box box=null;
            if(ids.Count>0)
            {
                decimal w=Pixels(rule.WindowW.Value,scale.X.Value,width),h=Pixels(rule.WindowH.Value,scale.Y.Value,height);
                var dots=ids.Select(i=>{var b=slot.Defects[i-1].Bounds;return new {Id=i,X=b.X+b.W/2m,Y=b.Y+b.H/2m};})
                    .OrderBy(p=>p.X).ThenBy(p=>p.Y).ToArray();
                var ys=dots.Select(p=>p.Y).Distinct().OrderBy(y=>y).ToArray();
                var counts=new WindowCounts(ys.Length);
                Action<int,int> change=(index,delta)=>{
                    decimal y=dots[index].Y;int start=Array.BinarySearch(ys,y-h);
                    counts.Change(start<0?~start:start,Array.BinarySearch(ys,y),delta);
                };
                int first=0;decimal x0=0,y0=0;
                for(int end=0;end<dots.Length;end++)
                {
                    while(dots[end].X-dots[first].X>w)change(first++,-1);
                    change(end,1);
                    if(counts.Peak>peak)
                    {
                        peak=counts.Peak;x0=Math.Max(0,dots[end].X-w);y0=Math.Min(height-h,ys[counts.Top]);
                    }
                }
                witnesses=dots.Where(p=>p.X>=x0 && p.X<=x0+w && p.Y>=y0 && p.Y<=y0+h).Select(p=>p.Id).OrderBy(i=>i).ToArray();
                int leftPixel=(int)decimal.Floor(x0),topPixel=(int)decimal.Floor(y0);
                box=new Box{X=leftPixel,Y=topPixel,W=(int)decimal.Ceiling(x0+w)-leftPixel,H=(int)decimal.Ceiling(y0+h)-topPixel};
            }
            bool hit=peak>=rule.Local;
            return new ProductRuleResult{Hit=hit,Defects=witnesses,Window=hit?box:null,
                Description=rule.Kind+" "+rule.WindowW+" × "+rule.WindowH+" mm 區內最多 "+peak+" / 門檻 ≥ "+rule.Local};
        }
    }
}
