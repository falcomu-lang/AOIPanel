using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AoiStation
{
    public class Raster
    {
        public readonly int Width,Height,Stride;
        public readonly PixelFormat Format;
        public readonly byte[] Bytes;
        public Raster(int w,int h,PixelFormat f)
        {
            if(w<=0 || h<=0 || !(f==PixelFormats.Gray8 || f==PixelFormats.Gray16 || f==PixelFormats.Bgr24 ||
                f==PixelFormats.Rgb24 || f==PixelFormats.Bgra32 || f==PixelFormats.Rgb48 || f==PixelFormats.Rgba64))
                throw new InvalidDataException("影像尺寸或像素格式不支援："+f);
            Width=w; Height=h; Format=f; Stride=checked(w*(f.BitsPerPixel/8)); Bytes=new byte[checked(Stride*h)];
        }
        public static Raster Load(string path,string archivedFormat=null)
        {
            using(var f=File.OpenRead(path))
            {
                var decoder=BitmapDecoder.Create(f,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.None);
                if(decoder.Frames.Count!=1) throw new InvalidDataException("每支相機請選一張單頁原圖");
                BitmapSource b=decoder.Frames[0];
                if(b.Format==PixelFormats.Indexed8 || b.Format==PixelFormats.Indexed4 || b.Format==PixelFormats.Indexed1)
                    b=new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0);
                if(b.Format==PixelFormats.Bgr32) b=new FormatConvertedBitmap(b,PixelFormats.Bgr24,null,0);
                if(archivedFormat!=null && b.Format.ToString()!=archivedFormat)
                {
                    var expected=(PixelFormat)new PixelFormatConverter().ConvertFromInvariantString(archivedFormat);
                    if(!((expected==PixelFormats.Rgb24 && b.Format==PixelFormats.Bgr24) || (expected==PixelFormats.Bgr24 && b.Format==PixelFormats.Rgb24)))
                        throw new InvalidDataException("原圖像素格式與封存紀錄不符");
                    b=new FormatConvertedBitmap(b,expected,null,0);
                }
                var r=new Raster(b.PixelWidth,b.PixelHeight,b.Format); b.CopyPixels(r.Bytes,r.Stride,0); return r;
            }
        }
        internal static int Mono8StripRows(int width)=>Math.Max(1,Math.Min(256,4*1024*1024/width));
        internal static void DeliverMono8(IntPtr address,int width,int height,int pitch,int first,Action<int,Raster> deliver)
        {
            if(deliver==null)return;
            int step=Mono8StripRows(width);
            for(int y=0;y<height;y+=step)
                deliver(first+y,CopyMono8(address,width,height,pitch,y,Math.Min(step,height-y)));
        }

        public static Raster CopyMono8(IntPtr address,int width,int height,int pitch,int first,int count)
        {
            return CopyPackedBuffer(address,width,height,pitch,first,count,PixelFormats.Gray8);
        }

        internal static Raster CopyPackedBuffer(IntPtr address,int width,int height,int pitch,int first,int count,PixelFormat format)
        {
            if(format!=PixelFormats.Gray8 && format!=PixelFormats.Bgr24)
                throw new InvalidDataException("調機原始緩衝區格式無效");
            int rowBytes=checked(width*(format.BitsPerPixel/8));
            if(address==IntPtr.Zero || width<=0 || pitch<rowBytes || first<0 || count<1 || (long)first+count>height)
                throw new InvalidDataException("相機緩衝區範圍或列距無效");
            var image=new Raster(width,count,format);
            if(pitch==rowBytes)
                System.Runtime.InteropServices.Marshal.Copy(new IntPtr(checked(address.ToInt64()+(long)first*pitch)),image.Bytes,0,image.Bytes.Length);
            else for(int row=0;row<count;row++)
                System.Runtime.InteropServices.Marshal.Copy(new IntPtr(checked(address.ToInt64()+(long)(first+row)*pitch)),
                    image.Bytes,row*rowBytes,rowBytes);
            return image;
        }
        public BitmapSource Bitmap()
        {
            var b=BitmapSource.Create(Width,Height,96,96,Format,null,Bytes,Stride); b.Freeze(); return b;
        }
        public static void SaveBitmap(BitmapSource b,string path)
        {
            var enc=new TiffBitmapEncoder { Compression=TiffCompressOption.Zip };
            enc.Frames.Add(BitmapFrame.Create(b)); using(var f=File.Create(path)) enc.Save(f);
        }
        public void Save(string path) { SaveBitmap(Bitmap(),path); }
        public Raster Slice(int start,int count)
        {
            var r=new Raster(Width,count,Format); r.Put(this,start,0,count); return r;
        }
        public Raster Thumbnail(Box box)
        {
            if(!box.Inside(Width,Height))throw new InvalidDataException("小圖區域超出原圖");
            double scale=Math.Min(1,Math.Min(180.0/box.W,96.0/box.H));
            return Sample(box,Math.Max(1,(int)(box.W*scale)),Math.Max(1,(int)(box.H*scale)));
        }
        public Raster Sample(Box box,int width,int height)
        {
            if(!box.Inside(Width,Height) || width<1 || height<1 || width>box.W || height>box.H)throw new InvalidDataException("預覽範圍錯誤");
            var r=new Raster(width,height,Format);
            int pixel=Format.BitsPerPixel/8;
            for(int y=0;y<r.Height;y++)
            {
                int src=(box.Y+(int)((long)y*box.H/r.Height))*Stride+box.X*pixel,dest=y*r.Stride;
                if(width==box.W){Buffer.BlockCopy(Bytes,src,r.Bytes,dest,r.Stride);continue;}
                for(int x=0;x<width;x++)
                {
                    int offset=src+(int)((long)x*box.W/width)*pixel;
                    for(int k=0;k<pixel;k++)r.Bytes[dest++]=Bytes[offset+k];
                }
            }
            return r;
        }
        public void Put(Raster src,int from,int to,int count)
        {
            if(Width!=src.Width || Format!=src.Format) throw new InvalidDataException("相機像素格式或寬度改變");
            Buffer.BlockCopy(src.Bytes,checked(from*Stride),Bytes,checked(to*Stride),checked(count*Stride));
        }
    }
    public static class Samples
    {
        public const int Width=16384,Height=20000;
        public static Layout FullLayout(){return new Layout {Frames=Height/500};}
        public static ReplayInput[] LoadFull(string folder)
        {
            Directory.CreateDirectory(folder);
            var cfg=FullLayout();
            Json.Save(Path.Combine(folder,"layout.json"),cfg);
            CreateRecipes(folder,3);
            var inputs=new ReplayInput[3];
            for(int c=0;c<inputs.Length;c++)
            {
                string path=Path.Combine(folder,"CAM"+(c+1)+".tif");
                Raster raster;
                if(File.Exists(path))
                {
                    raster=Raster.Load(path);
                    if(raster.Width!=Width || raster.Height!=Height || raster.Format!=PixelFormats.Gray8)
                        throw new InvalidDataException("範例圖尺寸或格式不符："+path);
                }
                else
                {
                    raster=FullImage(c);
                    string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try
                    {
                        raster.Save(temp);
                        try { File.Move(temp,path); }catch(IOException) when(File.Exists(path)){ /* Identical sample published by another station. */ }
                    }
                    finally {if(File.Exists(temp))File.Delete(temp);}
                }
                inputs[c]=ReplayInput.From(raster,Path.ChangeExtension(path,"json"));inputs[c].ImagePath=path;
            }
            return inputs;
        }
        static Raster FullImage(int camera)
        {
            var r=new Raster(Width,Height,PixelFormats.Gray8);
            // Reuse textured scan lines, and encode the exact physical row in the left margin.
            var rows=new byte[64][];
            for(int i=0;i<rows.Length;i++)
            {
                var row=rows[i]=new byte[Width];
                for(int x=0;x<Width;x++)
                {
                    int col=x%(Width/2);
                    bool product=i>=32 && col>=512 && col<Width/2-512;
                    row[x]=(byte)((product?125:15)+(3*x+(i%32)*7+camera*29)%81);
                }
            }
            for(int y=0;y<Height;y++)
            {
                int offset=y*r.Stride;
                int band=y%(Height/10);
                Buffer.BlockCopy(rows[y%32+(band>=140 && band<1844?32:0)],0,r.Bytes,offset,Width);
                r.Bytes[offset]=(byte)y;r.Bytes[offset+1]=(byte)(y>>8);r.Bytes[offset+2]=(byte)(camera+1);
                if(y>=490 && y<=515)r.Bytes[offset+1024]=250;
            }
            return r;
        }
        public static void CreateRecipes(string folder,int count)
        {
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(Path.Combine(folder,"parameters"));
            string[] parts={"parameters/head.json","parameters/middle.json","parameters/tail.json"};
            foreach(var part in parts)Json.Save(Path.Combine(folder,part),new {stage=Path.GetFileNameWithoutExtension(part),sample=true});
            for(int c=0;c<count;c++)Json.Save(Path.Combine(folder,"CAM"+(c+1)+".json"),new RecipeFile {Version="sample-1."+c,
                Exposure=18+c,Gain=1,Head=parts[0],Middle=parts[1],Tail=parts[2]});
        }
        public static string[] CreateSmall(string folder,int count=3)
        {
            Directory.CreateDirectory(folder);
            var config=new Layout(); Json.Save(Path.Combine(folder,"layout.json"),config);
            CreateRecipes(folder,count);
            var paths=new string[count];
            for(int c=0;c<count;c++)
            {
                var r=new Raster(120,config.TotalLines,PixelFormats.Gray8);
                for(int y=0;y<r.Height;y++) for(int x=0;x<r.Width;x++)
                {
                    bool product=y%500>=35 && y%500<461 && x%60>=5 && x%60<54;
                    int value=(product?125:15)+(x*3+y*7+c*29)%81;
                    if(x==20 && y>=490 && y<=515) value=250;
                    r.Bytes[y*r.Stride+x]=(byte)value;
                }
                paths[c]=Path.Combine(folder,"CAM"+(c+1)+".tif"); r.Save(paths[c]);
            }
            return paths;
        }
    }
}
