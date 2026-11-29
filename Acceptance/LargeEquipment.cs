using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void LargeEquipment(bool fixedCadence=false)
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
            var station=new Station(new Archive(Fixture("large-equipment-history")),null,new StationOptions{MaxResidentTrays=fixedCadence?2:5});
            var rig=new OwnedFixtureRig{ImageWidth=width};
            var w=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false,CreateRig=()=>rig};
            var trays=new string[fixedCadence?4:3];
            var hashes=new byte[trays.Length,3][];
            var allowSave=new ManualResetEventSlim(!fixedCadence);
            if(fixedCadence)station.Store.BeforeTiffWrite=c=>{if(!allowSave.Wait(55000))throw new TimeoutException("held TIFF");};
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
                    if(fixedCadence)Pump(()=>watch.ElapsedMilliseconds>=sequence*12000L,"設備固定觸發節拍",15000);
                    else Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("下一盤已就緒"),"連續取像等待容量",LargeTimeout);
                    var feed=Task.Run(()=>{
                        var sha=Enumerable.Range(1,3).Select(i=>new SHA256Cng()).ToArray();
                        try
                        {
                            long edge=watch.ElapsedMilliseconds;
                            if(fixedCadence)Check(Math.Abs(edge-sequence*12000L)<500,"設備觸發未符合固定時刻 "+edge);
                            for(int cam=3;cam>=1;cam--)rig.Edge(cam);
                            if(fixedCadence)Console.WriteLine("Equipment offer {0}: due {1} ms, dispatched {2} ms",sequence+1,sequence*12000,edge);
                            for(int y=0;y<height;y+=256)for(int cam=3;cam>=1;cam--)
                            {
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
                    if(fixedCadence && index==2)
                    {
                        Pump(()=>station.RecentEvents.Any(e=>e.Contains("觸發遭阻擋") && e.Contains("[MaxResidentTrays] 駐留盤數 2/2")),
                            "第三次設備觸發必須有駐留盤數拒收紀錄");
                        allowSave.Set();continue;
                    }
                    Pump(()=>station.Current!=null && station.Current.Closed && !trays.Contains(station.Current.Id),
                        "交圖佇列排空及本盤封存",LargeTimeout);
                    trays[index]=station.Current.Id;maxPending=Math.Max(maxPending,station.Unsaved.Length);
                    Console.WriteLine("Tray {0}: elapsed {1:F2}s from start; unsaved {2}; ID {3}",index+1,watch.Elapsed.TotalSeconds,station.Unsaved.Length,trays[index]);
                }
                Pump(()=>station.Unsaved.Length==0,"全尺寸三機連續存圖",LargeTimeout);
                Check(station.Store.Search("").Count()==3 && rig.WheelTriggers==3,"全尺寸觸發次數");
                Console.WriteLine("All saved {0:F2}s; max unsaved sampled at tray end {1}; peak working set {2:F1} MiB",
                    watch.Elapsed.TotalSeconds,maxPending,Process.GetCurrentProcess().PeakWorkingSet64/1048576.0);
                for(int i=0;i<trays.Length;i++)
                {
                    if(trays[i]==null)continue;
                    var tray=station.Store.Read(trays[i]);Check(tray.Slots.Count==90 && !tray.Incomplete,"全尺寸格位或缺行");
                    foreach(var c in tray.Cameras)
                    {
                        var output=Raster.Load(station.Store.FileFor(tray.Id,c.Image));
                        using(var sha=SHA256.Create())Check(output.Width==width && output.Height==height && c.CompleteFrames==cfg.Frames &&
                            sha.ComputeHash(output.Bytes).SequenceEqual(hashes[i,c.Id-1]),"連續盤像素 CAM "+c.Id);
                        Console.WriteLine("Tray "+(i+1)+" CAM "+c.Id+" SHA-256 "+BitConverter.ToString(hashes[i,c.Id-1]).Replace("-",""));
                    }
                }
                if(fixedCadence)
                {
                    var events=File.ReadAllLines(Path.Combine(station.Store.Root,"events.jsonl")).Select(Json.Read<Dictionary<string,string>>).ToArray();
                    var attempts=events.Where(e=>e["message"].StartsWith("收到共用觸發 ")).Select(e=>e["tray"]).ToArray();
                    var refused=events.Single(e=>e["message"].StartsWith("觸發遭阻擋："));
                    Check(attempts.Length==4 && attempts.Distinct().Count()==4 && attempts.Where((id,i)=>trays[i]!=null).SequenceEqual(trays.Where(id=>id!=null)) &&
                        refused["tray"]==attempts[2] && refused["message"].Contains("[MaxResidentTrays] 駐留盤數 2/2"),"四次設備觸發未逐筆對帳");
                    Console.WriteLine("PASS EQUIPMENT CADENCE: four fixed 12s pulses, third refused ("+refused["tray"]+" "+refused["message"]+"), fourth recovered.");
                }
                Console.WriteLine("PASS LARGE EQUIPMENT: three three-camera 16384x20000 trays, nine byte-exact TIFFs, one wheel action for each 9x10 tray.");
            }
            finally {allowSave.Set();w.Close();}
        }
    }
}
