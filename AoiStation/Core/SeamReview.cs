using System;
using System.Collections.Generic;
using System.Linq;

namespace AoiStation
{
    internal sealed class SeamTarget
    {
        internal Track Track;
        internal string Stage,Note;
        internal int Distance;
        internal bool Completed;
        internal bool MayContainExpectedProduct;
        internal SeamTarget EarlierAttempt;
        internal bool Found => Stage=="Head"?Track.Head:Track.Tail;
        internal bool Required => MayContainExpectedProduct || Track.Product;
        internal string StageName => Stage=="Head"?"頭段":"尾段";
        internal string Position => "第 "+Track.Slot.Column+" 列第 "+Track.Slot.Row+" 行 "+StageName;
    }

    internal sealed class SeamPair
    {
        internal int FirstFrame;
        internal bool Scheduled;
        internal readonly List<SeamTarget> Targets=new List<SeamTarget>();
        internal List<SeamTarget> Requested;
        internal string Frames => "幅 "+FirstFrame+"＋"+(FirstFrame+1);
        internal void Complete(string error)
        {
            foreach(var target in Requested)
            {
                target.Completed=true;
                target.Note=Frames+" "+target.StageName+"　"+(error??(target.Found?"已確認":"未找到"));
            }
        }
    }

    public partial class Station
    {
        static List<SeamPair> PlanSeams(Layout layout,CameraPlan plan,List<Track> tracks)
        {
            if(plan==null || plan.SeamReviewLines==0 || layout.Frames<2)return null;
            var pairs=new Dictionary<int,SeamPair>();
            foreach(var track in tracks.Where(t=>t.EmptyState!="預留空位"))
            {
                foreach(string stage in new[]{"Head","Tail"})
                {
                    int line=stage=="Head"?track.Slot.Bounds.Y:track.Slot.Bounds.End-1;
                    int frame=line/layout.FrameHeight;
                    foreach(int seam in new[]{frame,frame+1})
                    {
                        if(seam<1 || seam>=layout.Frames)continue;
                        int distance=Math.Abs(line-seam*layout.FrameHeight);
                        if(distance>plan.SeamReviewLines)continue;
                        if(!pairs.TryGetValue(seam,out var pair))
                            pairs.Add(seam,pair=new SeamPair{FirstFrame=seam});
                        var target=new SeamTarget{Track=track,Stage=stage,Distance=distance,
                            MayContainExpectedProduct=plan.ExpectedProducts>0};
                        pair.Targets.Add(target);
                        track.SeamTargets.Add(target);
                    }
                }
            }
            var ordered=pairs.Values.OrderBy(p=>p.Targets.Min(s=>s.Distance)).ThenBy(p=>p.FirstFrame).ToList();
            foreach(var alternatives in ordered.SelectMany(p=>p.Targets).GroupBy(s=>new{s.Track,s.Stage}))
            {
                SeamTarget previous=null;
                foreach(var target in alternatives){target.EarlierAttempt=previous;previous=target;}
            }
            return ordered;
        }

        // Called under the station gate. Only a pair ready to inspect owns a queue entry.
        void ReviewSeams(Run run,Channel ch,long settledThrough)
        {
            if(ch.SeamPairs==null)return;
            int height=run.Tray.Config.FrameHeight,margin=ch.Record.Recipe.Parameters.RegistrationMargin;
            foreach(var pair in ch.SeamPairs)
            {
                if(pair.Scheduled)continue;
                int start=(pair.FirstFrame-1)*height,end=(pair.FirstFrame+1)*height;
                if(ch.Cursor<end || pair.Targets.Any(s=>s.Track.Pending!=0 ||
                    (long)s.Track.Slot.Bounds.End+margin>settledThrough ||
                    (!s.Found && s.EarlierAttempt?.Completed==false)))continue;
                pair.Scheduled=true;
                pair.Requested=new List<SeamTarget>();
                foreach(var target in pair.Targets)
                {
                    if(!target.Track.HasIssues && target.Required && !target.Found)pair.Requested.Add(target);
                    else target.Completed=true;
                }
                if(pair.Requested.Count==0)continue;
                if(!ProductCounts.RowsCovered(ch.Record,new Box{Y=start,H=end-start}))
                {
                    pair.Complete("影像缺行，無法補判");
                    continue;
                }
                var tracks=pair.Requested.Select(s=>s.Track).Distinct().ToArray();
                var job=new Job{TrayId=run.Tray.Id,Camera=ch.Record.Id,Frame=pair.FirstFrame,
                    FrameStart=start,RawStart=start,SendStart=start,IsSeamReview=true,Recipe=ch.Record.Recipe};
                EnqueueInspection(run,ch,job,tracks,end,pair);
            }
        }
    }
}
