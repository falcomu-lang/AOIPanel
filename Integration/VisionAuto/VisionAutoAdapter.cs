using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using AoiStation;
using VisionAutoIntegration;

namespace AoiVisionAuto
{
    // All calls run within an exclusively leased child. Preflight owns a separate instance.
    public sealed class VisionAutoAdapter : IIsolatedFrameDetector,IDisposable
    {
        static VisionAutoAdapter(){VisionAuto.Core.LargeImage.RaiseOpenCvIoLimit();}
        Inspector inspector;
        string currentPath,currentHash;
        public string Version=>Inspector.CoreVersion;

        static string RecipePath(Recipe recipe)
        {
            var plan=recipe.GetCameraPlan();
            var keys=plan==null?recipe.Stages.Keys.ToArray():plan.ParameterFiles().Distinct().ToArray();
            var paths=keys.Select(recipe.ParameterPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(paths.Length!=1)throw new InvalidDataException("逐幅 VisionAuto 需要一份完整檢測配方；多份分段配方的派送方式待核心確認");
            return paths[0];
        }
        void Load(Recipe recipe,bool validate)
        {
            string path=RecipePath(recipe);
            if(!validate && path==currentPath && recipe.Hash==currentHash)return;
            currentPath=currentHash=null;
            if(inspector==null)inspector=new Inspector(path,"Cpu");
            else inspector.LoadRecipe(path);
            var problems=inspector.RecipeProblems;
            if(problems==null)throw new InvalidDataException("核心未提供配方檢查結果");
            if(problems.Count!=0)throw new InvalidDataException(string.Join("；",problems));
            currentPath=path;currentHash=recipe.Hash;
        }
        public void ValidateRecipe(int camera,Recipe recipe)
        {
            try {Load(recipe,true);}
            catch(Exception ex){throw new InvalidDataException("CAM "+camera+" 配方預檢失敗："+ex.Message);}
        }
        public Task<Reply> InspectAsync(Job job,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var p=job.Pixels;
            int channels=p.Format==PixelFormats.Gray8?1:p.Format==PixelFormats.Bgr24?3:0;
            if(channels==0)throw new InvalidDataException("VisionAuto 只接受 Gray8 或 BGR24");
            Load(job.Recipe,false);
            var result=inspector.InspectAoi(p.Bytes,p.Width,p.Height,p.Stride,channels,job.SendStart);
            cancel.ThrowIfCancellationRequested();
            if(result==null)throw new InvalidDataException("InspectAoi 無回傳");
            var outcome=new FrameOutcome{Pass=result.Pass,Grade=result.Grade,Error=result.Error,
                ObjectCount=result.ObjectCount,ElapsedMs=result.ElapsedMs,AoiResultJson=result.ToJson()};
            if(string.IsNullOrWhiteSpace(outcome.AoiResultJson))throw new InvalidDataException("缺少逐幅 AOI 原始回傳");
            if(result.SendStart!=job.SendStart)throw new InvalidDataException("核心回傳 SendStart 與送檢起始行不符");
            string code=Convert.ToString(result.ErrorCode);
            if(!string.IsNullOrEmpty(code))outcome.Error=string.IsNullOrEmpty(outcome.Error)?code:code+"："+outcome.Error;
            if(result.Defects==null && string.IsNullOrEmpty(outcome.Error))outcome.Error="核心未提供缺陷清單";
            if(result.Defects!=null)
                foreach(var defect in result.Defects)
                {
                    if(defect==null || !TryBox(defect.X,defect.Y,defect.W,defect.H,p.Width,p.Height,out var box))
                    {
                        outcome.Error=string.IsNullOrEmpty(outcome.Error)?"核心回傳缺陷框無效":outcome.Error;
                        continue;
                    }
                    outcome.Defects.Add(new Defect{Kind=defect.Type,Bounds=box,DefectIndex=defect.DefectIndex});
                }
            var paths=new List<InspectionContour>();
            try
            {
                var geometry=Json.Read<PathGroups>(outcome.AoiResultJson);
                foreach(var group in (geometry.Products??new PathGroup[0]).Concat(geometry.Defects??new PathGroup[0]))
                    foreach(var path in group.Paths??new Outline[0])
                    {
                        if(path?.ObjectIndex==null || path.Points==null || path.Points.Any(pt=>pt==null ||
                            pt.Length!=2 || !pt[0].HasValue || !pt[1].HasValue) || !path.Closed.HasValue || !path.Hole.HasValue)
                            throw new InvalidDataException("輪廓缺少識別、點位或封閉資訊");
                        paths.Add(new InspectionContour{ObjectIndex=path.ObjectIndex.Value,RegionIndex=path.RegionIndex,
                            DefectIndex=path.DefectIndex,Closed=path.Closed.Value,Hole=path.Hole.Value,
                            Points=path.Points.Select(pt=>new ContourPoint{X=pt[0].Value,Y=pt[1].Value}).ToArray()});
                    }
            }
            catch(Exception ex)
            {
                paths.Clear();
                outcome.Error=string.Join("；",new[]{outcome.Error,"AOI 輪廓回傳無效："+ex.Message}.Where(s=>!string.IsNullOrEmpty(s)));
            }
            return Task.FromResult(new Reply{Key=job.Key,Outcome=outcome,Contours=paths.Count==0?null:paths.ToArray()});
        }
        // ToJson documents Points as pairs. Preserve the original JSON separately for datum and other fields.
        sealed class PathGroups {public PathGroup[] Products {get;set;} public PathGroup[] Defects {get;set;}}
        sealed class PathGroup {public Outline[] Paths {get;set;}}
        sealed class Outline
        {
            public int? ObjectIndex {get;set;} public int? RegionIndex {get;set;} public int? DefectIndex {get;set;}
            public bool? Closed {get;set;} public bool? Hole {get;set;} public double?[][] Points {get;set;}
        }
        static bool TryBox(double? x,double? y,double? w,double? h,int width,int height,out Box box)
        {
            box=null;
            if(!(x>=0 && y>=0 && w>0 && h>0 && x+w<=width && y+h<=height))return false;
            int left=(int)Math.Floor(x.Value),top=(int)Math.Floor(y.Value);
            box=new Box{X=left,Y=top,W=(int)Math.Ceiling((x+w).Value)-left,H=(int)Math.Ceiling((y+h).Value)-top};
            return true;
        }
        public void Dispose(){((object)inspector as IDisposable)?.Dispose();}
    }
}
