using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void LargeEquipment()
        {
            StartLargeApplication();
            const int width=16384,height=20000;
            var dir=Fixture("large-equipment-config");var profile=new DeviceProfile();
            foreach(var c in profile.Cameras)
            {
                c.Server="fixture"+c.Id;c.Ccf=Path.Combine(dir,c.Server+".ccf");File.WriteAllText(c.Ccf,"test");
            }
            profile.Wheel.SetCompare=true;profile.Save(Path.Combine(dir,"devices.json"));
            File.WriteAllText(Path.Combine(dir,"full.json"),"{}");
            var cfg=Samples.FullLayout();cfg.MasterName="三機全尺寸";
            cfg.Cameras=Enumerable.Range(1,3).Select(id=>new CameraPlan{Camera=id,Enabled=true,Rows=10,Columns=3,ExpectedProducts=30,Mode="全幅",Full="full.json"}).ToArray();
            var master=Path.Combine(dir,"master.json");Json.Save(master,cfg);
            var station=new Station(new Archive(Fixture("large-equipment-history")));
            var rig=new FixtureRig{ImageWidth=width};
            var w=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false,CreateRig=()=>rig};
            var hashes=new byte[3,3][];
            var trays=new string[3];
            w.Show();
            try
            {
                Pump(()=>w.IsLoaded,"全尺寸實機入口");Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                Page(w,0);Ui<ComboBox>(w,"CaptureSource").SelectedIndex=1;Press(w,"StartDevice");
                Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("下一盤已就緒"),"三機備妥");
                var watch=Stopwatch.StartNew();
                int maxPending=0;
                for(int index=0;index<trays.Length;index++)
                {
                    int sequence=index;
                    Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("下一盤已就緒"),"連續取像等待容量",LargeTimeout);
                    var feed=Task.Run(()=>{
                        var sha=Enumerable.Range(1,3).Select(i=>SHA256.Create()).ToArray();
                        try
                        {
                            for(int y=0;y<height;y+=256)for(int cam=3;cam>=1;cam--)
                            {
                                if(y==0)rig.Edge(cam);
                                var strip=new Raster(width,Math.Min(256,height-y),PixelFormats.Gray8);
                                for(int row=0;row<strip.Height;row++)
                                {
                                    strip.Bytes[row*width]=(byte)((cam*53+y+row+sequence*7)%251);
                                    for(int span=1;span<width;span*=2)Buffer.BlockCopy(strip.Bytes,row*width,strip.Bytes,row*width+span,span);
                                }
                                sha[cam-1].TransformBlock(strip.Bytes,0,strip.Bytes.Length,strip.Bytes,0);
                                rig.Pixels(cam,y,strip);
                            }
                            for(int c=0;c<3;c++){sha[c].TransformFinalBlock(new byte[0],0,0);hashes[sequence,c]=sha[c].Hash;}
                        }finally{foreach(var h in sha)h.Dispose();}
                    });
                    Pump(()=>feed.IsCompleted,"全尺寸來源送圖",LargeTimeout);feed.GetAwaiter().GetResult();
                    Check(station.Current.Closed && !trays.Contains(station.Current.Id),"連續觸發未開新盤");
                    trays[index]=station.Current.Id;maxPending=Math.Max(maxPending,station.Unsaved.Length);
                    Console.WriteLine("Tray {0}: elapsed {1:F2}s from start; unsaved {2}; ID {3}",index+1,watch.Elapsed.TotalSeconds,station.Unsaved.Length,trays[index]);
                }
                Pump(()=>station.Unsaved.Length==0,"全尺寸三機連續存圖",LargeTimeout);
                Check(station.Store.Search("").Count()==3 && rig.WheelTriggers==3,"全尺寸觸發次數");
                Console.WriteLine("All saved {0:F2}s; max unsaved sampled at tray end {1}; peak working set {2:F1} MiB",
                    watch.Elapsed.TotalSeconds,maxPending,Process.GetCurrentProcess().PeakWorkingSet64/1048576.0);
                for(int i=0;i<trays.Length;i++)
                {
                    var tray=station.Store.Read(trays[i]);Check(tray.Slots.Count==90 && !tray.Incomplete,"全尺寸格位或缺行");
                    foreach(var c in tray.Cameras)
                    {
                        var output=Raster.Load(station.Store.FileFor(tray.Id,c.Image));
                        using(var sha=SHA256.Create())Check(output.Width==width && output.Height==height && c.CompleteFrames==cfg.Frames &&
                            sha.ComputeHash(output.Bytes).SequenceEqual(hashes[i,c.Id-1]),"連續盤像素 CAM "+c.Id);
                        Console.WriteLine("Tray "+(i+1)+" CAM "+c.Id+" SHA-256 "+BitConverter.ToString(hashes[i,c.Id-1]).Replace("-",""));
                    }
                }
                Console.WriteLine("PASS LARGE EQUIPMENT: three consecutive three-camera 16384x20000 trays, nine byte-exact TIFFs, one wheel action for each 9x10 tray.");
            }
            finally {w.Close();}
        }
    }
}
