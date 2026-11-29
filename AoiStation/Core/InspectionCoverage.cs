using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AoiStation
{
    // The adapter obtains this catalogue from the immutable recipe before any image is sent.
    public interface IInspectionAreaCatalog
    {
        string[] RequiredAreas(int camera,Recipe snapshot);
    }

    public class InspectionCell
    {
        public int Row {get;set;}
        public int Column {get;set;}
    }

    public sealed class AreaReceipt : InspectionCell
    {
        public string Area {get;set;}
        public bool Completed {get;set;}
    }

    internal static class InspectionCoverage
    {
        internal static string[] Read(IDetector detector,int camera,Recipe recipe)
        {
            var areas=(detector as IInspectionAreaCatalog)?.RequiredAreas(camera,recipe.Copy());
            if(areas==null || areas.Length==0 || areas.Any(string.IsNullOrWhiteSpace) ||
                areas.Distinct(StringComparer.Ordinal).Count()!=areas.Length)
                throw new InvalidDataException("逐片規則需要核心提供配方的應檢區清單");
            return (string[])areas.Clone();
        }

        internal static void Verify(Job job,string[] areas,Track[] tracks,AreaReceipt[] receipts,InspectionSpan span)
        {
            span.ReceivedAreas=(receipts??new AreaReceipt[0]).Select(r=>r==null?null:new AreaReceipt{
                Row=r.Row,Column=r.Column,Area=r.Area,Completed=r.Completed}).ToArray();
            span.ExpectedAreaReceipts=checked(tracks.Length*areas.Length);
            span.CompletedAreaReceipts=0;
            var byCell=(receipts??new AreaReceipt[0]).Where(r=>r!=null)
                .ToLookup(r=>new {r.Row,r.Column});
            foreach(var track in tracks)
            {
                var results=byCell[new {track.Slot.Row,track.Slot.Column}].ToLookup(r=>r.Area);
                foreach(string area in areas)
                {
                    var matching=results[area].ToArray();
                    if(matching.Length==1 && matching[0].Completed){span.CompletedAreaReceipts++;continue;}
                    string reason=matching.Length==0?"缺少完成回報":matching.Length>1?"重複回報":"未完成";
                    track.AddIssue(SlotIssue.FromJob(job,"檢測區 "+area+" "+reason+"，待複核"));
                }
            }
        }

        internal static IEnumerable<string> Detail(CameraRecord camera,Slot slot)
        {
            if(camera==null || slot==null){yield return "請先選擇歷史盤的一枚產品";yield break;}
            if(camera.RequiredAreas==null){yield return "此盤無逐區回報紀錄";yield break;}
            var spans=camera.InspectionSchedule.OrderBy(s=>s.Frame).ThenBy(s=>s.SeamTargets!=null).ThenBy(s=>s.RawStart).ToArray();
            if(!spans.Any(s=>s.RequestedCells!=null)){yield return "此盤無逐片回報明細，請查當時的片位原因及送檢紀錄";yield break;}
            bool shown=false;
            foreach(var span in spans)
            {
                if(span.RequestedCells==null)continue;
                bool requested=span.RequestedCells.Any(c=>c.Row==slot.Row && c.Column==slot.Column);
                var title=span.SeamTargets==null?"原幅 "+span.Frame:"補判 "+span.Frame+"＋"+(span.Frame+1);
                var receipts=span.ReceivedAreas??new AreaReceipt[0];
                var asked=new HashSet<Tuple<int,int>>(span.RequestedCells.Select(c=>Tuple.Create(c.Row,c.Column)));
                if(requested)
                {
                    shown=true;
                    foreach(string area in camera.RequiredAreas)
                    {
                        var got=receipts.Where(r=>r!=null && r.Row==slot.Row && r.Column==slot.Column && r.Area==area).ToArray();
                        string status=span.ReceivedAreas==null?"未取得有效回傳 "+span.Error:got.Length==0?"缺少完成回報":
                            got.Length>1?"重複回報（"+string.Join("、",got.Select(r=>r.Completed?"完成":"未完成"))+"）":
                            got[0].Completed?"完成":"未完成";
                        yield return title+"　"+area+"　"+status;
                    }
                    if(span.ReceivedAreas!=null && !string.IsNullOrEmpty(span.Error))yield return title+"　送檢異常　"+span.Error;
                }
                foreach(var r in receipts)
                {
                    if(r==null){if(requested)yield return title+"　額外空白回報";continue;}
                    bool expectedCell=asked.Contains(Tuple.Create(r.Row,r.Column));
                    if(expectedCell && camera.RequiredAreas.Contains(r.Area))continue;
                    if(!requested && (r.Row!=slot.Row || r.Column!=slot.Column))continue;
                    shown=true;
                    yield return title+"　額外回報　第 "+r.Column+" 列、第 "+r.Row+" 行　"+(r.Area??"空白區名")+"　"+
                        (r.Completed?"完成":"未完成")+"（"+(expectedCell?"未知區名":"非本次要求片位")+"）";
                }
            }
            if(!shown)yield return "這枚沒有對應的送檢工作";
        }
    }
}
