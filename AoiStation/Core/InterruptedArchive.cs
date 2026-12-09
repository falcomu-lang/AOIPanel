using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;

namespace AoiStation
{
    internal sealed class InterruptedRow
    {
        public string Id,External;
        public override string ToString()=>Id+"　"+External;
    }
    internal sealed class PreparedFiles
    {
        public string Id {get;set;}
        public string ManifestHash {get;set;}
        public Dictionary<string,string> Files {get;set;}
    }
    internal sealed class BurstCheckpoint
    {
        public string TrayId {get;set;}
        public BurstTrace Trace {get;set;}
    }
    internal sealed class RecoveredCamera
    {
        public int Camera {get;set;}
        public List<SpanRecord> Valid {get;set;}=new List<SpanRecord>();
        public int Height {get;set;}
        public bool TiffVerified {get;set;}
        public string Error {get;set;}
        internal string Description()
        {
            int lines=Valid.Sum(v=>v.Count);
            return "CAM "+Camera+"　"+(TiffVerified?"TIFF 已核對":lines>0?"可由行紀錄還原":"無可恢復影像")+
                "　有效 "+lines+" / "+Height+" 行　"+string.Join("、",Valid.Select(v=>v.Start+"–"+(v.Start+v.Count-1)))+
                (Error==null?"":"　"+Error);
        }
    }
    internal sealed class RecoveryReport
    {
        public string TrayId {get;set;}
        public bool Ready {get;set;}
        public string Issue {get;set;}
        public BurstTrace Burst {get;set;}
        public string TimingIssue {get;set;}
        internal string ExportPath;
        public List<RecoveredCamera> Cameras {get;set;}=new List<RecoveredCamera>();
        internal string Describe()=>TrayId+"　"+(Ready?"待發布；紀錄與全部輸出已核對":"中斷，尚未發布")+
            (Issue==null?"":"　"+Issue)+"\n"+string.Join("\n",Cameras.Select(c=>c.Description()))+
            (Burst==null?"":"\n最後已保存的開盤時序（未觀測欄位可能尚未寫入）\n"+Burst.Describe(true))+
            (TimingIssue==null?"":"\n"+TimingIssue);
    }
    public partial class Archive
    {
        internal Action BeforeAccept,BeforePrepare,BeforePublish;
        internal Action BeforeBurstWrite;
        internal Action<int> BeforeRowFlush;
        static string DigestFile(string path)
        {
            using(var sha=SHA256.Create())using(var stream=File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
        }
        static void Install(string temp,string path,string backup=null)
        {
            if(File.Exists(path))File.Replace(temp,path,backup);else File.Move(temp,path);
        }
        static void DurableJson(string path,object value,string backup=null)
        {
            string temp=path+".writing";
            byte[] bytes=Encoding.UTF8.GetBytes(Json.Write(value));
            using(var f=File.Create(temp)){f.Write(bytes,0,bytes.Length);f.Flush(true);}
            Install(temp,path,backup);
        }
        internal void SaveBurstCheckpoint(string id,BurstTrace trace)
        {
            using(TrackWrite(id,null,"保存開盤時序"))
            {
                BeforeBurstWrite?.Invoke();
                DurableJson(FileFor(id,"burst.json"),new BurstCheckpoint{TrayId=id,Trace=trace},FileFor(id,"burst.previous.json"));
            }
        }
        void ReadBurstCheckpoint(Tray t,RecoveryReport report)
        {
            report.Burst=t.Burst;
            foreach(string name in new[]{"burst.json","burst.previous.json"})
            {
                string path=FileFor(t.Id,name);
                if(!File.Exists(path))continue;
                try
                {
                    var checkpoint=Json.Load<BurstCheckpoint>(path);
                    var trace=checkpoint?.Trace;
                    if(checkpoint?.TrayId!=t.Id || trace?.Cameras==null || trace.EdgeTime!=t.Burst?.EdgeTime ||
                        !trace.Cameras.Select(c=>c.Camera).SequenceEqual(t.Cameras.Select(c=>c.Id)))
                        throw new InvalidDataException("盤號、開盤時間或相機不符");
                    report.Burst=trace;
                    if(name=="burst.previous.json")report.TimingIssue="最新時序暫存無法核對，已讀取前一版";
                    return;
                }
                catch(Exception ex){report.TimingIssue="時序暫存無法核對，僅顯示受理時紀錄　"+ex.Message;}
            }
        }
        internal FileStream Accept(Tray t)
        {
            using(TrackWrite(t.Id,null,"保存受理紀錄"))
            {
                Directory.CreateDirectory(Path.Combine(Root,t.Id));
                var owner=new FileStream(FileFor(t.Id,"owner.lock"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                try{BeforeAccept?.Invoke();DurableJson(FileFor(t.Id,"accepted.json"),t);return owner;}
                catch{owner.Dispose();throw;}
            }
        }
        internal void RecordRows(string id,int camera,int start,Raster pixels,int first,int count)
        {
            string path=FileFor(id,"CAM"+camera+".rows");
            int size=checked(count*pixels.Stride),offset=checked(first*pixels.Stride);
            var header=new[]{camera,start,count,pixels.Stride};
            byte[] bytes=new byte[16];Buffer.BlockCopy(header,0,bytes,0,bytes.Length);
            using(TrackWrite(id,camera,"保存行紀錄　原圖行 "+start+"–"+(start+count-1)))
            using(var sha=SHA256.Create())
            using(var f=new FileStream(path,FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read))
            {
                long previous=f.Seek(0,SeekOrigin.End);
                try
                {
                    sha.TransformBlock(bytes,0,bytes.Length,null,0);
                    sha.TransformBlock(pixels.Bytes,offset,size,null,0);sha.TransformFinalBlock(new byte[0],0,0);
                    f.Write(bytes,0,bytes.Length);f.Write(pixels.Bytes,offset,size);f.Write(sha.Hash,0,32);BeforeRowFlush?.Invoke(camera);f.Flush(true);
                }
                catch{f.SetLength(previous);throw;}
            }
        }
        internal List<InterruptedRow> Interrupted(string query,Action<string,string> issue)
        {
            var rows=new List<InterruptedRow>();
            foreach(var dir in Directory.EnumerateDirectories(Root))
            {
                var id=Path.GetFileName(dir);
                if(File.Exists(Path.Combine(dir,"tray.json")) || !File.Exists(Path.Combine(dir,"accepted.json")))continue;
                try
                {
                    using(OpenInterrupted(id,true))
                    {
                        var t=Header(id);
                        if(HistoryRow.Matches(id,t.External,query))rows.Add(new InterruptedRow{Id=id,External=t.External});
                    }
                }
                catch(IOException e) when((e.HResult&65535)==32 || (e.HResult&65535)==33){} // another writer or reviewer
                catch(Exception e){if(!File.Exists(Path.Combine(dir,"tray.json")))issue?.Invoke(id,e.Message);}
            }
            return rows.OrderByDescending(r=>r.Id).ToList();
        }
        FileStream OpenInterrupted(string id,bool readOnly=false)
        {
            var file=new FileStream(FileFor(id,"owner.lock"),FileMode.Open,readOnly?FileAccess.Read:FileAccess.ReadWrite,readOnly?FileShare.Read:FileShare.None);
            if(File.Exists(FileFor(id,"tray.json"))){file.Dispose();throw new InvalidOperationException("本盤已發布");}
            return file;
        }
        Tray Header(string id)
        {
            var t=Json.Load<Tray>(FileFor(id,"accepted.json"));
            if(t?.Id!=id || t.Config==null || t.Cameras==null || t.Cameras.Count<1 || t.Cameras.Count>3 ||
                t.Cameras.Any(c=>c==null || c.Id<1 || c.Id>3) || t.Cameras.Select(c=>c.Id).Distinct().Count()!=t.Cameras.Count)
                throw new InvalidDataException("受理紀錄損壞");
            return t;
        }
        static bool Fill(Stream f,byte[] buffer,int offset,int count)
        {
            while(count>0){int n=f.Read(buffer,offset,count);if(n==0)return false;offset+=n;count-=n;}
            return true;
        }
        RecoveredCamera ReadRows(Tray t,CameraRecord cam,string export)
        {
            var result=new RecoveredCamera{Camera=cam.Id,Height=t.Config.TotalLines};
            string path=FileFor(t.Id,"CAM"+cam.Id+".rows");
            if(!File.Exists(path))return result;
            var fmt=(PixelFormat)new PixelFormatConverter().ConvertFromInvariantString(cam.Format);
            var pixels=new Raster(cam.Width,result.Height,fmt);
            using(var f=File.OpenRead(path))
            {
                byte[] header=new byte[16],digest=new byte[32];int end=0;
                while(f.Position<f.Length)
                {
                    if(!Fill(f,header,0,16)){result.Error="尾段未寫完";break;}
                    int y=BitConverter.ToInt32(header,4),n=BitConverter.ToInt32(header,8);
                    if(BitConverter.ToInt32(header,0)!=cam.Id || y<end || n<=0 || (long)y+n>pixels.Height || BitConverter.ToInt32(header,12)!=pixels.Stride)
                    {result.Error="行紀錄範圍無效";break;}
                    int offset=y*pixels.Stride,size=n*pixels.Stride;
                    bool ok=Fill(f,pixels.Bytes,offset,size) && Fill(f,digest,0,32);
                    if(ok)using(var sha=SHA256.Create())
                    {
                        sha.TransformBlock(header,0,16,null,0);sha.TransformBlock(pixels.Bytes,offset,size,null,0);
                        sha.TransformFinalBlock(new byte[0],0,0);ok=digest.SequenceEqual(sha.Hash);
                    }
                    if(!ok){Array.Clear(pixels.Bytes,offset,size);result.Error="尾段不完整或像素校驗失敗";break;}
                    if(result.Valid.Count>0 && end==y)result.Valid.Last().Count+=n;
                    else result.Valid.Add(new SpanRecord{Start=y,Count=n});
                    end=y+n;
                }
            }
            if(result.Valid.Count==0)return result;
            string tiff=FileFor(t.Id,"CAM"+cam.Id+".tif");
            if(File.Exists(tiff))
            {
                try
                {
                    var saved=Raster.Load(tiff,cam.Format);
                    result.TiffVerified=saved.Width==pixels.Width && saved.Height==pixels.Height && saved.Bytes.SequenceEqual(pixels.Bytes);
                    if(!result.TiffVerified)result.Error="TIFF 與行紀錄不符";
                }
                catch(Exception e){result.Error="TIFF 無法讀取　"+e.Message;}
            }
            if(export!=null)pixels.Save(Path.Combine(export,"CAM"+cam.Id+".tif"));
            return result;
        }
        static void SaveTiff(System.Windows.Media.Imaging.BitmapSource image,string path)
        {
            string temp=path+".writing";Raster.SaveBitmap(image,temp);
            using(var f=new FileStream(temp,FileMode.Open,FileAccess.Write,FileShare.None))f.Flush(true);
            Install(temp,path);
        }
        internal void PreparePublish(Tray t)
        {
            using(TrackWrite(t.Id,null,"核對及發布封存"))
            {
                BeforePrepare?.Invoke();
                string pending=FileFor(t.Id,"tray.tmp");
                DurableJson(pending,t);
                var files=SavedImageFiles(t).Distinct().ToDictionary(name=>name,name=>DigestFile(FileFor(t.Id,name)));
                DurableJson(FileFor(t.Id,"ready.json"),new PreparedFiles{Id=t.Id,ManifestHash=DigestFile(pending),Files=files});
                BeforePublish?.Invoke();
                File.Move(pending,FileFor(t.Id,"tray.json"));
            }
        }
        Tray VerifyPrepared(string id)
        {
            var p=Json.Load<PreparedFiles>(FileFor(id,"ready.json"));
            var pending=FileFor(id,"tray.tmp");
            if(p?.Id!=id || p.Files==null || p.ManifestHash!=DigestFile(pending))throw new InvalidDataException("待發布紀錄校驗失敗");
            var t=Json.Load<Tray>(pending);
            var names=SavedImageFiles(t);
            if(t.Id!=id || !t.Closed || !new HashSet<string>(names).SetEquals(p.Files.Keys) ||
                p.Files.Any(k=>DigestFile(FileFor(id,k.Key))!=k.Value))throw new InvalidDataException("待發布影像校驗失敗");
            return t;
        }
        static IEnumerable<string> SavedImageFiles(Tray tray) =>
            tray.Cameras.SelectMany(c=>new[]{c.Image,c.VerdictMap})
                .Concat(tray.Slots.Select(s=>s.SavedImage))
                .Concat(tray.Slots.SelectMany(s=>s.Defects.Select(d=>d.Crop))).Where(n=>n!=null);
        internal RecoveryReport Recover(string id,bool export=false)
        {
            using(OpenInterrupted(id,true))
            {
                var t=Header(id);var report=new RecoveryReport{TrayId=id};
                ReadBurstCheckpoint(t,report);
                string final=export?Path.Combine(Root,id,"Recovered",Guid.NewGuid().ToString("N")):null;
                string dest=export?final+".writing":null;
                if(export)Directory.CreateDirectory(dest);
                foreach(var c in t.Cameras)report.Cameras.Add(ReadRows(t,c,dest));
                if(File.Exists(FileFor(id,"ready.json")))
                {
                    try{var prepared=VerifyPrepared(id);report.Ready=true;report.Burst=prepared.Burst??report.Burst;}
                    catch(Exception e){report.Issue=e.Message;}
                }
                if(export)
                {
                    DurableJson(Path.Combine(dest,"recovery.json"),report);
                    Directory.Move(dest,final);report.ExportPath=final;
                }
                return report;
            }
        }
        internal void FinishRecovered(string id)
        {
            using(OpenInterrupted(id)){VerifyPrepared(id);File.Move(FileFor(id,"tray.tmp"),FileFor(id,"tray.json"));CleanupJournal(id);}
        }
        internal void CleanupJournal(string id)
        {
            // Only transient files owned by this transaction. The completed manifest is authoritative.
            foreach(var name in new[]{"CAM1.rows","CAM2.rows","CAM3.rows","accepted.json","ready.json","burst.json","burst.previous.json","burst.json.writing"})
            {
                try{File.Delete(FileFor(id,name));}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
