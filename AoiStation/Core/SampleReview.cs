using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace AoiStation
{
    public sealed class HumanMark
    {
        public string Key {get;set;}
        public int Camera {get;set;}
        public Box Bounds {get;set;}
        public string Source {get;set;}
        public string Status {get;set;}
        public string Note {get;set;}
        public string At {get;set;}
        public string Reviewer {get;set;}
        public int? AssignedRow {get;set;}
        public int? AssignedColumn {get;set;}
        internal bool IsOwnership => Key?.Contains("/unassigned/")==true;
        internal string Conclusion => Status+(AssignedRow.HasValue?"　CAM "+Camera+"　整盤第 "+AssignedColumn+" 列、第 "+AssignedRow+" 行":"");
        public override string ToString() => Conclusion+"　"+Source+"　("+Bounds.X+", "+Bounds.Y+") "+Bounds.W+" × "+Bounds.H+"　"+Note;
    }

    public sealed class ReviewLog
    {
        public string TrayId {get;set;}
        public string ManifestHash {get;set;}
        public List<HumanMark> Changes {get;set;}=new List<HumanMark>();
        internal IEnumerable<HumanMark> Latest() => Changes.GroupBy(m=>m.Key).Select(g=>g.Last());
    }

    public sealed class StandardSample
    {
        public string TrayId {get;set;}
        public string Name {get;set;}
        public string ManifestHash {get;set;}
        public Dictionary<string,string> Pixels {get;set;}=new Dictionary<string,string>();
        public override string ToString()=>Name+"　"+TrayId;
    }

    public partial class Archive
    {
        internal static string PixelHash(Raster image)
        {
            using(var sha=new SHA256Cng())return BitConverter.ToString(sha.ComputeHash(image.Bytes)).Replace("-","");
        }
        string ManifestHash(string id)
        {
            using(var file=File.OpenRead(FileFor(id,"tray.json")))
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
        }
        static void Publish(string path,object data)
        {
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                Json.Save(temp,data);
                if(File.Exists(path))File.Replace(temp,path,null);
                else File.Move(temp,path);
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
        }
        internal ReviewLog Reviews(string id)
        {
            string hash=ManifestHash(id),path=FileFor(id,"review.json");
            if(!File.Exists(path))return new ReviewLog{TrayId=id,ManifestHash=hash};
            var log=Json.Load<ReviewLog>(path);
            if(log?.TrayId!=id || log.ManifestHash!=hash || log.Changes==null)
                throw new InvalidDataException("人工複判與原盤紀錄不符");
            return log;
        }
        internal static string FrameBoxKey(int cam,FrameInspection f,int index)=>cam+"/frame/"+f.RawStart+"/"+index;
        internal static string SlotBoxKey(Slot s,int index)=>s.Camera+"/slot/"+s.Row+"/"+s.Column+"/"+index;
        internal static string PresenceKey(Slot s)=>s.Camera+"/presence/"+s.Row+"/"+s.Column;
        // Per-camera observations are append-only and retain their order in the immutable tray manifest.
        internal static string OwnershipKey(int camera,int index)=>camera+"/unassigned/"+index;
        internal HumanMark SaveOwnership(string id,int index,UnassignedObservation observed,Slot assigned,string reviewer,string note)
        {
            var tray=Read(id);
            var camera=tray.Cameras.Single(c=>c.Id==observed.Camera);
            var original=index>=0 && index<camera.Unassigned.Count?camera.Unassigned[index]:null;
            if(original==null || Json.Write(original)!=Json.Write(observed) || camera.Image==null)
                throw new InvalidDataException("待複核紅框與該盤封存的觀測不符");
            if(assigned!=null && (assigned.Camera!=camera.Id || !tray.Slots.Any(s=>s.Camera==camera.Id &&
                s.Row==assigned.Row && s.Column==assigned.Column)))
                throw new InvalidDataException("請選擇此相機在該盤的片位");
            if(string.IsNullOrWhiteSpace(reviewer))throw new InvalidDataException("請輸入複核人員");
            var mark=new HumanMark{Key=OwnershipKey(camera.Id,index),Camera=camera.Id,Bounds=original.Bounds,
                Source="觀測 "+(index+1)+"　"+original,Status=assigned==null?"無法確認":"人工指定片位",
                AssignedRow=assigned?.Row,AssignedColumn=assigned?.Column,Reviewer=reviewer.Trim(),Note=note?.Trim()??""};
            return AppendMark(id,mark);
        }

        internal void SaveMark(string id,HumanMark mark)
        {
            var tray=Read(id);var cam=tray.Cameras.Single(c=>c.Id==mark.Camera);
            if(mark.Bounds==null || !mark.Bounds.Inside(cam.Width,tray.Config.TotalLines) || string.IsNullOrEmpty(mark.Key))
                throw new InvalidDataException("複判狀態或原圖座標無效");
            if(mark.IsOwnership)throw new InvalidDataException("請在歸屬待複核紅框視窗儲存人工結論");
            bool presence=mark.Key.Contains("/presence/");
            if(presence)
            {
                var slot=tray.Slots.SingleOrDefault(s=>PresenceKey(s)==mark.Key && s.Camera==cam.Id);
                if(slot==null || !slot.Final || Json.Write(slot.Bounds)!=Json.Write(mark.Bounds) || cam.Image==null ||
                    !ProductCounts.RowsCovered(cam,slot.Bounds) ||
                    (mark.Status!="人工確認有片" && mark.Status!="人工確認空位"))
                    throw new InvalidDataException("片位複核須對應原盤已保存的相機、格位與原圖");
            }
            else if(!new[]{"確認缺陷","誤判","待確認","漏檢","確認良品"}.Contains(mark.Status))
                throw new InvalidDataException("複判狀態無效");
            if(cam.Spans.Any(s=>s.Issue!=null && s.Start<mark.Bounds.End && s.Start+s.Count>mark.Bounds.Y))
                throw new InvalidDataException("選取範圍包含缺行，請改選有影像證據的區域");
            var entry=Json.Copy(mark);entry.Reviewer=Environment.UserName;
            AppendMark(id,entry);
        }
        HumanMark AppendMark(string id,HumanMark mark)
        {
            using(var guard=new FileStream(FileFor(id,"review.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None))
            {
                var log=Reviews(id);
                var last=log.Latest().FirstOrDefault(m=>m.Key==mark.Key);
                if(last!=null && (last.Camera!=mark.Camera || Json.Write(last.Bounds)!=Json.Write(mark.Bounds)))
                    throw new InvalidDataException("複判目標已變更");
                mark.At=DateTimeOffset.Now.ToString("o");
                log.Changes.Add(mark);Publish(FileFor(id,"review.json"),log);
                return mark;
            }
        }
        internal Raster Original(Tray t,CameraRecord cam)
        {
            return Original(t,cam,out _);
        }
        Raster Original(Tray t,CameraRecord cam,out string hash)
        {
            if(string.IsNullOrEmpty(cam.Image))throw new InvalidDataException("CAM "+cam.Id+" 沒有封存原圖");
            string label="盤 "+t.Id+"　CAM "+cam.Id+"　";
            if(t.RequiresImageFingerprint && string.IsNullOrEmpty(cam.PixelSha256))
                throw new InvalidDataException(label+"封存原圖缺少像素指紋");
            var pixels=Raster.Load(FileFor(t.Id,cam.Image),cam.Format);
            if(pixels.Width!=cam.Width || pixels.Height!=t.Config.TotalLines)throw new InvalidDataException(label+"封存原圖尺寸不符");
            hash=cam.PixelSha256==null?null:PixelHash(pixels);
            if(!string.Equals(hash,cam.PixelSha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(label+"原圖與封存指紋不符，請核對 "+cam.Image);
            return pixels;
        }
        internal StandardSample MakeSample(string id,string name)
        {
            if(string.IsNullOrWhiteSpace(name))throw new InvalidDataException("請輸入標準樣本名稱");
            var tray=Read(id);
            var sample=new StandardSample{Name=name.Trim(),TrayId=id,ManifestHash=ManifestHash(id)};
            foreach(var c in tray.Cameras)
            {
                var pixels=Original(tray,c,out var hash);
                sample.Pixels[c.Id.ToString()]=hash??PixelHash(pixels);
            }
            string path=FileFor(id,"standard.json");
            using(var guard=new FileStream(FileFor(id,"review.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None))
            {
                if(File.Exists(path))
                {
                    var old=LoadSample(id);
                    if(old.ManifestHash!=sample.ManifestHash || sample.Pixels.Any(k=>old.Pixels[k.Key]!=k.Value))
                        throw new InvalidDataException("原圖已改變，無法覆寫原樣本");
                }
                Publish(path,sample);
            }
            return sample;
        }
        internal StandardSample LoadSample(string id)
        {
            var s=Json.Load<StandardSample>(FileFor(id,"standard.json"));
            if(s?.TrayId!=id || s.ManifestHash!=ManifestHash(id) || s.Pixels==null || s.Pixels.Count<1 || s.Pixels.Count>3 || s.Pixels.Values.Any(h=>h==null || h.Length!=64))
                throw new InvalidDataException("標準樣本與原盤不符 "+id);
            return s;
        }
        internal List<StandardSample> Samples(Action<string> warn)
        {
            var result=new List<StandardSample>();
            foreach(string directory in Directory.EnumerateDirectories(Root).OrderByDescending(d=>d))
            {
                if(!File.Exists(Path.Combine(directory,"standard.json")))continue;
                try{result.Add(LoadSample(Path.GetFileName(directory)));}
                catch(Exception e){warn(Path.GetFileName(directory)+"　"+e.Message);}
            }
            return result;
        }
    }
}
