using System;
using System.Drawing;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using CameraCaptureApp.Services;

namespace AoiStation
{
    // One instance owns one camera. Delivered frames are immutable and application-owned.
    public interface ITuningCamera : IDisposable
    {
        void Connect(CameraDevice camera);
        bool HasSignal { get; }
        string Start(bool single);
        Raster TakeLatest();
    }

    internal sealed class TuningResourceConflict : IOException
    {
        public TuningResourceConflict(string key) : base("其他相機正在調機使用 " + key) { }
    }

    internal sealed class TuningResources : IDisposable
    {
        static readonly HashSet<string> owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> held = new List<string>();
        public void Claim(string key)
        {
            lock (owners)
            {
                if (!owners.Add(key)) throw new TuningResourceConflict(key);
                held.Add(key);
            }
        }
        public void Dispose()
        {
            lock (owners)
            {
                foreach (string key in held) owners.Remove(key);
                held.Clear();
            }
        }
    }

    public sealed class SimulatedTuningCamera : ITuningCamera
    {
        CameraDevice device;
        DateTime next;
        bool single;
        int sequence;
        public bool HasSignal => device != null;
        public void Connect(CameraDevice camera)
        {
            device = Json.Copy(camera);
            next = DateTime.MaxValue;
        }
        public string Start(bool single)
        {
            if (device == null) throw new InvalidOperationException("請先連線相機");
            this.single = single;
            sequence = 0;
            next = DateTime.MinValue;
            return "模擬相機　曝光 " + device.Exposure + " µs　增益 " + device.Gain;
        }
        public Raster TakeLatest()
        {
            if (device == null || DateTime.UtcNow < next || (single && sequence != 0)) return null;
            next = DateTime.UtcNow.AddMilliseconds(150);
            sequence++;
            var frame = new Raster(320, 160, PixelFormats.Gray8);
            double scale = (double)device.Exposure / 1200 * (1 + (double)device.Gain / 8);
            for (int y = 0; y < frame.Height; y++)
                for (int x = 0; x < frame.Width; x++)
                {
                    int signal = 10 * device.Id + (x / 4 + y / 5) % 80;
                    if ((x + sequence * 5) % 320 < 8) signal += 48;
                    frame.Bytes[y * frame.Stride + x] = (byte)Math.Min(255, Math.Round(signal * scale));
                }
            return frame;
        }
        public void Dispose() { device = null; }
    }

    internal sealed class TuningGraySource : IGrayPixelSource
    {
        readonly Raster image;
        public TuningGraySource(Raster image) { this.image = image; }
        public int Width => image.Width;
        public int Height => image.Height;
        public int GetGrayAt(int x, int y)
        {
            if (x < 0 || x >= Width || y < 0 || y >= Height) throw new ArgumentOutOfRangeException();
            int i = y * image.Stride + x * (image.Format.BitsPerPixel / 8);
            if (image.Format == PixelFormats.Gray8) return image.Bytes[i];
            if (image.Format == PixelFormats.Bgr24 || image.Format == PixelFormats.Rgb24)
                return (image.Bytes[i] + image.Bytes[i+1] + image.Bytes[i+2]) / 3;
            throw new InvalidDataException("調機波形支援 8 位元灰階或 24 位元彩色影像");
        }
        public void GetGrayValues(Point[] points, int[] destination)
        {
            for (int i = 0; i < points.Length; i++) destination[i] = GetGrayAt(points[i].X, points[i].Y);
        }
        public void Dispose() { }
        internal static Point[] BuildLinePoints(Point start, Point end)
        {
            var points = new System.Collections.Generic.List<Point>();
            var x0 = start.X;
            var y0 = start.Y;
            var x1 = end.X;
            var y1 = end.Y;
            var dx = Math.Abs(x1 - x0);
            var sx = x0 < x1 ? 1 : -1;
            var dy = -Math.Abs(y1 - y0);
            var sy = y0 < y1 ? 1 : -1;
            var err = dx + dy;

            while (true)
            {
                points.Add(new Point(x0, y0));
                if (x0 == x1 && y0 == y1)
                {
                    break;
                }

                var e2 = 2 * err;
                if (e2 >= dy)
                {
                    err += dy;
                    x0 += sx;
                }

                if (e2 <= dx)
                {
                    err += dx;
                    y0 += sy;
                }
            }

            return points.ToArray();
        }

    }
}
