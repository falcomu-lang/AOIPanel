using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using AoiStation;
using VisionAuto.Sdk;

namespace AoiVisionAuto
{
    // The station leases one worker at a time per request. Each worker owns its own Inspector.
    public sealed class VisionAutoSdkAdapter : IIsolatedFrameDetector, IDetectorDeployment, IDisposable
    {
        static readonly Lazy<string> version = new Lazy<string>(Initialize);
        Inspector inspector;
        string currentPath;
        string currentHash;

        public string Version => version.Value;
        public bool SimulationOnly => true;

        static string Initialize()
        {
            VisionAutoSdk.Initialize(new SdkOptions { Device = "Cpu", CpuThreads = 1 });
            if (!VisionAutoSdk.IsInitialized)
                throw new InvalidOperationException("VisionAuto SDK 初始化未完成");
            if (!string.Equals(VisionAutoSdk.CoreVersion, "STUB", StringComparison.Ordinal))
                throw new InvalidOperationException("正式 VisionAuto SDK 待取得授權流程及完成驗收");
            return "VisionAuto 模擬模式（STUB，SDK " + VisionAutoSdk.SdkVersion + "）";
        }

        static string RecipePath(Recipe recipe)
        {
            var plan = recipe.GetCameraPlan();
            var keys = plan == null ? recipe.Stages.Keys.ToArray() : plan.ParameterFiles().Distinct().ToArray();
            var paths = keys.Select(recipe.ParameterPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length != 1)
                throw new InvalidDataException("VisionAuto SDK 逐幅檢測需要一份完整 JSON 配方");
            return paths[0];
        }

        void Load(Recipe recipe)
        {
            string path = RecipePath(recipe);
            if (path == currentPath && recipe.Hash == currentHash)
                return;

            currentPath = currentHash = null;
            if (Json.Read<System.Collections.Generic.Dictionary<string, object>>(File.ReadAllText(path)) == null)
                throw new InvalidDataException("VisionAuto SDK 配方必須是 JSON 物件");
            _ = version.Value;
            if (inspector == null)
                inspector = new Inspector(path);
            else
                inspector.LoadRecipe(path);

            var problems = inspector.RecipeProblems;
            if (problems == null)
                throw new InvalidDataException("VisionAuto SDK 未提供配方檢查結果");
            if (problems.Length != 0)
                throw new InvalidDataException(string.Join("；", problems));
            currentPath = path;
            currentHash = recipe.Hash;
        }

        public void ValidateRecipe(int camera, Recipe recipe)
        {
            try { Load(recipe); }
            catch (Exception ex) { throw new InvalidDataException("CAM " + camera + " 配方預檢失敗：" + ex.Message, ex); }
        }

        public Task<Reply> InspectAsync(Job job, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var pixels = job.Pixels;
            int channels = pixels.Format == PixelFormats.Gray8 ? 1 : pixels.Format == PixelFormats.Bgr24 ? 3 : 0;
            if (channels == 0)
                throw new InvalidDataException("VisionAuto SDK 只接受 Gray8 或 BGR24");

            Load(job.Recipe);
            var result = inspector.InspectRaw(pixels.Bytes, pixels.Width, pixels.Height, pixels.Stride, channels);
            cancellation.ThrowIfCancellationRequested();
            if (result == null)
                throw new InvalidDataException("VisionAuto SDK 未回傳檢測結果");

            string error = result.Error;
            if (result.ErrorCode != ErrorCodes.None)
                error = string.IsNullOrWhiteSpace(error) ? result.ErrorCode.ToString() : result.ErrorCode + "：" + error;
            var outcome = new FrameOutcome
            {
                Pass = result.Pass,
                Grade = result.Grade,
                Error = error,
                ElapsedMs = result.ElapsedMs,
                ObjectCount = result.ObjectCount,
                AoiResultJson = Json.Write(result)
            };

            if (result.Defects == null && string.IsNullOrEmpty(outcome.Error))
                outcome.Error = "VisionAuto SDK 未提供缺陷清單";
            if (result.Defects != null)
                foreach (var defect in result.Defects)
                {
                    if (defect == null || !TryBox(defect, pixels, out var box))
                    {
                        if (string.IsNullOrEmpty(outcome.Error))
                            outcome.Error = "VisionAuto SDK 回傳無效的缺陷框";
                        continue;
                    }
                    outcome.Defects.Add(new Defect { Kind = defect.Type, Bounds = box });
                }

            return Task.FromResult(new Reply { Key = job.Key, Outcome = outcome });
        }

        static bool TryBox(DefectInfo defect, Raster pixels, out Box box)
        {
            box = null;
            double left = defect.X, top = defect.Y, width = defect.Width, height = defect.Height;
            double right = left + width, bottom = top + height;
            if (!(left >= 0 && top >= 0 && width > 0 && height > 0 &&
                right <= pixels.Width && bottom <= pixels.Height))
                return false;
            int x = (int)Math.Floor(left), y = (int)Math.Floor(top);
            box = new Box { X = x, Y = y, W = (int)Math.Ceiling(right) - x, H = (int)Math.Ceiling(bottom) - y };
            return true;
        }

        public void Dispose() { inspector?.Dispose(); }
    }
}
