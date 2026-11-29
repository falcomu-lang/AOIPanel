using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AoiStation
{
    public partial class Archive
    {
        const string PendingEvents=".pending-events";
        string PendingFolder => Path.Combine(Root,PendingEvents);
        Timer retryEvents;

        sealed class PendingEvent
        {
            public string Line {get;set;}
            public long? Offset {get;set;}
        }

        FileStream OpenEvents() => new FileStream(Path.Combine(Root,"events.jsonl"),
            FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read);

        static void PositionForAppend(FileStream log)
        {
            log.Position=log.Length;
            if(log.Position==0)return;
            log.Position--;
            if(log.ReadByte()=='\n')return;
            // Recover a torn final JSON line without disturbing earlier records.
            long start=log.Length-1;
            while(start>0){log.Position=start-1;if(log.ReadByte()=='\n')break;start--;}
            log.Position=start;
            string tail;
            using(var reader=new StreamReader(log,Encoding.UTF8,true,4096,true))tail=reader.ReadToEnd();
            bool complete=false;
            try{complete=tail.TrimEnd().EndsWith("}") && Json.Read<System.Collections.Generic.Dictionary<string,object>>(tail)!=null;}
            catch(ArgumentException){}catch(InvalidOperationException){}
            if(complete){log.Position=log.Length;log.WriteByte((byte)'\n');}
            else log.SetLength(start);
            log.Position=log.Length;
        }

        // The assigned byte offset and the exact event bytes survive a crash between
        // Flush and Delete. All writers serialize through the same log file handle.
        static void DeliverEvent(FileStream log,string path)
        {
            var item=Json.Load<PendingEvent>(path);
            if(string.IsNullOrEmpty(item?.Line))throw new InvalidDataException("拒收暫存內容不完整 "+path);
            byte[] bytes=Encoding.UTF8.GetBytes(item.Line+"\n");
            PositionForAppend(log);
            bool alreadyWritten=false;
            if(item.Offset>=0 && item.Offset<=log.Length-bytes.Length)
            {
                log.Position=item.Offset.Value;
                using(var reader=new BinaryReader(log,Encoding.UTF8,true))
                    alreadyWritten=reader.ReadBytes(bytes.Length).SequenceEqual(bytes);
            }
            if(!alreadyWritten)
            {
                log.Position=log.Length;
                item.Offset=log.Position;
                DurableJson(path,item);
                log.Write(bytes,0,bytes.Length);
            }
            log.Flush(true);
            File.Delete(path);
        }

        internal bool RecordRejection(string tray,string external,string message)
        {
            string eventId=Guid.NewGuid().ToString("N");
            string line=Json.Write(new {at=DateTimeOffset.Now.ToString("o"),tray,external,message,eventId});
            lock(eventLock)
            {
                Directory.CreateDirectory(PendingFolder);
                string path=Path.Combine(PendingFolder,eventId+".json");
                DurableJson(path,new PendingEvent{Line=line});
                try
                {
                    using(var log=OpenEvents())if(File.Exists(path))DeliverEvent(log,path);
                    return true;
                }
                catch(Exception e) when(e is IOException || e is UnauthorizedAccessException)
                {ScheduleEventRetry();return false;}
            }
        }

        void ScheduleEventRetry()
        {
            lock(eventLock)
                if(retryEvents==null)retryEvents=new Timer(_=>RetryEvents(),null,1000,Timeout.Infinite);
        }

        void RetryEvents()
        {
            lock(eventLock)
            {
                try
                {
                    var pending=Directory.GetFiles(PendingFolder,"*.json");
                    bool remaining=false;
                    if(pending.Length>0)
                        using(var log=OpenEvents())
                            foreach(string path in pending)
                            {
                                try{if(File.Exists(path))DeliverEvent(log,path);}
                                catch(Exception e) when(e is InvalidDataException || e is IOException || e is UnauthorizedAccessException ||
                                    e is ArgumentException || e is InvalidOperationException || e is FormatException)
                                {remaining=true;}
                            }
                    if(remaining){retryEvents.Change(1000,Timeout.Infinite);return;}
                    retryEvents.Dispose();retryEvents=null;
                }
                catch(Exception e) when(e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is InvalidOperationException)
                {retryEvents.Change(1000,Timeout.Infinite);}
            }
        }
    }
}
