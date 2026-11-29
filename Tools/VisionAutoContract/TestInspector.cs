using System;
using System.Collections.Generic;
using System.IO;
using AoiStation;

namespace VisionAutoIntegration
{
    // Synthetic public contract. No image analysis or vendor code.
    public sealed class Inspector
    {
        readonly string instance=Guid.NewGuid().ToString("N");
        int calls,loads;
        public static string CoreVersion=>"TEST/VisionAuto-contract";
        public List<string> RecipeProblems {get;private set;}
        public Inspector(string recipePath,string device="Cpu")
        {
            if(!VisionAuto.Core.LargeImage.Initialized || device!="Cpu")throw new InvalidOperationException("fixture startup");
            LoadRecipe(recipePath);
        }
        public void LoadRecipe(string recipePath)
        {
            loads++;
            RecipeProblems=new List<string>();
            var relative=Json.Load<string>(recipePath);
            if(!File.Exists(Path.Combine(Path.GetDirectoryName(recipePath),relative)))RecipeProblems.Add("缺少定位樣板 "+relative);
        }
        public Result InspectAoi(byte[] pixels,int width,int height,int stride,int channels=1,long sendStart=0)
        {
            if(RecipeProblems.Count!=0 || stride!=width*channels || pixels.Length!=height*stride)
                throw new InvalidOperationException("unexpected fixture input");
            calls++;
            var value=new Result{SendStart=sendStart,Pass=true,Grade="OK",Instance=instance,Calls=calls,Loads=loads,
                Channels=channels,Height=height};
            if(pixels[0]==1){value.Pass=false;value.Grade="NG";value.Defects.Add(new Candidate());}
            if(pixels[0]==2){value.Error="測試定位失敗";value.ErrorCode="LocateFailed";}
            if(pixels[0]==3)value.SendStart++;
            if(pixels[0]==4)value.Defects.Add(new Candidate{X=null});
            return value;
        }
    }
    public sealed class Candidate
    {
        public int DefectIndex=0,ObjectIndex=0,RegionIndex=0;
        public string Type="刮傷";
        public double? X=4.25,Y=3.5,W=2.5,H=3,BodyX=null,BodyY=null;
        public string BodyReason="基準不可見";
        public object Paths=new[]{new {Kind="defect",ObjectIndex=0,RegionIndex=0,DefectIndex=0,Closed=true,Hole=false,
            Points=new[]{new[]{4.25,3.5},new[]{6.75,3.5},new[]{6.75,6.5},new[]{4.25,6.5}}}};
    }
    public sealed class Result
    {
        public long SendStart;
        public bool Pass;
        public string Grade,Error="",ErrorCode="",Instance;
        public int ObjectCount=1,Channels,Height,Calls,Loads;
        public double ElapsedMs=1;
        public List<Candidate> Defects=new List<Candidate>();
        public object Products=new[]{new {ObjectIndex=0,Segment="Full",Datum=new {Located=false,OriginX=(double?)null},
            Paths=new[]{new {Kind="product",ObjectIndex=0,RegionIndex=(int?)null,DefectIndex=(int?)null,Closed=true,Hole=false,
                Points=new[]{new[]{1,1},new[]{10,1},new[]{10,10},new[]{1,10}}}}}};
        public string ToJson()=>Json.Write(this);
    }
}
