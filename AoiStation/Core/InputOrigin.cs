using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace AoiStation
{
    internal static class InputOrigin
    {
        // Loose originals are delivered one tray per directory. An optional lot prefix
        // or suffix gives a second independent check when cameras share a directory.
        static readonly Regex CameraName=new Regex(@"^(?:(?<lot>.+)[_-])?CAM(?<cam>[1-3])(?:[_-](?<suffix>.+))?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        static Match Match(string path)=>CameraName.Match(Path.GetFileNameWithoutExtension(path));
        internal static int Camera(string path)
        {
            var m=Match(path);return m.Success?int.Parse(m.Groups["cam"].Value):0;
        }
        internal static string Folder(string[] paths)
        {
            var dirs=paths.Select(p=>Path.GetDirectoryName(Path.GetFullPath(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(dirs.Length!=1)throw new InvalidDataException("混選不同盤來源資料夾；每盤各相機原圖請從同一盤目錄載入");
            var names=paths.Select(Match).Where(m=>m.Success).Select(m=>m.Groups["lot"].Value+"|"+m.Groups["suffix"].Value);
            if(names.Distinct(StringComparer.OrdinalIgnoreCase).Count()>1)throw new InvalidDataException("混選不同盤號的相機原圖");
            return dirs.Single();
        }
        internal static void CheckLoose(string[] paths,string historyRoot=null)
        {
            string folder=Folder(paths);
            for(var d=new DirectoryInfo(folder);d!=null;d=d.Parent)
            {
                bool pending=File.Exists(Path.Combine(d.FullName,"accepted.json")) || File.Exists(Path.Combine(d.FullName,"tray.tmp")) ||
                    File.Exists(Path.Combine(d.FullName,"recovery.json")) || (historyRoot!=null && string.Equals(d.Parent?.FullName,historyRoot,StringComparison.OrdinalIgnoreCase)) ||
                    Regex.IsMatch(d.Name,@"^\d{8}-\d{6}-\d{3}-[a-fA-F0-9]{32}$");
                if(File.Exists(Path.Combine(d.FullName,"tray.json")))throw new InvalidDataException("封存原圖須從已發布的原盤整組載入");
                if(pending)throw new InvalidDataException("封存未完成或為復原影像，請從歷史查閱核對可恢復資料");
            }
        }
        internal static void CheckGroup(ReplayInput[] group,bool capture)
        {
            var paths=group.Where(i=>i.ImagePath!=null).Select(i=>i.ImagePath).ToArray();
            if(paths.Length==0)return;
            if(group.Any(i=>i.Loose))CheckLoose(paths);else Folder(paths);
            if(!capture && paths.Length>1 && group.Any(i=>i.Loose && Camera(i.ImagePath)==0))
                throw new InvalidDataException("多機原圖缺少可確認的相機身分，請使用同盤 CAM1～CAM3 或 盤號_CAM1 命名");
        }
    }
}
