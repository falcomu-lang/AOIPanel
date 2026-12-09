using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AoiStation
{
    internal class HistoryRow
    {
        public string Id,External,Parent,Label;
        public override string ToString()=>Label+"　"+Id;
        public bool HasFrames;
        internal static bool Matches(string id,string external,string query) =>
            string.IsNullOrEmpty(query) || id.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 ||
            (external??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
    }
    public partial class Archive
    {
        public readonly string Root;
        readonly object eventLock=new object();
        public Archive(string root)
        {
            Root=Path.GetFullPath(root);Directory.CreateDirectory(Root);
            if(Directory.Exists(PendingFolder))ScheduleEventRetry();
        }
        public string FileFor(string id,string name)
        {
            if(string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id) || new[]{id,name}.Any(p=>p=="." || p==".." || Path.GetFileName(p)!=p || p.IndexOfAny(Path.GetInvalidFileNameChars())>=0))
                throw new InvalidDataException("紀錄路徑無效");
            return Path.Combine(Root,id,name);
        }
        readonly Dictionary<string,Tuple<long,long,HistoryRow>> index=new Dictionary<string,Tuple<long,long,HistoryRow>>();
        public Tray Read(string id)
        {
            var t=Json.Load<Tray>(FileFor(id,"tray.json"));
            if(t==null || t.Id!=id)throw new InvalidDataException("流水號不符");
            if(t.Config==null || t.Cameras==null || t.Cameras.Count<1 || t.Cameras.Count>3 || t.Slots==null ||
                t.Config.Cameras?.Any(p=>p==null)==true ||
                t.Cameras.Any(c=>c==null || c.Recipe?.Parameters==null || c.Recipe.Hash?.Length!=64 || c.Recipe.Original==null ||
                    c.Spans==null || c.Spans.Any(span=>span==null) || c.Inspections==null || c.Unassigned==null ||
                    c.Unassigned.Any(o=>o?.Source?.LocalBounds==null || o.Camera!=c.Id || o.Bounds==null || !o.Bounds.Inside(c.Width,t.Config.TotalLines)) ||
                    c.Inspections.Any(f=>f?.Outcome?.Defects==null || f.Outcome.Defects.Any(InvalidBox))) ||
                t.Slots.Any(s=>s?.Bounds==null || s.Defects==null || s.Defects.Any(InvalidBox)))
                throw new InvalidDataException("盤紀錄欄位不完整");
            foreach(var c in t.Cameras)c.Recipe.GetCameraPlan()?.Validate();
            return t;
        }
        static bool InvalidBox(Defect d) => d?.Bounds==null || d.Frames==null || d.AmbiguousObservations?.Any(o=>o?.Bounds==null)==true ||
            d.Sources?.Any(s=>s?.LocalBounds==null || string.IsNullOrEmpty(s.JobKey) || s.Frame<1 || s.Height<1)==true;
        HistoryRow ReadRow(string id,FileInfo manifest)
        {
            lock(index)
                if(index.TryGetValue(id,out var old) && old.Item1==manifest.Length && old.Item2==manifest.LastWriteTimeUtc.Ticks)
                    return old.Item3;
            var tray=Read(id);
            var row=new HistoryRow{Id=id,External=tray.External,Parent=tray.Parent,HasFrames=tray.FrameOnly && !tray.CaptureOnly,Label=(tray.CaptureOnly?"僅取像":tray.External)+" "+tray.Config.MasterName+" "+string.Join("／",tray.Cameras.Select(c=>c.Recipe.Version))};
            lock(index)index[id]=Tuple.Create(manifest.Length,manifest.LastWriteTimeUtc.Ticks,row);
            return row;
        }
        IEnumerable<T> Scan<T>(Func<string,FileInfo,T> read,Action<string,string> issue)
        {
            foreach(var d in Directory.GetDirectories(Root).OrderByDescending(Path.GetFileName))
            {
                string id=Path.GetFileName(d);
                if(id==RecipePackages.CacheFolder || id==PendingEvents)continue;
                T result;
                try
                {
                    var file=new FileInfo(FileFor(id,"tray.json"));
                    if(!file.Exists){if(!File.Exists(FileFor(id,"accepted.json")))issue?.Invoke(id,"尚無完成紀錄");continue;}
                    result=read(id,file);
                }
                catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                    ex is InvalidOperationException || ex is InvalidDataException || ex is FormatException || ex is OverflowException)
                {issue?.Invoke(id,ex.GetBaseException().Message);continue;}
                yield return result;
            }
        }
        internal IEnumerable<HistoryRow> Rows(string query,Action<string,string> issue) =>
            Scan(ReadRow,issue).Where(t=>HistoryRow.Matches(t.Id,t.External,query));
        public IEnumerable<Tray> Search(string query,Action<string,string> issue=null) =>
            Scan((id,file)=>Read(id),issue).Where(t=>HistoryRow.Matches(t.Id,t.External,query));
        public void Event(string tray,string message)
        {
            lock(eventLock)using(var log=OpenEvents())
            {
                PositionForAppend(log);
                var bytes=System.Text.Encoding.UTF8.GetBytes(Json.Write(new {at=DateTimeOffset.Now.ToString("o"),tray,message})+"\n");
                log.Write(bytes,0,bytes.Length);
            }
        }
        internal Action<int> BeforeTiffWrite;
        internal void Save(Run run,Action<long> checkOutputs,Action<long> outputWritten)
        {
            var t=Json.Copy(run.Tray);
            string dir=Path.Combine(Root,t.Id);
            Directory.CreateDirectory(dir);
            var quantities=t.Counts=ProductCounts.For(t);
            var storage=t.Config.Storage;
            bool abnormal=quantities.Missing>0 || quantities.Unexpected>0 || t.CaptureOnly || t.Cameras.Any(c=>c.Inspections.Any(f=>f.Verdict=="NG")) ||
                t.Cameras.Any(c=>c.InspectionSchedule.Any(f=>!string.IsNullOrEmpty(f.Error))) ||
                t.Incomplete || t.Cameras.Any(c=>c.Unassigned.Count>0) || t.Slots.Any(s=>s.State=="NG" || s.State=="缺片" || s.State=="檢測無效");
            bool originals=storage.Original==OriginalImageMode.EveryTray ||
                (storage.Original==OriginalImageMode.AbnormalOnly && abnormal);
            t.ImagePolicy=originals?"已保存原圖":storage.Original==OriginalImageMode.Off?
                "整盤原圖關閉，已保存判定":"僅異常盤：本盤正常，未保存原圖";
            t.RequiresImageFingerprint=true;
            var files=t.Cameras.ToDictionary(c=>c.Id,c=>PlanImageOutputs(t,c,
                run.Channels.Single(ch=>ch.Record.Id==c.Id).Canvas,storage,originals));
            checkOutputs(files.Values.Sum(outputs=>outputs.Sum(output=>output.Bytes)));
            foreach(var c in t.Cameras)
            {
                c.Counts=ProductCounts.For(t,c.Id);
                var chan=run.Channels.Single(ch=>ch.Record.Id==c.Id);
                chan.WriterWait.Dispose();
                if(originals || t.Parent!=null)c.PixelSha256=PixelHash(chan.Canvas);
                using(files[c.Id].Count>0?chan.Record.Clock.Begin(Stage.Tiff):null)
                {
                    foreach(var output in files[c.Id])
                    {
                        using(TrackWrite(t.Id,c.Id,"保存影像　"+output.Name))output.Write();
                        outputWritten(output.Bytes);
                    }
                }
                c.Timing=chan.Record.Timing;
            }
            t.Timing=run.Tray.Timing;t.SaveState="已保存";
            run.Tray.BurstRecorder?.FinishCheckpoints();
            t.Burst=run.Tray.Burst;
            // Publish manifest last. Partial output never appears as a completed tray.
            PreparePublish(t);
            CleanupJournal(t.Id);run.Owner.Dispose();
        }

        sealed class ImageOutput
        {
            internal long Bytes;
            internal string Name;
            internal Action Write;
        }

        List<ImageOutput> PlanImageOutputs(Tray tray,CameraRecord camera,Raster raster,ImageStorageOptions storage,bool originals)
        {
            var files=new List<ImageOutput>();
            var bitmap=new Lazy<BitmapSource>(raster.Bitmap);
            var slots=tray.Slots.Where(s=>s.Camera==camera.Id).ToArray();
            long CropBudget(Box box)=>Station.TiffBudget((long)box.W*(raster.Format.BitsPerPixel/8),box.H);
            if(originals)
            {
                camera.Image="CAM"+camera.Id+".tif";
                files.Add(new ImageOutput{Name=camera.Image,Bytes=Station.TiffBudget(raster.Stride,raster.Height),Write=()=>{
                    BeforeTiffWrite?.Invoke(camera.Id);
                    SaveTiff(bitmap.Value,FileFor(tray.Id,camera.Image));
                }});
            }
            if(storage.SaveVerdictMap)
            {
                camera.VerdictMap="CAM"+camera.Id+"-verdict.png";
                files.Add(new ImageOutput{Name=camera.VerdictMap,Bytes=VerdictMapBudget(raster.Width,raster.Height),
                    Write=()=>SaveVerdictMap(tray,camera,slots,raster,FileFor(tray.Id,camera.VerdictMap))});
            }
            foreach(var slot in slots)
            {
                if(storage.SaveNgSlots && !tray.CaptureOnly && !tray.FrameOnly && slot.State=="NG" &&
                    slot.Bounds.Inside(raster.Width,raster.Height) && ProductCounts.RowsCovered(camera,slot.Bounds))
                {
                    slot.SavedImage=$"CAM{camera.Id}-R{slot.Row}C{slot.Column}-NG.tif";
                    files.Add(new ImageOutput{Name=slot.SavedImage,Bytes=CropBudget(slot.Bounds),Write=()=>{
                        var crop=raster.Sample(slot.Bounds,slot.Bounds.W,slot.Bounds.H);
                        slot.SavedImageSha256=PixelHash(crop);
                        SaveTiff(crop.Bitmap(),FileFor(tray.Id,slot.SavedImage));
                    }});
                }
                if(storage.SaveDefectCrops)
                    for(int i=0;i<slot.Defects.Count;i++)
                    {
                        var defect=slot.Defects[i];
                        var q=defect.Bounds;
                        defect.Crop=$"R{slot.Row}C{slot.Column}-{i+1}.tif";
                        files.Add(new ImageOutput{Name=defect.Crop,Bytes=CropBudget(q),Write=()=>SaveTiff(
                            raster.Sample(q,q.W,q.H).Bitmap(),FileFor(tray.Id,defect.Crop))});
                    }
            }
            return files;
        }

        const int MapHeader=60;
        const int MinimumMapWidth=380;
        static Size MapSize(int width,int height)
        {
            double scale=Math.Min(1,2400d/Math.Max(width,height));
            return new Size(Math.Max(1,(int)(width*scale)),Math.Max(1,(int)(height*scale)));
        }
        internal static long VerdictMapBudget(int width,int height)
        {
            var size=MapSize(width,height);
            return Station.TiffBudget(4*(long)Math.Max(MinimumMapWidth,size.Width),(int)size.Height+MapHeader);
        }
        static void SaveVerdictMap(Tray tray,CameraRecord camera,Slot[] slots,Raster raster,string path)
        {
            var size=MapSize(raster.Width,raster.Height);
            int width=(int)size.Width,height=(int)size.Height;
            int frameWidth=Math.Max(width,MinimumMapWidth);
            double left=(frameWidth-width)/2d;
            var preview=raster.Sample(new Box{W=raster.Width,H=raster.Height},width,height);
            double sx=size.Width/raster.Width,sy=size.Height/raster.Height;
            var surface=new DrawingVisual();
            using(var drawing=surface.RenderOpen())
            {
                drawing.DrawRectangle(Brushes.White,null,new Rect(0,0,frameWidth,height+MapHeader));
                WriteMapText(drawing,"CAM "+camera.Id+" 整盤判定　"+(tray.External??tray.Id),new Point(6,4),Brushes.Black,16);
                WriteMapText(drawing,"綠 OK　紅 NG　灰 其他　格位沿用盤面列行",new Point(6,29),Brushes.Black,13);
                drawing.DrawImage(preview.Bitmap(),new Rect(left,MapHeader,width,height));
                foreach(var slot in slots)
                {
                    var box=slot.Bounds;
                    if(!box.Inside(raster.Width,raster.Height))continue;
                    string state=tray.CaptureOnly || tray.FrameOnly?"未檢測":ProductCounts.DisplayState(tray,slot);
                    Brush color=state=="OK"?Brushes.ForestGreen:state=="NG"?Brushes.Red:Brushes.DimGray;
                    var bounds=new Rect(left+box.X*sx,MapHeader+box.Y*sy,box.W*sx,box.H*sy);
                    drawing.DrawRectangle(null,new Pen(color,2),bounds);
                    if(bounds.Width>=52 && bounds.Height>=22)
                    {
                        drawing.PushClip(new RectangleGeometry(bounds));
                        drawing.DrawRectangle(Brushes.White,null,new Rect(bounds.X+2,bounds.Y+2,Math.Min(126,bounds.Width-4),18));
                        WriteMapText(drawing,$"R{slot.Row}C{slot.Column} {state}",new Point(bounds.X+4,bounds.Y+2),color,13);
                        drawing.Pop();
                    }
                }
            }
            var bmp=new RenderTargetBitmap(frameWidth,height+MapHeader,96,96,PixelFormats.Pbgra32);
            bmp.Render(surface);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            string temp=path+".writing";
            using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
            {encoder.Save(stream);stream.Flush(true);}
            Install(temp,path);
        }
        static void WriteMapText(DrawingContext drawing,string text,Point position,Brush brush,int size)
        {
            drawing.DrawText(new FormattedText(text,CultureInfo.GetCultureInfo("zh-TW"),FlowDirection.LeftToRight,
                new Typeface("Microsoft JhengHei"),size,brush,1),position);
        }

        internal static bool CanExportSlot(Tray tray,Slot slot)
        {
            if(tray==null || slot==null)return false;
            var camera=tray.Cameras.Single(c=>c.Id==slot.Camera);
            return slot.Bounds.Inside(camera.Width,tray.Config.TotalLines) &&
                (slot.SavedImage!=null || (camera.Image!=null && ProductCounts.RowsCovered(camera,slot.Bounds)));
        }

        internal void ExportSlotImage(Tray tray,Slot slot,Raster loadedOriginal,string destination)
        {
            if(!CanExportSlot(tray,slot))throw new InvalidDataException("此片位沒有完整原圖可另存");
            string target=Path.GetFullPath(destination);
            string extension=Path.GetExtension(target);
            if(!string.Equals(extension,".tif",StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension,".tiff",StringComparison.OrdinalIgnoreCase))
                throw new IOException("單枚原圖請使用 .tif 或 .tiff 副檔名");
            if(target.StartsWith(Root.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
                throw new IOException("請另存到歷史封存目錄以外的位置");
            var camera=tray.Cameras.Single(c=>c.Id==slot.Camera);
            var box=slot.Bounds;
            Raster crop;
            if(slot.SavedImage!=null)
            {
                crop=Raster.Load(FileFor(tray.Id,slot.SavedImage),camera.Format);
                if(crop.Width!=box.W || crop.Height!=box.H || !string.Equals(slot.SavedImageSha256,PixelHash(crop),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("單枚存圖與封存像素指紋不符");
            }
            else
            {
                var original=loadedOriginal??Original(tray,camera);
                crop=original.Sample(box,box.W,box.H);
            }
            string temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                Raster.SaveBitmap(crop.Bitmap(),temp);
                using(var file=new FileStream(temp,FileMode.Open,FileAccess.Write,FileShare.None))file.Flush(true);
                Install(temp,target);
            }
            finally {if(File.Exists(temp))File.Delete(temp);}
        }
    }
}
