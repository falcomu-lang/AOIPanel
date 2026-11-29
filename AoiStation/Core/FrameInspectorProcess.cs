using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Media;

namespace AoiStation
{
    // One exclusive station worker owns one child and one in-flight request.
    public sealed class FrameInspectorProcess : IDisposable
    {
        readonly Process process;
        readonly BinaryWriter input;
        readonly BinaryReader output;
        readonly int pid;
        bool ready;

        public FrameInspectorProcess(string executable):this(executable,"--station-worker") {}

        internal FrameInspectorProcess(string executable,string mode)
        {
            using(var owner=Process.GetCurrentProcess())
            {
                var start=new ProcessStartInfo(Path.GetFullPath(executable),mode+" "+owner.Id)
                {
                    WorkingDirectory=Path.GetDirectoryName(Path.GetFullPath(executable)),
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
                };
                process=Process.Start(start);
            }
            pid=process.Id;
            input=new BinaryWriter(process.StandardInput.BaseStream);
            output=new BinaryReader(process.StandardOutput.BaseStream);
        }

        public Reply Inspect(Job job,CancellationToken cancel)
        {
            return Inspect(job,cancel,null);
        }
        // Optional measurement hook. Ticks use the machine-wide Windows performance counter.
        public Reply Inspect(Job job,CancellationToken cancel,Action<int,long,long> sent)
        {
            var image=job.Pixels;
            int channels=image.Format==PixelFormats.Gray8?1:image.Format==PixelFormats.Bgr24?3:0;
            if(channels==0)throw new InvalidDataException("工作程序僅支援 Gray8 或 Bgr24");
            return Exchange(cancel,FrameProcessWire.Version,()=>{
                    long begin=sent==null?0:Stopwatch.GetTimestamp();
                    FrameProcessWire.WriteText(input,job.Key);
                    FrameProcessWire.WriteText(input,job.Recipe.Hash);
                    input.Write(job.Camera);input.Write(job.Frame);
                    input.Write(image.Width);input.Write(image.Height);input.Write(image.Stride);input.Write(channels);
                    input.Write(image.Bytes);input.Flush();
                    sent?.Invoke(pid,begin,Stopwatch.GetTimestamp());
                    var reply=Json.Read<Reply>(FrameProcessWire.ReadText(output,FrameProcessWire.MaxReplyBytes));
                    if(reply==null || reply.Key!=job.Key)throw new InvalidDataException("檢測工作程序回傳識別不符");
                    return reply;
            });
        }
        internal T ProductExchange<T>(CancellationToken cancel,Func<BinaryWriter,BinaryReader,T> transfer)
        {
            return Exchange(cancel,ProductWorker.Version,()=>transfer(input,output));
        }
        T Exchange<T>(CancellationToken cancel,int version,Func<T> transfer)
        {
            using(cancel.Register(Stop))
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    if(!ready && output.ReadInt32()!=version)
                        throw new InvalidDataException("檢測工作程序版本不相容");
                    ready=true;
                    return transfer();
                }
                catch(IOException ex)
                {
                    cancel.ThrowIfCancellationRequested();
                    string code=process.WaitForExit(500)?"，退出碼 0x"+process.ExitCode.ToString("X8"):"";
                    throw new IOException("檢測工作程序中斷 PID "+pid+code,ex);
                }
            }
        }
        void Stop()
        {
            try {if(!process.HasExited)process.Kill();}
            catch(InvalidOperationException) when(process.HasExited){}
            catch(Win32Exception) when(process.HasExited){}
        }
        public void Dispose()
        {
            try {Stop();process.WaitForExit();}
            finally {try {output.Dispose();} finally {try {input.Dispose();} finally {process.Dispose();}}}
        }
    }
}
