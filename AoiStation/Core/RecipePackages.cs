using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AoiStation
{
    public class PackageEntry
    {
        public string Entry { get; set; }
        public string Digest { get; set; }
        public Dictionary<string,string> Files { get; set; }
    }

    internal static class RecipePackages
    {
        internal const string CacheFolder=".recipe-assets";

        static string Digest(Stream stream)
        {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
        }
        static string ManifestDigest(Dictionary<string,string> files)
        {
            using(var stream=new MemoryStream(Encoding.UTF8.GetBytes(Json.Write(files.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>new[]{p.Key,p.Value}).ToArray()))))
                return Digest(stream);
        }
        static IEnumerable<string> Walk(string folder)
        {
            foreach(string path in Directory.EnumerateFileSystemEntries(folder))
            {
                if(string.Equals(Path.GetFileName(path),CacheFolder,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("請選用獨立的參數資料夾，配方內含歷史資源目錄 "+path);
                var flags=File.GetAttributes(path);
                if((flags&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("配方資料夾內含連結 "+path);
                if((flags&FileAttributes.Directory)==0)yield return path;
                else foreach(string file in Walk(path))yield return file;
            }
        }
        static Dictionary<string,string> Scan(string folder)
        {
            var files=new Dictionary<string,string>();
            foreach(var path in Walk(folder).OrderBy(p=>p,StringComparer.Ordinal))
                using(var stream=File.OpenRead(path))
                    files.Add(path.Substring(folder.TrimEnd(Path.DirectorySeparatorChar).Length+1),Digest(stream));
            return files;
        }
        internal static void Capture(Recipe recipe,string basePath)
        {
            recipe.Packages=new Dictionary<string,PackageEntry>();
            var roots=new Dictionary<string,PackageEntry>(StringComparer.OrdinalIgnoreCase);
            foreach(var stage in recipe.Stages)
            {
                string file=Path.GetFullPath(Path.Combine(basePath,stage.Key)), root=Path.GetDirectoryName(file);
                if(!roots.TryGetValue(root,out var package))
                {
                    var files=Scan(root);
                    package=new PackageEntry{Files=files,Digest=ManifestDigest(files)};
                    roots.Add(root,package);
                }
                string entry=Path.GetFileName(file);
                using(var stream=new MemoryStream(stage.Value))
                    if(package.Files[entry]!=Digest(stream))throw new IOException("參數在讀取中變更 "+file);
                recipe.Packages.Add(stage.Key,new PackageEntry{Entry=entry,Files=package.Files,Digest=package.Digest});
                recipe.Origins[stage.Key]=root;
            }
        }
        static string Destination(string archive,PackageEntry entry)
        {
            if(entry==null || entry.Files==null || entry.Digest!=ManifestDigest(entry.Files) ||
                entry.Entry==null || Path.GetFileName(entry.Entry)!=entry.Entry || !entry.Files.ContainsKey(entry.Entry))
                throw new InvalidDataException("配方資源清單損壞");
            return Path.Combine(archive,CacheFolder,entry.Digest);
        }
        static void Verify(string root,PackageEntry entry)
        {
            if(!Directory.Exists(root) || ManifestDigest(Scan(root))!=entry.Digest)
                throw new InvalidDataException("配方資源缺少或雜湊不符 "+root);
        }
        internal static void Bind(Recipe recipe,string archive)
        {
            if(recipe.Packages==null)return;
            foreach(var group in recipe.Packages.GroupBy(k=>k.Value.Digest))
            {
                var entry=group.First().Value;
                string folder=Destination(archive,entry);
                Verify(folder,entry);
                foreach(var pair in group)recipe.Origins[pair.Key]=folder;
            }
        }
        // One owner while armed, plus one for each accepted tray still acquiring or inspecting.
        // Windows share modes keep each verified file readable and deny writes and replacement.
        internal sealed class ArmedRecipes : IDisposable
        {
            readonly Dictionary<int,Recipe> cameras=new Dictionary<int,Recipe>();
            readonly Dictionary<string,HashSet<string>> folders=new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            readonly List<FileStream> handles=new List<FileStream>();
            int owners=1;

            internal void AddCamera(int camera,Recipe recipe){cameras.Add(camera,recipe.Copy());}
            internal Recipe Snapshot(int camera){return cameras[camera].Copy();}
            internal ArmedRecipes Retain()
            {
                System.Threading.Interlocked.Increment(ref owners);
                return this;
            }
            public void Dispose()
            {
                if(System.Threading.Interlocked.Decrement(ref owners)==0)
                    foreach(var handle in handles)handle.Dispose();
            }
            static void CheckFolder(string folder,HashSet<string> expected)
            {
                if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0 ||
                    !expected.SetEquals(Walk(folder)))
                    throw new InvalidDataException("配方資源缺少或雜湊不符 "+folder);
            }
            internal void CheckFolders()
            {
                foreach(var folder in folders)
                {
                    try {CheckFolder(folder.Key,folder.Value);}
                    catch(Exception ex)
                    {
                        int camera=cameras.First(pair=>pair.Value.Origins.Values.Contains(folder.Key)).Key;
                        throw new InvalidDataException("CAM "+camera+"："+ex.Message,ex);
                    }
                }
            }
            internal void Hold(string folder,PackageEntry entry)
            {
                if(folders.ContainsKey(folder))return;
                var paths=new HashSet<string>(entry.Files.Keys.Select(rel=>Path.Combine(folder,rel)),StringComparer.Ordinal);
                CheckFolder(folder,paths);
                foreach(var pair in entry.Files)
                {
                    var stream=File.OpenRead(Path.Combine(folder,pair.Key));
                    handles.Add(stream);
                    if(Digest(stream)!=pair.Value)throw new InvalidDataException("配方資源雜湊不符 "+stream.Name);
                }
                folders.Add(folder,paths);
            }
        }
        internal static void Pin(Recipe recipe,string archive,ArmedRecipes armed=null)
        {
            if(recipe.Packages==null)return;
            foreach(var group in recipe.Packages.GroupBy(k=>k.Value.Digest))
            {
                var first=group.First();var entry=first.Value;
                string dest=Destination(archive,entry);
                if(recipe.Origins.TryGetValue(first.Key,out var origin) &&
                    (archive+Path.DirectorySeparatorChar).StartsWith(origin.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("歷史目錄必須位於配方資料夾之外 "+origin);
                if(!Directory.Exists(dest))
                {
                    var parent=Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    string stage=Path.Combine(parent.FullName,Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(stage);
                    try
                    {
                        string source=recipe.Origins[first.Key];
                        foreach(var rel in entry.Files.Keys)
                        {
                            if(Path.IsPathRooted(rel) || rel.Split('\\','/').Any(p=>p=="." || p==".." || p==""))
                                throw new InvalidDataException("配方內路徑無效");
                            string output=Path.Combine(stage,rel);
                            Directory.CreateDirectory(Path.GetDirectoryName(output));
                            File.Copy(Path.Combine(source,rel),output);
                        }
                        Verify(stage,entry);
                        try{Directory.Move(stage,dest);}
                        catch(IOException) when(Directory.Exists(dest)){if(armed==null)Verify(dest,entry);}
                    }
                    finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
                }
                else if(armed==null)Verify(dest,entry);
                armed?.Hold(dest,entry);
                foreach(var pair in group)recipe.Origins[pair.Key]=dest;
            }
        }
    }
}
