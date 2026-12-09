using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace AoiStation
{
    public static class Json
    {
        static JavaScriptSerializer Codec() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }
        public static string Write(object value) { return Codec().Serialize(value); }
        public static T Read<T>(string value) { return Codec().Deserialize<T>(value); }
        public static T Copy<T>(T value) { return Read<T>(Write(value)); }
        public static T Load<T>(string path) { return Read<T>(File.ReadAllText(path)); }
        public static void Save(string path, object value) { File.WriteAllText(path, Write(value), new UTF8Encoding(false)); }
    }
    public enum OriginalImageMode { EveryTray, AbnormalOnly, Off }

    public sealed class ImageStorageOptions
    {
        public OriginalImageMode Original { get; set; }
        public bool SaveNgSlots { get; set; }
        public bool SaveVerdictMap { get; set; }
        public bool SaveDefectCrops { get; set; } = true;

        internal string OriginalDescription => Original == OriginalImageMode.Off ? "關閉整盤原圖" :
            Original == OriginalImageMode.AbnormalOnly ? "原圖僅存異常盤" : "每盤存原圖";
    }

    public class Layout
    {
        public DeviceProfile DeviceSettings {get;set;}
        public DeviceReading[] DeviceReadings {get;set;}
        internal static readonly System.Collections.ObjectModel.ReadOnlyCollection<int> RecipeHeights =
            Array.AsReadOnly(new[]{500,1000});
        internal static void ValidateRecipeHeight(int height)
        {
            if(!RecipeHeights.Contains(height))
                throw new InvalidDataException("每幅行數只可選擇 500 或 1000 行（指定值 "+height+"）");
        }
        public int FrameHeight { get; set; } = 500;
        public int Frames { get; set; } = 10;
        public int Overlap { get; set; } = 50;
        public int Rows { get; set; } = 10;
        public int Columns { get; set; } = 6;
        public string Clock { get; set; } = "Encoder";
        public double? LineRateHz {get;set;}
        public bool OnlyAbnormal { get; set; }
        public ImageStorageOptions ImageStorage { get; set; }
        internal ImageStorageOptions Storage => ImageStorage ?? new ImageStorageOptions
        { Original = OnlyAbnormal ? OriginalImageMode.AbnormalOnly : OriginalImageMode.EveryTray };
        public string MasterName { get; set; }
        public ProductRuleSet ProductRules {get;set;}
        public int[] CameraIds {get;set;}
        internal Layout ForInputs(InputCamera[] inputs)
        {
            var copy=Json.Copy(this);
            if(copy.Cameras==null && copy.CameraIds==null && inputs.All(i=>i.CameraId!=0))
                copy.CameraIds=inputs.Select(i=>i.CameraId).ToArray();
            copy.ValidateGeometry(inputs.Length);return copy;
        }
        public CameraPlan[] Cameras { get; set; }
        public CameraPlan[] ActiveCameras()
        {
            return Cameras?.Where(c => c.Enabled).OrderBy(c => c.Camera).ToArray();
        }
        public int CameraId(int lane) { return ActiveCameras()?[lane].Camera ?? CameraIds?[lane] ?? lane + 1; }
        public int SlotCount() { return ActiveCameras()?.Sum(c => c.Rows * c.Columns) ?? Rows * Columns; }
        public int ColumnOffset(int camera) { return ActiveCameras()?.Where(c => c.Camera < camera).Sum(c => c.Columns) ?? 0; }
        internal void ValidateCameraIds()
        {
            if (Cameras == null) return;
            if (Cameras.Length > 3 || Cameras.Any(c => c == null || c.Camera < 1 || c.Camera > 3) ||
                Cameras.Select(c => c.Camera).Distinct().Count() != Cameras.Length)
                throw new InvalidDataException("主配方相機編號無效或重複");
        }
        public void ApplyArrangement()
        {
            if (Cameras == null) return;
            ValidateCameraIds();
            var active = ActiveCameras();
            if (active.Length == 0) throw new InvalidDataException("主配方至少須啟用一支相機");
            foreach (var plan in active)
            {
                plan.Validate();
                if(plan.SeamReviewLines>FrameHeight)
                    throw new InvalidDataException("CAM "+plan.Camera+" 跨幅補判範圍不可大於每幅行數");
                if(plan.Grid!=null && plan.Grid.Height!=TotalLines)
                    throw new InvalidDataException("CAM "+plan.Camera+" 格線校正參考圖高度與每盤行數不符");
            }
            Rows = active.Max(p => p.Rows);
            Columns = active.Sum(p => p.Columns);
        }
        public int TotalLines { get { return checked(FrameHeight * Frames); } }
        public void Validate(int cameras)
        {
            ValidateRecipeHeight(FrameHeight);
            ValidateGeometry(cameras);
        }

        // Existing archives carry their actual row geometry, including older frame heights.
        internal void ValidateGeometry(int cameras)
        {
            if(ImageStorage!=null && !Enum.IsDefined(typeof(OriginalImageMode),ImageStorage.Original))
                throw new InvalidDataException("整盤原圖保存設定無效");
            ApplyArrangement();
            if(Cameras==null && CameraIds!=null && (CameraIds.Length!=cameras || CameraIds.Any(id=>id<1 || id>3) || CameraIds.Distinct().Count()!=cameras))
                throw new InvalidDataException("原圖相機編號無效或重複");
            if (Cameras != null && ActiveCameras().Length != cameras)
                throw new InvalidDataException("原圖數量與啟用相機不符");
            if (cameras < 1 || cameras > 3 || FrameHeight < 1 || Frames < 1 || Overlap < 0 || Overlap > FrameHeight ||
                Rows < 1 || Columns < 1 || Rows > TotalLines || checked(Rows * Columns) > 20000 ||
                (LineRateHz.HasValue && (LineRateHz<=0 || double.IsNaN(LineRateHz.Value) || double.IsInfinity(LineRateHz.Value))) ||
                (Clock != "Encoder" && Clock != "FixedRate")) throw new InvalidDataException("盤面、分幅、重疊或行頻模式無效");
            ProductRules?.Validate(Enumerable.Range(0,cameras).Select(CameraId));
        }
    }
    public class Box
    {
        public int X { get; set; } public int Y { get; set; }
        public int W { get; set; } public int H { get; set; }
        public int End { get { return checked(Y + H); } }
        public int Right { get { return checked(X + W); } }
        public bool Touches(Box b) { return X < b.Right && b.X < Right && Y < b.End && b.Y < End; }
        public Box Shift(int dx,int dy) { return new Box { X=checked(X+dx), Y=checked(Y+dy), W=W,H=H }; }
        public Box Union(Box b) { int x=Math.Min(X,b.X), y=Math.Min(Y,b.Y); return new Box { X=x,Y=y,W=Math.Max(Right,b.Right)-x,H=Math.Max(End,b.End)-y }; }
        public bool Inside(int width,int height) { return X>=0 && Y>=0 && W>0 && H>0 && (long)X+W<=width && (long)Y+H<=height; }
    }
    public class CellMap
    {
        public int Row {get;set;} public int Column {get;set;} public Box Bounds {get;set;}
    }
    public class RecipeFile
    {
        public string Version {get;set;}
        public string Head {get;set;} public string Middle {get;set;} public string Tail {get;set;}
        public double Exposure {get;set;} public double Gain {get;set;}
        public int RegistrationMargin {get;set;}
        public CellMap[] Cells {get;set;}
    }
    public class Recipe
    {
        public string Name {get;set;} public string Version {get;set;} public string Hash {get;set;}
        public byte[] Original {get;set;} public RecipeFile Parameters {get;set;}
        public Dictionary<string,byte[]> Stages {get;set;} = new Dictionary<string,byte[]>();
        public Dictionary<string,PackageEntry> Packages {get;set;}
        internal Dictionary<string,string> Origins=new Dictionary<string,string>();
        // For an archived recipe this resolves to the immutable directory beside the tray archive.
        public string ParameterPath(string key)
        {
            if(Packages==null || !Packages.ContainsKey(key) || !Origins.ContainsKey(key))
                throw new InvalidDataException("此配方無完整資源資料夾 "+key);
            return Path.Combine(Origins[key],Packages[key].Entry);
        }
        internal Recipe Copy()
        {
            var copy=Json.Copy(this);
            copy.Origins=new Dictionary<string,string>(Origins);
            return copy;
        }
        public static Recipe Load(string path)
        {
            var bytes=File.ReadAllBytes(path);
            RecipeFile p;
            using(var stream=new StreamReader(new MemoryStream(bytes),Encoding.UTF8,true))p=Json.Read<RecipeFile>(stream.ReadToEnd());
            if (p==null || string.IsNullOrWhiteSpace(p.Version)) throw new InvalidDataException("缺少 Recipe 版本");
            if (p.RegistrationMargin<0) throw new InvalidDataException("定位容差不可為負數");
            var r=new Recipe { Name=Path.GetFileName(path),Version=p.Version,Original=bytes,Parameters=p };
            foreach(var s in new[]{p.Head,p.Middle,p.Tail})
            {
                if(string.IsNullOrWhiteSpace(s)) throw new InvalidDataException("頭／中／尾段參照不完整");
                if(r.Stages.ContainsKey(s))continue;
                var content=File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),s));
                if(content.Length==0) throw new InvalidDataException("空白段參照 "+s);
                r.Stages[s]=content;
            }
            RecipePackages.Capture(r,Path.GetDirectoryName(Path.GetFullPath(path)));
            r.SealHash();
            return r;
        }
        internal const string CaptureVersion="AOI/CaptureOnly/1";
        internal bool IsCapturePlaceholder=>Version==CaptureVersion && Name=="僅取像（未選配方）" && Original!=null && Original.Length==0;
        internal static Recipe WithoutDetector()
        {
            var r=new Recipe{Name="僅取像（未選配方）",Version=CaptureVersion,Original=new byte[0],Parameters=new RecipeFile()};
            r.SealHash();return r;
        }
        internal void SealHash()
        {
            Hash=null;
            Hash=RecipeChecksum.Compute(this);
        }
        public CameraPlan GetCameraPlan()
        {
            return Version=="主配方/1" && Name!=null && Name.StartsWith("主配方/CAM ",StringComparison.Ordinal)
                ? Json.Read<CameraPlan>(Encoding.UTF8.GetString(Original)) : null;
        }
        public Recipe Restore()
        {
            var copy=Copy();string expected=copy.Hash;copy.Hash=null;
            if(RecipeChecksum.Compute(copy)!=expected && RecipeChecksum.Compute(copy,true)!=expected)
                throw new InvalidDataException("Recipe 快照校驗失敗 "+Name);
            copy.Hash=expected;
            return copy;
        }
    }
    public class SpanRecord
    {
        public int Frame {get;set;} public int Start {get;set;} public int Count {get;set;}
        public string Issue {get;set;}
    }
    public class DefectObservation
    {
        public int Frame {get;set;}
        public Box Bounds {get;set;}
    }
    // Optional per-product pose in the submitted image. Coordinates are continuous pixel
    // edges, with clockwise-positive rotation and equally scaled x/y axes.
    public sealed class ProductPose
    {
        public bool Valid {get;set;}
        public string DatumId {get;set;}
        public string Reason {get;set;}
        public double? OriginX {get;set;}
        public double? OriginY {get;set;}
        public double? AngleDeg {get;set;}
        internal static bool Finite(double? value)=>value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value);
        internal bool TryMap(double x,double y,out double u,out double v)
        {
            u=v=0;
            if(!Valid || string.IsNullOrWhiteSpace(DatumId) || !Finite(OriginX) || !Finite(OriginY) || !Finite(AngleDeg))return false;
            double dx=x-OriginX.Value,dy=y-OriginY.Value,radians=(AngleDeg.Value%360)*Math.PI/180;
            double cos=Math.Cos(radians),sin=Math.Sin(radians);
            u=dx*cos+dy*sin;v=-dx*sin+dy*cos;
            return Finite(u) && Finite(v);
        }
    }
    public sealed class DefectSource
    {
        public int? ObjectIndex {get;set;}
        public int? RegionIndex {get;set;}
        public int? DefectIndex {get;set;}
        public string JobKey {get;set;}
        public int Frame {get;set;}
        public bool IsSeamReview {get;set;}
        public int SendStart {get;set;}
        public int Height {get;set;}
        public Box LocalBounds {get;set;}
        public ProductPose Pose {get;set;}
        public double? ProductU {get;set;}
        public double? ProductV {get;set;}
        internal static DefectSource From(Job job,Box local,ProductPose pose=null)
        {
            var source=new DefectSource{JobKey=job.Key,Frame=job.Frame,IsSeamReview=job.IsSeamReview,
                SendStart=job.SendStart,Height=job.Pixels.Height,LocalBounds=local.Shift(0,0)};
            if(pose==null)return source;
            if(pose.TryMap(local.X+local.W/2.0,local.Y+local.H/2.0,out double u,out double v))
            {
                source.Pose=new ProductPose{Valid=true,DatumId=pose.DatumId,OriginX=pose.OriginX,
                    OriginY=pose.OriginY,AngleDeg=pose.AngleDeg};
                source.ProductU=u;source.ProductV=v;return source;
            }
            source.Pose=new ProductPose{DatumId=pose.DatumId,Reason=string.IsNullOrWhiteSpace(pose.Reason)?
                "產品基準或姿態資料無效":pose.Reason};
            return source;
        }
        public string BodyDescription()
        {
            if(Pose?.Valid!=true || !ProductPose.Finite(ProductU) || !ProductPose.Finite(ProductV))
                return "本體座標 未知（"+(Pose?.Reason??"未提供產品基準姿態")+"）";
            return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "本體座標 ({0:0.###}, {1:0.###}) 參考 px　基準 {2}　角度 {3:0.###}°",ProductU,ProductV,Pose.DatumId,Pose.AngleDeg);
        }
        public string Describe()
        {
            string origin=IsSeamReview?"補判合圖 第 "+Frame+"＋"+(Frame+1)+" 幅":"原幅送檢 第 "+Frame+" 幅";
            return origin+"　"+Height+" 行（原圖行 "+SendStart+"～"+(SendStart+Height-1)+"）　回傳框 ("+
                LocalBounds.X+", "+LocalBounds.Y+", "+LocalBounds.W+", "+LocalBounds.H+")　TIFF 框 ("+
                LocalBounds.X+", "+(SendStart+LocalBounds.Y)+", "+LocalBounds.W+", "+LocalBounds.H+")　"+BodyDescription();
        }
    }
    public class Defect
    {
        // Optional complete-defect measurements, never the area/length of a clipped frame fragment.
        public decimal? CompleteLengthMm {get;set;}
        public decimal? CompleteAreaMm2 {get;set;}
        public int? DefectIndex {get;set;}
        public string Kind {get;set;} public Box Bounds {get;set;} public List<int> Frames {get;set;}=new List<int>();
        public string Crop {get;set;}
        public List<DefectObservation> AmbiguousObservations {get;set;}
        public List<DefectSource> Sources {get;set;}
        public string Caption() => AmbiguousObservations==null?Kind:Kind+"（跨幅計數待確認，"+AmbiguousObservations.Count+" 筆觀測）";
        public string BodySummary()
        {
            if(Sources==null || Sources.Count==0)return "本體座標 未知";
            string first=Sources[0].BodyDescription();
            return Sources.All(s=>s.BodyDescription()==first)?first:"本體座標依各次送檢來源查閱";
        }
    }
    public class Slot : CellMap
    {
        public string SavedImage { get; set; }
        public string SavedImageSha256 { get; set; }
        public List<ProductRuleResult> RuleResults {get;set;}
        public List<SlotIssue> Issues {get;set;}
        public bool? ProductSeen {get;set;}
        public int Camera {get;set;} public string State {get;set;}="待檢"; public string Reason {get;set;}
        public List<Defect> Defects {get;set;}=new List<Defect>();
        public bool Final {get { return State!="待檢" && State!="檢測中"; } }
        public bool HasIncompleteDefects() => State=="檢測無效" && Defects.Count>0;
    }
    public sealed class SlotIssue
    {
        public int FirstFrame {get;set;}
        public int LastFrame {get;set;}
        public int Start {get;set;}
        public int End {get;set;}
        public string Source {get;set;}
        public string Reason {get;set;}
        internal static SlotIssue FromJob(Job job,string reason) => new SlotIssue {
            FirstFrame=job.Frame,LastFrame=job.Frame+(job.IsSeamReview?1:0),
            Start=job.SendStart,End=job.SendStart+job.Pixels.Height,Source=job.IsSeamReview?"補判":"送檢",Reason=reason};
        internal string Describe() => Source+" 第 "+FirstFrame+(LastFrame==FirstFrame?"":"～"+LastFrame)+" 幅　"+
            Reason+" ["+Start+", "+End+")";
    }
    public sealed class UnassignedObservation
    {
        public int Camera {get;set;}
        public string Kind {get;set;}
        public string Stage {get;set;}
        public string Reason {get;set;}
        public int OffsetX {get;set;}
        public int OffsetY {get;set;}
        public Box Bounds {get;set;}
        public DefectSource Source {get;set;}
        public override string ToString() => "CAM "+Camera+"　幅 "+Source.Frame+"　"+Kind+"　("+Bounds.X+", "+Bounds.Y+")　歸屬待複核";
    }
    public class CameraRecord
    {
        public string[] RequiredAreas {get;set;}
        internal CameraClock Clock;
        CameraTiming savedTiming;
        public CameraTiming Timing {get {return Clock?.Snapshot()??savedTiming;} set {savedTiming=value;}}
        public int Id {get;set;} public Recipe Recipe {get;set;}
        public int Width {get;set;} public string Format {get;set;}
        public string InputPath {get;set;}
        public string PixelSha256 {get;set;}
        public string Image {get;set;} public string VerdictMap {get;set;} public int CompleteFrames {get;set;}
        public List<SpanRecord> Spans {get;set;}=new List<SpanRecord>();
        public ProductCounts Counts {get;set;}
        public List<ContourSubmission> ContourSubmissions {get;set;}
        public List<FrameInspection> Inspections {get;set;}=new List<FrameInspection>();
        public List<UnassignedObservation> Unassigned {get;set;}=new List<UnassignedObservation>();
        public List<InspectionSpan> InspectionSchedule {get;set;}=new List<InspectionSpan>();
        public long? TriggerLine {get;set;} public long? LastValidLine {get;set;}
        public long? CutExclusive {get;set;} public long? FirstTrustedLine {get;set;}
    }
    public class Tray
    {
        internal BurstRecorder BurstRecorder;
        BurstTrace archivedBurst;
        public BurstTrace Burst {get {return BurstRecorder?.Snapshot()??archivedBurst;} set {archivedBurst=value;}}
        internal CameraClock Clock;
        CameraTiming savedTiming;
        public CameraTiming Timing {get {return Clock?.Snapshot()??savedTiming;} set {savedTiming=value;}}
        public string Id {get;set;} public string External {get;set;} public string Parent {get;set;}
        public string Started {get;set;} public Layout Config {get;set;} public string Detector {get;set;}
        public bool CaptureOnly {get;set;} public bool Closed {get;set;} public bool Incomplete {get;set;}
        public bool FrameOnly {get;set;}
        public bool RequiresImageFingerprint {get;set;}
        public string SaveState {get;set;}="取像中"; public string ImagePolicy {get;set;}
        public ProductCounts Counts {get;set;}
        public List<CameraRecord> Cameras {get;set;}=new List<CameraRecord>();
        public List<Slot> Slots {get;set;}=new List<Slot>();
    }
    // All image coordinates and line intervals are zero-based and half-open.
    public class Job
    {
        public InspectionCell[] InspectionCells;
        public string TrayId; public int Camera,Frame,FrameStart,RawStart,SendStart,Overlap;
        public bool IsSeamReview;
        public string Key {get { return TrayId+"/"+Camera+"/"+Frame+"/"+RawStart+(IsSeamReview?"/seam":""); } }
        public Recipe Recipe; public Raster Pixels;
        public CameraPlan CameraPlan { get { return Recipe.GetCameraPlan(); } }
    }
    public class Region
    {
        public int? ObjectIndex,RegionIndex;
        public Box Bounds; public string Stage;
        public ProductPose Pose;
        public List<Defect> Defects=new List<Defect>();
    }
    public class Reply
    {
        public AreaReceipt[] AreaReceipts;
        public FrameOutcome Outcome;
        public string Key; public bool Located; public string Error;
        // Measured displacement of tray registration from nominal camera coordinates.
        public int OffsetX,OffsetY;
        public InspectionContour[] Contours;
        public List<Region> Regions=new List<Region>();
    }
    public interface IDetector
    {
        string Version {get;}
        // A read-only preflight independent of active inspection instances. Throw with the load reason on failure.
        void ValidateRecipe(int camera,Recipe snapshot);
        System.Threading.Tasks.Task<Reply> InspectAsync(Job input, System.Threading.CancellationToken cancellation);
    }
    public interface IResultSink { void Publish(string trayId, Slot finalSlot); }
}
