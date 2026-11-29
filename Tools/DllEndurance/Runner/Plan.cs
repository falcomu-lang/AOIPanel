using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace AoiEndurance
{
    public sealed class Sample
    {
        public string File { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int Stride { get; set; }
        public int Channels { get; set; }
        public bool? ExpectedPass { get; set; }
        public string ExpectedGrade { get; set; }
    }

    public sealed class Plan
    {
        public string Provider { get; set; }
        public string Recipe { get; set; }
        public string Device { get; set; } = "Cpu";
        public int Calls { get; set; }
        // Omitted/zero preserves the original single-inspector test.
        public int InspectorsPerCamera { get; set; }
        public int TimeoutMs { get; set; } = 30000;
        public int AbortAfterMs { get; set; } = 120000;
        public Sample[] Images { get; set; }

        internal static Plan Load(string path)
        {
            var plan = Files.Json.Deserialize<Plan>(File.ReadAllText(path));
            if (plan == null || !(plan.Provider == "Fixture" || plan.Provider == "VisionAuto") ||
                plan.Calls < 1 || plan.Calls == int.MaxValue || plan.InspectorsPerCamera<0 || plan.InspectorsPerCamera>3 ||
                plan.Calls<3*plan.InspectorsPerCamera || plan.TimeoutMs < 1 || plan.AbortAfterMs <= plan.TimeoutMs ||
                !new[]{"Cpu","OpenCL","DirectML"}.Contains(plan.Device) || plan.Images == null || plan.Images.Length == 0)
                throw new InvalidDataException("Invalid provider, device, count, deadlines or image list.");
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            plan.Recipe = Existing(dir, plan.Recipe);
            foreach (var s in plan.Images)
            {
                if (s == null || !s.ExpectedPass.HasValue || !new[]{"OK","NG","WARN","REVIEW"}.Contains(s.ExpectedGrade) ||
                    s.Width < 1 || s.Height < 1 || !(s.Channels == 1 || s.Channels == 3) || s.Stride < (long)s.Width*s.Channels)
                    throw new InvalidDataException("Invalid image geometry or missing expected verdict.");
                s.File = Existing(dir, s.File);
                long bytes = (long)s.Stride*s.Height;
                if (bytes > int.MaxValue || new FileInfo(s.File).Length != bytes)
                    throw new InvalidDataException("Raw file size does not match stride times height: " + s.File);
            }
            return plan;
        }

        internal Lane[] Lanes(string root)
        {
            int count=Math.Max(1,3*InspectorsPerCamera);
            var lanes=new Lane[count];
            int offset=0;
            for(int i=0;i<count;i++)
            {
                var lane=new Lane { Camera=i%3+1, Slot=i/3+1, Offset=offset,
                    Calls=Calls/count+(i<Calls%count?1:0) };
                lane.Directory=InspectorsPerCamera==0 ? root : Path.Combine(root,"cam"+lane.Camera+"-inspector"+lane.Slot);
                lanes[i]=lane;
                offset+=lane.Calls;
            }
            return lanes;
        }

        static string Existing(string dir, string file)
        {
            if (string.IsNullOrWhiteSpace(file)) throw new InvalidDataException("Missing file path.");
            string path = Path.GetFullPath(Path.Combine(dir,file));
            if (!File.Exists(path)) throw new FileNotFoundException("Missing input",path);
            return path;
        }
    }

    internal sealed class Lane
    {
        internal int Camera,Slot,Offset,Calls;
        internal string Directory;
    }

    internal static class Files
    {
        [ThreadStatic] static JavaScriptSerializer serializer;
        internal static JavaScriptSerializer Json => serializer ?? (serializer=new JavaScriptSerializer());
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        internal static string Now() => DateTimeOffset.UtcNow.ToString("o");
        internal static void Save(string path, object value)
        {
            string temporary=path+".tmp";
            File.WriteAllText(temporary,Json.Serialize(value),Utf8);
            File.Move(temporary,path);
        }
        internal static StreamWriter Journal(string path) => new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read),Utf8){AutoFlush=true};
    }
}
