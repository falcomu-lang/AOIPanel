using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AoiStation
{
    public class CameraPlan
    {
        public int Camera { get; set; }
        public bool Enabled { get; set; }
        public int Columns { get; set; } = 3;
        public int Rows { get; set; } = 10;
        public int ExpectedProducts { get; set; } = 30;
        // Local slot numbers run left to right, then top to bottom, starting at one.
        public int[] FixedEmptySlots { get; set; }
        public GridCalibration Grid { get; set; }
        public int SeamReviewLines { get; set; }
        public int RegistrationMargin { get; set; }
        public string Mode { get; set; } = "頭中尾";
        public string Head { get; set; }
        public string Middle { get; set; }
        public string Tail { get; set; }
        public string Full { get; set; }

        IEnumerable<KeyValuePair<string,string>> RequiredParameters()
        {
            switch (Mode)
            {
                case "全幅":
                    yield return new KeyValuePair<string,string>("全幅",Full);
                    break;
                case "頭尾":
                case "頭中尾":
                    yield return new KeyValuePair<string,string>("頭段",Head);
                    if(Mode=="頭中尾")yield return new KeyValuePair<string,string>("中段",Middle);
                    yield return new KeyValuePair<string,string>("尾段",Tail);
                    break;
                default: throw new InvalidDataException("CAM " + Camera + " 檢測模式無效");
            }
        }
        public IEnumerable<string> ParameterFiles() { return RequiredParameters().Select(part=>part.Value); }

        internal void Validate()
        {
            if (Rows < 1 || Columns < 1 || (long)Rows * Columns > 20000 ||
                ExpectedProducts < 0 || ExpectedProducts > (long)Rows * Columns)
                throw new InvalidDataException("CAM " + Camera + " 的排列或預計產品片數無效");
            if (FixedEmptySlots != null && (FixedEmptySlots.Length != Rows * Columns - ExpectedProducts ||
                FixedEmptySlots.Distinct().Count() != FixedEmptySlots.Length ||
                FixedEmptySlots.Any(n => n < 1 || n > Rows * Columns)))
                throw new InvalidDataException("CAM " + Camera + " 固定空位須在格位範圍內、不重複，數量等於格位數減預計片數");
            Grid?.Validate(Columns, Rows);
            if(RegistrationMargin<0)throw new InvalidDataException("CAM "+Camera+" 定位容差不可為負數");
            if(SeamReviewLines<0 || (SeamReviewLines>0 && Mode=="全幅"))
                throw new InvalidDataException("CAM "+Camera+" 跨幅補判範圍無效");
            foreach(var part in RequiredParameters())
                if(string.IsNullOrWhiteSpace(part.Value))
                    throw new InvalidDataException("CAM "+Camera+" 缺少"+part.Key+"參數");
        }

        public string Summary()
        {
            return "CAM " + Camera + "　" + Columns + " 列 × " + Rows + " 行　預計 " + ExpectedProducts + " 片　" + Mode + (FixedEmptySlots==null || FixedEmptySlots.Length==0?"":"　固定空位 "+string.Join(",",FixedEmptySlots));
        }

        internal Recipe Snapshot()
        {
            Validate();
            var recipe = new Recipe {
                Name = "主配方/CAM " + Camera + " " + Mode, Version = "主配方/1",
                Original = Encoding.UTF8.GetBytes(Json.Write(this)),
                Parameters = new RecipeFile { Version = "主配方/1", RegistrationMargin=RegistrationMargin, Head = Mode == "全幅" ? null : Head,
                    Middle = Mode == "頭中尾" ? Middle : null, Tail = Mode == "全幅" ? null : Tail }
            };
            foreach (var part in RequiredParameters())
            {
                string path=part.Value;
                if(recipe.Stages.ContainsKey(path))continue;
                byte[] bytes;
                try { bytes=File.ReadAllBytes(path); }
                catch(IOException ex) when(ex is FileNotFoundException || ex is DirectoryNotFoundException)
                { throw new FileNotFoundException("缺少"+part.Key+"參數檔　"+path,path,ex); }
                if (bytes.Length == 0) throw new InvalidDataException(part.Key+"參數檔為空　"+path);
                recipe.Stages.Add(path, bytes);
            }
            RecipePackages.Capture(recipe,Environment.CurrentDirectory);
            recipe.SealHash();
            return recipe;
        }

        internal bool Matches(Recipe archived)
        {
            return archived != null && archived.Version == "主配方/1" &&
                Json.Write(archived.GetCameraPlan()) == Json.Write(this);
        }
    }
}
