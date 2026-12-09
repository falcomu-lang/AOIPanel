using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        class BurstFixture : FixtureRig, IBurstRig, ISensorPollingRig
        {
            public event Action SensorEdge;
            public SensorPolling Polling {get;}=new SensorPolling();
            public int Requests,Target;
            public readonly int[] Rows=new int[2];
            readonly Raster[] frames;
            public BurstFixture(int width)
            {
                ImageWidth=width;
                frames=new[]{new Raster(width,500,PixelFormats.Gray8),new Raster(width,500,PixelFormats.Gray8)};
            }
            public void Sensor(bool active){if(Polling.Sample(active))SensorEdge?.Invoke();}
            public void SensorAt(bool active,long tick){if(Polling.Sample(active,tick))SensorEdge?.Invoke();}
            readonly Action<int,long?,long?>[] reports=new Action<int,long?,long?>[2];
            public virtual void BeginCamera(int camera,int framesPerCamera,Action<int,long?,long?> frameReceived)
            {
                if(camera==1)Requests++;
                Target=framesPerCamera;Rows[camera-1]=0;reports[camera-1]=frameReceived;
            }
            public static byte Pixel(int camera,int x,int y)
            {
                // At slot origins encode camera, row and column; other pixels vary across each seam.
                return (byte)(camera*40+(y/2000)*3+x/40+(y%2000)*13+x%40);
            }
            public void CompareLines(int camera,int count)
            {
                int i=camera-1;
                while(count-->0 && Rows[i]<Target*500)
                {
                    int y=Rows[i]++;
                    var frame=frames[i];
                    for(int x=0;x<frame.Width;x++)frame.Bytes[(y%500)*frame.Stride+x]=Pixel(camera,x,y);
                    if(Rows[i]%500==0){reports[i](Rows[i]/500,null,null);Pixels(camera,Rows[i]-500,frame.Slice(0,500));}
                }
            }
        }
        static void BurstWindow(bool fullWidth=false)
        {
            string inputs=PlanFixtures();
            var layout=new Layout{MasterName="雙機定幅開盤",FrameHeight=500,Frames=40,Clock="Encoder",
                Cameras=new[]{Plan(1,"頭尾",inputs),Plan(2,"全幅",inputs)}};
            int width=fullWidth?16384:120;
            var modes=new[]{TrayStartMode.SensorDI,TrayStartMode.CameraInput,TrayStartMode.Manual};
            foreach(var mode in modes.Take(fullWidth?2:3))
            {
                string dir=Fixture("burst-"+mode);
                var profile=new DeviceProfile();
                foreach(var c in profile.Cameras)
                {
                    c.Server="board"+c.Id;c.Ccf=Path.Combine(dir,c.Server+".ccf");File.WriteAllText(c.Ccf,"offline");
                }
                profile.Wheel.SetCompare=true;profile.Save(Path.Combine(dir,"devices.json"));
                string master=Path.Combine(dir,"master.json");Json.Save(master,layout);
                var station=new Station(new Archive(Path.Combine(dir,"history")));
                var rig=new OwnedBurstFixture(width);
                var w=new MainWindow(station,dir){ShowActivated=false,ShowInTaskbar=false,CreateRig=()=>rig};
                w.Show();
                try
                {
                    Pump(()=>w.IsLoaded,"開盤來源視窗");
                    OpenSettings(w,"相機設定");
                    Ui<ComboBox>(w,"TrayStartSource").SelectedIndex=(int)mode;
                    Ui<ComboBox>(w,"StartCamera").SelectedIndex=1;
                    Press(w,"SaveDevices");
                    var saved=Json.Load<DeviceProfile>(Path.Combine(dir,"devices.json"));
                    Check(saved.TrayStart.Mode==mode,"開盤來源未保存");
                    Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                    Page(w,0);Ui<ComboBox>(w,"CaptureSource").SelectedIndex=1;
                    bool scan=!fullWidth && mode==TrayStartMode.SensorDI;
                    if(scan)Ui<CheckBox>(w,"PerTrayCode").IsChecked=true;
                    Press(w,"StartDevice");
                    Action<string> register=code=>{
                        Pump(()=>Ui<Button>(w,"RegisterCodeButton").IsEnabled,"等待登錄盤號");
                        Ui<TextBox>(w,"ExternalId").Text=code;Press(w,"RegisterCodeButton");
                    };
                    if(scan)register("LOT-A");
                    Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains(saved.TrayStart.Description()),"未顯示來源");
                    rig.CompareLines(1,500);rig.Edge(1);
                    if(mode==TrayStartMode.SensorDI)
                    {
                        long ms=System.Diagnostics.Stopwatch.Frequency/1000;
                        long start=System.Diagnostics.Stopwatch.GetTimestamp()-50*ms;
                        rig.SensorAt(true,start);rig.SensorAt(true,start+2*ms);
                        rig.SensorAt(false,start+4*ms);rig.SensorAt(false,start+44*ms);
                        Ui<Expander>(w,"TriggerDiagnosticsPanel").IsExpanded=true;
                        Pump(()=>Ui<TextBox>(w,"DiagnosticTimeline").Text.Contains("成功讀取 4 次　有效邊緣 0 次　最近間隔 40 ms　平均 14.667 ms　最長 40 ms"),"DI 讀取間隔 2/2/40 ms");
                    }
                    else rig.Sensor(true);
                    if(mode!=TrayStartMode.CameraInput)rig.Edge(2);
                    if(mode!=TrayStartMode.SensorDI){rig.Sensor(false);rig.Sensor(true);}
                    Check(station.Current==null && rig.Requests==0,"閒置脈波、啟動高電位或未選來源開盤");
                    Action trigger=()=>
                    {
                        if(mode==TrayStartMode.SensorDI){rig.Sensor(false);rig.Sensor(true);rig.Sensor(true);}
                        else if(mode==TrayStartMode.CameraInput)rig.Edge(2);
                        else Press(w,"ManualTrayButton");
                    };
                    trigger();
                    Pump(()=>rig.WheelTriggers==1,"第一盤啟動連拍");
                    Check(station.Current!=null && rig.Requests==1 && rig.Target==40 && rig.WheelTriggers==1,"單次觸發或幅數有誤");
                    var id=station.Current.Id;
                    rig.CompareLines(1,20500);rig.CompareLines(2,19500);
                    Pump(()=>Ui<TextBlock>(w,"LiveDeviceState").Text.Contains("40/40 幅 已停拍") &&
                        Ui<TextBlock>(w,"LiveDeviceState").Text.Contains("39/40 幅"),"逐機停拍進度");
                    if(mode!=TrayStartMode.Manual)
                    {
                        if(scan)
                        {
                            register("LOT-B");
                            using(LockEvents(Path.Combine(station.Store.Root,"events.jsonl")))
                            {
                                trigger();
                                Check(station.RecentEvents.Any(e=>e.Contains("LOT-B") && e.Contains("拒收紀錄已暫存")),"事件等待補寫提示");
                                Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("LOT-B 遭拒收"),"重新掃碼提示");
                                Render(w,"busy-rescan");
                            }
                            Pump(()=>!Directory.EnumerateFiles(Path.Combine(station.Store.Root,".pending-events"),"*.json").Any(),"B 拒收自動補寫");
                        }
                        else
                        {
                            trigger();
                            Pump(()=>station.RecentEvents.Any(e=>e.Contains(saved.TrayStart.Description()) &&
                                e.Contains("上一盤仍取像中")),"等待相機觸發拒收事件完成寫入");
                        }
                        string[] recorded;
                        using(var stream=LockEvents(Path.Combine(station.Store.Root,"events.jsonl")))
                        using(var reader=new StreamReader(stream))recorded=reader.ReadToEnd().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
                        var entry=recorded
                            .Select(Json.Read<Dictionary<string,string>>)
                            .Single(e=>e["message"].Contains("上一盤仍取像中"));
                        Check(entry["message"].Contains(saved.TrayStart.Description()) &&
                            !string.IsNullOrWhiteSpace(entry["tray"]) && entry["tray"]!=id,"第 39 幅拒收缺少來源、原因或獨立流水號");
                        if(scan)
                        {
                            Check(entry["external"]=="LOT-B" && station.Current.External=="LOT-A","忙碌拒收錯用盤號");
                        }
                    }
                    Check(rig.Requests==1 && station.Current.Id==id,"取像中的重複開盤");
                    rig.CompareLines(2,1000);
                    Pump(()=>station.Current.Closed && station.Unsaved.Length==0,"定幅盤封存",LargeTimeout);
                    var tray=station.Store.Read(id);
                    if(mode==TrayStartMode.SensorDI)
                    {
                        Check(tray.Burst?.DiSample?.Contains("有效邊緣 1 次")==true,"開盤時 DI 輪詢取樣錯誤");
                        Console.WriteLine("PASS DI POLL: 2/2/40 ms observed in monitor; initial active and held level ignored. Opening edge snapshot: "+tray.Burst.DiSample);
                    }
                    Check(tray.Burst!=null && !tray.Burst.Simulated && tray.Burst.Cameras.All(c=>c.FirstFrameMs.HasValue &&
                        c.LastFrameMs>=c.FirstFrameMs && c.FirstCompare==null && c.LastCompare==null) &&
                        tray.Burst.Describe().Contains("實體首行同步待上機確認"),"沒有板端證據卻發布實體首脈波，或缺少時序");
                    Check(station.Store.Search("").Count()==1 && tray.Slots.Count==60 && !tray.Incomplete &&
                        tray.Cameras.Count==2 && tray.Cameras.All(c=>c.CompleteFrames==40) && rig.Rows.All(n=>n==20000),"盤數、格數或尾行錯誤");
                    foreach(var c in tray.Cameras)
                    {
                        var img=Raster.Load(station.Store.FileFor(id,c.Image));
                        Check(img.Width==width && img.Height==20000,"TIFF 尺寸");
                        for(int y=0;y<img.Height;y++)for(int x=0;x<img.Width;x++)
                            if(img.Bytes[y*img.Stride+x]!=BurstFixture.Pixel(c.Id,x,y))throw new Exception("TIFF 像素 "+c.Id+" "+x+","+y);
                    }
                    if(fullWidth)
                    {
                        Console.WriteLine("PASS FULL WIDTH "+mode+" "+id+": 2 x 16384x20000 Gray8 TIFF, 655360000 decoded pixels matched, 40 frames/camera and one 6x10 tray.");
                        continue;
                    }
                    var clicks=new List<string>{"page,tray,column,row,camera,localColumn,x,y,pixel"};
                    VerifyButtons(w,tray,false,clicks);Page(w,2);VerifyButtons(w,tray,true,clicks);
                    Check(Ui<TextBox>(w,"HistorySnapshot").Text.Contains(saved.TrayStart.Description()),"封存來源未顯示");
                    File.WriteAllLines(Path.Combine(dir,"clicks.csv"),clicks);
                    Page(w,0);
                    if(scan)
                    {
                        trigger();
                        Pump(()=>station.RecentEvents.Any(e=>e.Contains("缺少本盤條碼")),"未重新掃碼須拒收");
                        Check(station.Current.Id==id && rig.WheelTriggers==1,"沿用遭拒條碼");
                        register("LOT-C");
                    }
                    Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("下一盤已就緒"),"等待下一盤");
                    if(scan)Render(w,"rescan-ready");
                    trigger();Pump(()=>rig.WheelTriggers==2,"第二盤啟動連拍");
                    Check(station.Current.Id!=id && rig.Requests==2,"第二次觸發");
                    rig.CompareLines(2,20000);rig.CompareLines(1,20000);
                    Pump(()=>station.Current.Closed && station.Unsaved.Length==0,"第二盤封存");
                    Check(station.Store.Search("").Count()==2,"第二盤數量");
                    if(scan)
                    {
                        Check(station.Store.Read(station.Current.Id).External=="LOT-C","第三盤條碼錯誤");
                        Console.WriteLine("PASS RESCAN: A accepted; B busy refusal kept B; unscanned edge rejected; C accepted, 2 trays.");
                    }
                    Console.WriteLine("PASS BURST "+mode+": 2 distinct starts, first tray "+id+
                        ", 6x10, both cameras stopped at 40x500, extra compare pulses, 2 pixel-exact TIFFs, 60 monitor + 60 history clicks.");
                }
                finally{w.Close();}
            }
        }
    }
}
