using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace AoiStation
{
    internal sealed class DiskBudget
    {
        public long Incoming,Outstanding,Floor,Free;
        public string Error;
        internal long Required => checked(Incoming+Outstanding+Floor);
        static string Size(long bytes) => (bytes/1048576d).ToString("N2")+" MiB";
        internal string Description => Error??("歷史磁碟　新盤 "+Size(Incoming)+"　前盤待寫 "+Size(Outstanding)+
            "　保留 "+Size(Floor)+"　合計需 "+Size(Required)+"　可用 "+Size(Free));
        internal string Warning => Error??(Free<Required?"磁碟空間不足（尚缺 "+(Required-Free).ToString("N0")+" 位元組）":null);
        internal string Issue => Warning==null?null:Error??(Warning+" [DiskFreeBytes] 需要 "+Required+"，可用 "+Free+"　"+Description);
    }

    public partial class Station
    {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool GetDiskFreeSpaceEx(string directory,out ulong available,out ulong total,out ulong free);
        static long ReadVolumeSpace(string directory)
        {
            if(!GetDiskFreeSpaceEx(directory.TrimEnd('\\')+"\\",out ulong available,out _,out _))
                throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
            return checked((long)available);
        }
        // ZIP TIFF may grow on incompressible input. Include strip and directory overhead.
        internal static long TiffBudget(long stride,int height)
        {
            long raw=checked(stride*height);
            return checked(raw+raw/8+64L*height+65536);
        }
        static long MetadataBudget(Layout cfg) => checked(1048576L+4096L*cfg.SlotCount()+1024L*cfg.Frames*3);
        static long ImageOutputBudget(Layout cfg,InputCamera[] inputs)
        {
            var storage=cfg.Storage;
            long total=0;
            foreach(var input in inputs)
            {
                long stride=checked((long)input.Width*(input.Format.BitsPerPixel/8));
                if(storage.Original!=OriginalImageMode.Off)total=checked(total+TiffBudget(stride,cfg.TotalLines));
                if(storage.SaveVerdictMap)total=checked(total+Archive.VerdictMapBudget(input.Width,cfg.TotalLines));
                if(storage.SaveNgSlots)total=checked(total+TiffBudget(stride,cfg.TotalLines));
            }
            if(storage.SaveNgSlots)total=checked(total+65536L*cfg.SlotCount());
            return total;
        }
        // Each journal record carries a 16-byte header and 32-byte checksum, even for a single line.
        internal static long TrayDiskBytes(Layout cfg,InputCamera[] inputs)
        {
            return checked(MetadataBudget(cfg)+ImageOutputBudget(cfg,inputs)+inputs.Sum(c=>{
                long stride=checked((long)c.Width*(c.Format.BitsPerPixel/8));
                return checked((stride+48)*cfg.TotalLines);
            }));
        }
        static long PendingDisk(Run run)
        {
            return checked(run.OutputBudget+run.Channels.Sum(ch=>
                checked(((long)ch.Canvas.Stride+48)*(ch.Canvas.Height-ch.Cursor))));
        }
        // The caller holds the station state lock. This only accounts for in-memory reservations.
        internal long OutstandingDisk => live.Values.Sum(PendingDisk);
        DiskBudget CheckSpace(long incoming,long outstanding)
        {
            var d=new DiskBudget{Incoming=incoming,Outstanding=outstanding,Floor=options.MinFreeDiskBytes};
            try{d.Free=FreeDiskBytes();if(d.Required<0 || d.Free<0)throw new IOException("無效的磁碟容量");}
            catch(Exception ex){d.Error="無法核對歷史磁碟空間　"+ex.Message;}
            return d;
        }
        internal DiskBudget NextDisk(long incoming)
        {
            long outstanding;
            lock(gate)outstanding=OutstandingDisk;
            return CheckSpace(incoming,outstanding);
        }
    }
}
