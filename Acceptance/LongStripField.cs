using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        const int StripWidth=16384, StripHeight=20000, StripFrame=500;

        sealed class LongStripRig : FixtureRig, IBurstRig, ISensorPollingRig, IOwnedCaptureStrips
        {
            public event Action SensorEdge;
            public SensorPolling Polling {get;}=new SensorPolling();
            public int[] Targets {get;}=new int[3];
            public int[] Delivered {get;}=new int[3];
            readonly Action<int,long?,long?>[] reports=new Action<int,long?,long?>[3];

            public LongStripRig(){ImageWidth=StripWidth;}
            public void Sample(bool active){if(Polling.Sample(active))SensorEdge?.Invoke();}

            public void BeginCamera(int camera,int frames,Action<int,long?,long?> report)
            {
                Targets[camera-1]=frames;
                Delivered[camera-1]=0;
                reports[camera-1]=report;
            }

            public bool Deliver(int camera,Raster frame,long firstPulse)
            {
                int index=camera-1;
                if(Delivered[index]>=Targets[index])return false;
                int offset=Delivered[index]++*StripFrame;
                reports[index](Delivered[index],firstPulse+offset,firstPulse+offset+StripFrame-1);
                Pixels(camera,offset,frame);
                return true;
            }
        }

        static Layout LongStripLayout(int cameras)
        {
            var layout=new Layout{MasterName="六條直排長件／僅取像",FrameHeight=StripFrame,Frames=StripHeight/StripFrame};
            int columns=6/cameras;
            layout.Cameras=Enumerable.Range(1,cameras).Select(id=>{
                // Proportions from the 1102 × 941 reference. Each view is the same width with no shared products.
                int first=(id-1)*columns,last=first+columns-1;
                int[] left={36,212,389,565,742,918},right={189,366,542,718,895,1072};
                int FromX(int x)=>(int)Math.Round((x*cameras/1102.0-id+1)*StripWidth);
                Box Cell(int index)=>new Box{X=FromX(left[index]),Y=1445,W=FromX(right[index])-FromX(left[index]),H=16218};
                return new CameraPlan{Camera=id,Enabled=true,Columns=columns,Rows=1,ExpectedProducts=columns,Mode="全幅",
                    Full="參數/僅取像.json",Grid=new GridCalibration{Width=StripWidth,Height=StripHeight,Columns=columns,Rows=1,
                        First=Cell(first),Last=Cell(last)}};
            }).ToArray();
            layout.Validate(cameras);
            return layout;
        }

        static Raster LongStripFrame(CameraPlan plan,int start,int variant)
        {
            var frame=new Raster(StripWidth,StripFrame,PixelFormats.Gray8);
            var boxes=Enumerable.Range(0,plan.Columns).Select(i=>plan.Grid.Cell(i,0)).ToArray();
            var margin=new byte[StripWidth];var body=new byte[StripWidth];var ends=new byte[StripWidth];
            for(int x=0;x<StripWidth;x++)margin[x]=body[x]=ends[x]=214;
            foreach(var box in boxes)
                for(int x=box.X;x<box.Right;x++)
                {
                    body[x]=x<box.X+4 || x>=box.Right-4?(byte)35:(byte)128;
                    ends[x]=35;
                }
            int yShift=variant==2 && plan.Camera==2?1:0;
            for(int row=0;row<StripFrame;row++)
            {
                int y=start+row,reference=y+yShift,pos=row*StripWidth;
                byte[] template=reference>=boxes[0].Y && reference<boxes[0].End?
                    (reference<boxes[0].Y+4 || reference>=boxes[0].End-4?ends:body):margin;
                Buffer.BlockCopy(template,0,frame.Bytes,pos,StripWidth);
                if(variant==2)
                {
                    int x=boxes[0].X+boxes[0].W/2;
                    if(plan.Camera==1 && reference>=9988 && reference<10012)
                        for(int dx=0;dx<10;dx++)frame.Bytes[pos+x+dx]=42;
                    if(plan.Camera==2 && reference>=11200 && reference<11224)
                        for(int dx=0;dx<6;dx++){frame.Bytes[pos+x+dx]=48;frame.Bytes[pos+x+15+dx]=243;}
                    var end=boxes.Last();
                    if(plan.Camera==2 && reference>=end.End-18 && reference<end.End)
                        for(int dx=0;dx<24;dx++)frame.Bytes[pos+end.Right-1-dx]=214;
                }
                // A small barcode in the left margin uniquely identifies input cam, variant and source row.
                frame.Bytes[pos]=(byte)reference;frame.Bytes[pos+1]=(byte)(reference>>8);
                frame.Bytes[pos+2]=(byte)plan.Camera;frame.Bytes[pos+3]=(byte)variant;
            }
            return frame;
        }

        static void CheckLongStripSlots(MainWindow window,Tray tray,bool history,List<string> results)
        {
            var card=Ui<TrayView>(window,history?"HistoricalCard":"CurrentCard");
            var grid=(UniformGrid)card.FindName("Cells");
            Pump(()=>((TextBlock)card.FindName("Number")).Text.Contains(tray.Id+"　6 列 × 1 行") &&
                grid.Children.OfType<Button>().Count()==6,"六條長件盤卡");
            foreach(var slot in tray.Slots.OrderBy(s=>s.Column))
            {
                var button=(Button)grid.Children[grid.Columns+slot.Column];button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
                var detail=Ui<TextBlock>(window,history?"HistoryDetail":"Detail").Text;
                int local=slot.Column-tray.Config.ColumnOffset(slot.Camera);
                var box=tray.Config.ActiveCameras().Single(c=>c.Camera==slot.Camera).Grid.Cell(local-1,0);
                Check(detail.Contains("整盤第 "+slot.Column+" 列、第 1 行　CAM "+slot.Camera) &&
                    detail.Contains("相機內第 "+local+" 列、第 1 行") && detail.Contains("("+box.X+", "+box.Y+")") &&
                    slot.Bounds.X==box.X && slot.Bounds.Y==box.Y && slot.Bounds.End==box.End,"長件點格或原圖起點錯誤 "+detail);
                if(history)Check(Ui<ComboBox>(window,"HistoryCamera").SelectedItem.ToString()=="CAM "+slot.Camera,"歷史長件錯圖");
                results.Add(string.Join(",",history?"history":"monitor",tray.Id,slot.Column,slot.Camera,local,box.X,box.Y,box.End));
            }
        }

        static void LongStripField()
        {
            var clicks=new List<string>{"page,tray,column,camera,local,x,y,yEndExclusive"};
            foreach(int variant in new[]{1,2,3,4})
            {
                int count=variant==4?3:2;
                bool stopped=variant==3;
                var dir=Fixture("long-strip-"+variant);var profile=new DeviceProfile();
                foreach(var camera in profile.Cameras)
                {
                    camera.Server="fixture"+camera.Id;camera.Ccf=Path.Combine(dir,camera.Server+".ccf");
                    File.WriteAllText(camera.Ccf,"test only");
                }
                profile.TrayStart.Mode=TrayStartMode.SensorDI;profile.Wheel.SetCompare=true;
                profile.Save(Path.Combine(dir,"devices.json"));
                var cfg=LongStripLayout(count);var master=Path.Combine(dir,"主配方.json");
                Directory.CreateDirectory(Path.Combine(dir,"參數"));
                File.WriteAllText(Path.Combine(dir,"參數","僅取像.json"),"{\"Version\":\"六條長件離線樣板\"}");
                Json.Save(master,cfg);
                var store=new Archive(Path.Combine(dir,"history"));var station=new Station(store);
                var rig=new LongStripRig();
                var w=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false,CreateRig=()=>rig};
                string id;
                w.Show();
                try
                {
                    Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                    Page(w,0);Ui<ComboBox>(w,"CaptureSource").SelectedIndex=1;Press(w,"StartDevice");
                    Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("下一盤已就緒"),"長件設備備機");
                    rig.Sample(true);rig.Sample(true);
                    Check(station.Current==null,"初始高電位開盤");
                    rig.Sample(false);rig.Sample(true);rig.Sample(true);
                    Pump(()=>rig.WheelTriggers==1,"長件 DI 開盤及 Compare");
                    Check(rig.Targets.Take(count).All(t=>t==40),"目標不是 40 幅");
                    var elapsed=Stopwatch.StartNew();
                    id=station.Current.Id;
                    var active=cfg.ActiveCameras();
                    var expected=active.ToDictionary(c=>c.Camera,c=>stopped && c.Camera==2?19:40);
                    var hashes=active.ToDictionary(c=>c.Camera,c=>SHA256.Create());
                    try
                    {
                        var feed=Task.Run(()=>{
                            for(int index=0;index<40;index++)
                            foreach(var camera in active.Reverse().Where(c=>expected[c.Camera]>index))
                            {
                                var frame=LongStripFrame(camera,index*StripFrame,variant);
                                var hash=hashes[camera.Camera];
                                hash.TransformBlock(frame.Bytes,0,frame.Bytes.Length,frame.Bytes,0);
                                long first=1001+(variant==2 && camera.Camera==2?1:0);
                                Check(rig.Deliver(camera.Camera,frame,first),"測試相機提早停拍");
                                Wait(()=>station.ReceivedThrough(id,camera.Camera)>=(index+1)*StripFrame,"等待長件行寫入",30000);
                            }
                            foreach(var camera in active)
                            {
                                if(expected[camera.Camera]==40)
                                    Check(!rig.Deliver(camera.Camera,null,1001),"替身已達 40 幅仍交圖");
                                var hash=hashes[camera.Camera];
                                var gap=new byte[StripWidth*StripFrame];
                                for(int i=expected[camera.Camera];i<40;i++)hash.TransformBlock(gap,0,gap.Length,gap,0);
                                hash.TransformFinalBlock(Array.Empty<byte>(),0,0);
                            }
                        });
                        Pump(()=>feed.IsCompleted,"長件交圖",LargeTimeout);feed.GetAwaiter().GetResult();
                        if(stopped)StopDeviceAndWait(w);
                        Pump(()=>station.Current.Closed && station.Unsaved.Length==0,"長件封存",LargeTimeout);
                        var tray=store.Read(id);
                        Check(store.Search("").Count()==1 && rig.WheelTriggers==1 && tray.Incomplete==stopped && tray.CaptureOnly &&
                            tray.Slots.Count==6 && tray.Cameras.All(c=>c.Inspections.Count==0),"盤數、檢測模式或完整性");
                        Check(tray.Burst.Source.Contains("Sensor DI") && tray.Burst.DiSample.Contains("有效邊緣 1 次") &&
                            tray.Burst.Cameras.Length==count,"DI 邊緣或時序未保存");
                        foreach(var c in tray.Cameras)
                        {
                            var clock=tray.Burst.Cameras.Single(b=>b.Camera==c.Id);
                            long first=1001+(variant==2 && c.Id==2?1:0);
                            int valid=expected[c.Id]*StripFrame;
                            Check(c.CompleteFrames==expected[c.Id] && c.Spans.Where(s=>s.Issue==null).Sum(s=>s.Count)==expected[c.Id]*StripFrame &&
                                  !clock.FirstCompare.HasValue && !clock.LastCompare.HasValue && clock.FirstFrameMs.HasValue &&
                                  (valid==StripHeight?clock.LastFrameMs>=clock.FirstFrameMs:!clock.LastFrameMs.HasValue),"相機幅數、原始行或時序");
                            var image=Raster.Load(store.FileFor(id,c.Image));
                            using(var sha=SHA256.Create())
                                Check(image.Width==StripWidth && image.Height==StripHeight && sha.ComputeHash(image.Bytes).SequenceEqual(hashes[c.Id].Hash),
                                    "完整 TIFF 像素不同 CAM "+c.Id);
                            int Marker(int y)=>image.Bytes[y*StripWidth]+256*image.Bytes[y*StripWidth+1];
                            Check(Marker(0)==first-1001 && Marker(valid-1)==first-1001+valid-1,"TIFF 首末行識別碼");
                            Console.WriteLine("PASS STRIP TIFF case {0} CAM {1}: {2}/40 frames, first/last source-row markers {3}/{4}, SHA-256 {5}",
                                variant,c.Id,c.CompleteFrames,Marker(0),Marker(valid-1),BitConverter.ToString(hashes[c.Id].Hash).Replace("-",""));
                        }
                        if(stopped)
                            Check(tray.Cameras[1].Spans.Where(s=>s.Issue!=null).Min(s=>s.Start)==9500 &&
                                tray.Cameras[1].Spans.Where(s=>s.Issue!=null).Sum(s=>s.Count)==10500,"中斷缺行沒有保留在原位置");
                        Check(tray.Slots.All(s=>s.State=="未檢測" || (stopped && s.Camera==2 && s.State=="檢測無效")),"取像樣板被判成 OK／NG／缺片");
                        CheckLongStripSlots(w,tray,false,clicks);
                        if(variant==2)Render(w,"六條長件-監控");
                        if(!stopped)StopDeviceAndWait(w);
                        Console.WriteLine("PASS STRIP CAPTURE case {0} {1}: one Sensor DI edge, {2} cameras, six products in one row, {3:F2}s through pixel verification",variant,id,count,elapsed.Elapsed.TotalSeconds);
                    }
                    finally{foreach(var hash in hashes.Values)hash.Dispose();}
                }
                finally{w.Close();}
                var reader=new MainWindow(new Station(new Archive(store.Root)),dir){ShowActivated=false,ShowInTaskbar=false};
                reader.Show();
                try
                {
                    var tray=reader.Runtime.Store.Read(id);
                    Page(reader,2);Ui<TextBox>(reader,"Query").Text=id;Press(reader,"SearchButton");
                    Pump(()=>Ui<TextBox>(reader,"HistoryBurst").Text==tray.Burst.Describe(),"重新開啟長件的歷史時序",LargeTimeout);
                    CheckLongStripSlots(reader,tray,true,clicks);
                    if(variant==2)Render(reader,"六條長件-歷史");
                    Console.WriteLine("PASS STRIP HISTORY case "+variant+" "+id+": reopened by ID; six slot and camera mappings.");
                }
                finally{reader.Close();}
            }
            File.WriteAllLines(Path.Combine(root,"slot-mapping.csv"),clicks);
            Console.WriteLine("PASS LONG STRIP FIELD: four trays, nine pixel-exact TIFFs including one partial image, 48 monitor/history slot checks.");
        }

        static byte[] StripDigest(string path)
        {
            var image=Raster.Load(path);
            Check(image.Width==StripWidth && image.Height==StripHeight && image.Format==PixelFormats.Gray8,"樣板包 TIFF 尺寸或格式");
            using(var sha=SHA256.Create())return sha.ComputeHash(image.Bytes);
        }

        static void LongStripReplay(string sample)
        {
            var master=Path.Combine(Path.GetFullPath(sample),"主配方.json");
            var paths=new[]{"CAM1.tif","CAM2.tif"}.Select(name=>Path.Combine(sample,name)).ToArray();
            var hashes=paths.Select(StripDigest).ToArray();
            var dir=Fixture("unpacked-sample");var store=new Archive(Path.Combine(dir,"history"));
            var station=new Station(store);string id;
            var w=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                Page(w,0);w.ChooseFiles=(f,m)=>paths.Reverse().ToArray();Press(w,"ImagesButton");
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"解壓後原圖與參數就緒",LargeTimeout);
                Press(w,"TriggerButton");
                Pump(()=>station.Current?.Closed==true && station.Unsaved.Length==0,"解壓樣板從監控封存",LargeTimeout);
                var saved=store.Search("").Single();id=saved.Id;
                Check(saved.CaptureOnly && saved.Slots.Count==6 && saved.Slots.All(s=>s.State=="未檢測") && !saved.Incomplete &&
                    saved.Cameras.All(c=>c.CompleteFrames==40),"樣板監控封存");
                foreach(var camera in saved.Cameras)
                    Check(StripDigest(store.FileFor(id,camera.Image)).SequenceEqual(hashes[camera.Id-1]),"解壓樣板監控 TIFF");
                Console.WriteLine("PASS STRIP ZIP CAPTURE: {0}, both archived TIFFs matched the unpacked sample.",id);
            }
            finally{w.Close();}

            var reopened=new Station(new Archive(store.Root));
            var reader=new MainWindow(reopened,dir){ShowActivated=false,ShowInTaskbar=false};
            reader.Show();
            try
            {
                Page(reader,2);Ui<TextBox>(reader,"Query").Text=id;Press(reader,"SearchButton");
                var list=Ui<ComboBox>(reader,"HistoryList");
                Pump(()=>list.Items.Count==1 && ((string)list.SelectedItem)?.StartsWith(id)==true &&
                    Ui<Button>(reader,"ReplayHistoryButton").IsEnabled,"依盤號回查解壓樣板",LargeTimeout);
                Press(reader,"ReplayHistoryButton");
                Pump(()=>Ui<ScrollViewer>(reader,"ReplayPage").IsVisible && Ui<Button>(reader,"ReplayTrigger").IsEnabled,"以原設定回放",LargeTimeout);
                Press(reader,"ReplayTrigger");
                Pump(()=>Ui<Button>(reader,"StepButton").IsEnabled,"解壓樣板單步就緒",LargeTimeout);
                Press(reader,"PauseButton");
                for(int frame=0;frame<40;frame++)
                {
                    Press(reader,"StepButton");
                    int y=frame*StripFrame,overlap=frame==0?0:50;
                    string raw=$"原幅 {frame+1}　原圖行 {y}–{y+StripFrame-1}　共 500 行";
                    Pump(()=>Ui<TextBlock>(reader,"RawLabel").Text==raw &&
                        reopened.View(()=>reopened.CameraPreviews.Count==2 && reopened.CameraPreviews.Values.All(p=>p.Job.Frame==frame+1)) &&
                        (frame==39 || Ui<Button>(reader,"StepButton").IsEnabled),raw,LargeTimeout);
                    foreach(var pair in reopened.CameraPreviews)
                    {
                        var preview=pair.Value;
                        int offset=pair.Key==2?1:0;
                        Check(preview.Job.Frame==frame+1 && preview.Job.SendStart==y-overlap && preview.Job.Pixels.Height==StripFrame+overlap &&
                            preview.Raw.Bytes[0]+256*preview.Raw.Bytes[1]==y+offset && preview.Raw.Bytes[2]==pair.Key &&
                            preview.Job.Pixels.Bytes[0]+256*preview.Job.Pixels.Bytes[1]==y-overlap+offset,
                            "解壓樣板 CAM "+pair.Key+" 第 "+(frame+1)+" 幅的原幅或重疊行");
                    }
                    Check(reopened.CameraPreviews.Count==2,"回放漏相機");
                    if(frame==20)Render(reader,"六條長件-第21幅回放");
                }
                Pump(()=>reopened.Unsaved.Length==0,"解壓樣板回放盤封存",LargeTimeout);
                var replay=reopened.Store.Read(reopened.Current.Id);
                Check(replay.Parent==id && replay.Id!=id && replay.Cameras.All(c=>c.CompleteFrames==40),"回放來源與封存幅數");
                foreach(var camera in replay.Cameras)
                    Check(StripDigest(reopened.Store.FileFor(replay.Id,camera.Image)).SequenceEqual(hashes[camera.Id-1]),"解壓樣板回放 TIFF");
                Console.WriteLine("PASS STRIP ZIP REPLAY: {0} -> {1}, 2 x 40 steps; 500/550 rows and all four TIFFs matched the unpacked sample.",id,replay.Id);
            }
            finally{reader.Close();}
        }
    }
}
