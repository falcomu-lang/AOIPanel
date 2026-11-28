using System;
using System.IO;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        // Keep the slot origin readable in the monitor thumbnail; columns 1..3
        // of each scan line carry the physical row (little endian) and camera.
        static void WriteGridImages(string folder, int cameraCount)
        {
            for (int camera = 1; camera <= cameraCount; camera++)
            {
                string path = Path.Combine(folder, "CAM" + camera + ".tif");
                if (File.Exists(path)) throw new IOException("檔案已存在 " + path);
                var image = new Raster(Samples.Width, Samples.Height, PixelFormats.Gray8);
                for (int row = 0; row < 10; row++)
                {
                    var background = new byte[image.Width];
                    var product = new byte[image.Width];
                    for (int col = 0; col < 3; col++)
                    {
                        int start = col * image.Width / 3;
                        int end = (col + 1) * image.Width / 3;
                        byte marker = (byte)(camera * 40 + row * 3 + col);
                        for (int x = start; x < end; x++)
                        {
                            background[x] = marker;
                            product[x] = x < start + 320 || x >= end - 320
                                ? marker : (byte)(marker + 60 + (x / 64) % 16);
                        }
                    }
                    for (int dy = 0; dy < 2000; dy++)
                    {
                        int y = row * 2000 + dy;
                        int offset = y * image.Stride;
                        Buffer.BlockCopy(dy >= 140 && dy < 1860 ? product : background, 0, image.Bytes, offset, image.Width);
                        image.Bytes[offset + 1] = (byte)y;
                        image.Bytes[offset + 2] = (byte)(y >> 8);
                        image.Bytes[offset + 3] = (byte)camera;
                        if (dy >= 490 && dy <= 515) image.Bytes[offset + camera * 1024] = 250;
                    }
                }
                image.Save(path);
            }
        }
    }
}
