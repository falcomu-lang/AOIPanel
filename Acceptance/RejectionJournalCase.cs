using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void RejectionJournalCase()
        {
            string dir=Fixture("event-recovery"),log=Path.Combine(dir,"events.jsonl");
            string pending=Path.Combine(dir,".pending-events");
            var store=new Archive(dir);
            store.Event("old","既有事件");
            using(new FileStream(log,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                new Station(store).Rejected("LIVE","busy");
            Wait(()=>!Directory.EnumerateFiles(pending,"*.json").Any(),"執行中未補寫");
            var expected=new List<string>();
            using(var held=LockEvents(log))
            using(var child=Process.Start(new ProcessStartInfo(typeof(Program).Assembly.Location,
                "\""+dir+"\" --reject-and-exit"){UseShellExecute=false,CreateNoWindow=true}))
            {
                Check(child.WaitForExit(10000) && child.ExitCode==0,"拒收子程序未退出");
                foreach(var file in Directory.GetFiles(pending,"*.json"))
                    expected.Add(Json.Load<Dictionary<string,object>>(file)["Line"].ToString());
                Check(expected.Count==3,"未保留三個待補事件");
            }
            // Recreate the two possible interruptions after writing an append offset.
            var paths=Directory.GetFiles(pending,"*.json");
            using(var stream=new FileStream(log,FileMode.Append))
                for(int i=0;i<2;i++)
                {
                    var item=Json.Load<Dictionary<string,object>>(paths[i]);
                    item["Offset"]=stream.Position;Json.Save(paths[i],item);
                    var bytes=Encoding.UTF8.GetBytes(item["Line"]+"\n");
                    stream.Write(bytes,0,i==0?bytes.Length:bytes.Length/2);
                }
            new Archive(dir);new Archive(dir);
            Wait(()=>!Directory.EnumerateFiles(pending,"*.json").Any(),"重開未完成補寫");
            string[] lines;
            using(var stream=LockEvents(log))
            using(var reader=new StreamReader(stream))
                lines=reader.ReadToEnd().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
            Check(lines.Length==5 && expected.All(s=>lines.Count(l=>l==s)==1) &&
                lines.Select(Json.Read<Dictionary<string,string>>).Count(r=>r.ContainsKey("eventId"))==4,
                "拒收事件遺失、重複、時間改變或 JSON 行損壞");
            Console.WriteLine("PASS REJECTION JOURNAL: online retry, process exit/reopen, two readers, partial append and already-flushed record; four unique refusals.");
        }

        static FileStream LockEvents(string log)
        {
            FileStream held=null;
            Wait(()=>{
                try{held=new FileStream(log,FileMode.Open,FileAccess.ReadWrite,FileShare.None);return true;}
                catch(IOException){return false;}
            },"等待事件檔交還");
            return held;
        }
    }
}
