using System.IO;
using System.Text;

namespace AoiStation
{
    // Only text crosses this bounded envelope. The raw frame follows its geometry directly.
    internal static class FrameProcessWire
    {
        internal const int Version=1;
        internal const int MaxReplyBytes=4*1024*1024;
        internal static void WriteText(BinaryWriter writer,string text)
        {
            var bytes=Encoding.UTF8.GetBytes(text);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
        internal static string ReadText(BinaryReader reader,int maximum)
        {
            int size=reader.ReadInt32();
            if(size<0 || size>maximum)throw new InvalidDataException("檢測工作程序訊息長度無效");
            var data=reader.ReadBytes(size);
            if(data.Length!=size)throw new EndOfStreamException();
            return Encoding.UTF8.GetString(data);
        }
    }
}
