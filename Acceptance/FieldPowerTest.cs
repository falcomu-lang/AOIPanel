using System;
using System.IO;
using System.Linq;
using System.Threading;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        // Field-only switches live in the acceptance executable; the station never cuts power.
        static void FieldPowerTest(string[] args)
        {
            var option=args.Length>=2?args[1].Split('='):new string[0];
            Check(option.Length==2 && !args[0].StartsWith("--") &&
                new[]{"receiving","cam1","tiffs"}.Contains(option[1]) &&
                ((option[0]=="--power-stage" && args.Length==2) || (option[0]=="--power-check" && args.Length==3)),
                "用法：Acceptance.exe 獨立目錄 --power-stage=階段，或 Acceptance.exe 同一目錄 --power-check=階段 原流水號");
            string stage=option[1];
            if(option[0]=="--power-stage")
            {
                Check(!Directory.Exists(root),"此輪請使用全新測試目錄，保留既有驗收資料");
                Directory.CreateDirectory(root);
                using(new FileStream(Path.Combine(root,"field-test"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
                Samples.CreateSmall(Path.Combine(root,"samples"),2);
                WriterChild(stage,(id,position)=>{
                    Console.WriteLine("READY "+position+" "+id);
                    Console.WriteLine("測試目錄 "+root+"　請於另一裝置記下階段與流水號。關閉此程序可取消等候。");
                    Console.Out.Flush();
                    Thread.Sleep(Timeout.Infinite);
                });
                return;
            }
            string archivePath=Path.Combine(root,"interruption-history");
            Check(Directory.Exists(archivePath),"找不到原測試盤的封存目錄："+archivePath);
            var store=new Archive(archivePath);
            var idToCheck=args[2];
            Check(!store.Search("").Any(),"發現已發布盤，請核對原測試目錄與發布狀態");
            var interrupted=store.Interrupted("",null);
            Check(interrupted.Count==1 && interrupted[0].Id==idToCheck && interrupted[0].External==stage,
                "未找到相符的中斷盤："+idToCheck+" / "+stage+"，或寫入程序仍在執行");
            AuditRecoveredPixels(store,idToCheck,stage,false);
            Console.WriteLine(File.ReadAllText(Path.Combine(root,"audit-"+stage+".txt")));
            Console.WriteLine("PASS RECOVERY "+stage+" "+idToCheck+" (pixel and row checks passed)");
        }
    }
}
