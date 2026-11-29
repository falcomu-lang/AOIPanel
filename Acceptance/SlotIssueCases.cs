using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AoiStation;
using SeamFixture;

namespace Acceptance
{
    partial class Program
    {
        static void SlotIssueCases()
        {
            var parameters=PlanFixtures();
            var store=new Archive(Fixture("SlotIssueHistory"));
            GapBetweenCells(parameters,store,false);
            GapBetweenCells(parameters,store,true);
            string first=MultipleIssues(parameters,store,false);
            string reversed=MultipleIssues(parameters,store,true);
            Check(first==reversed,"兩輪片位原因和幅序不同");
            Console.WriteLine("PASS SLOT-ISSUE ORDER: identical final reason in both completion orders: "+first);
        }

        static Layout IssueLayout(string parameters,int frames,int overlap)
        {
            var layout=new Layout{Frames=frames,FrameHeight=500,Overlap=overlap,Cameras=new CameraPlan[2]};
            for(int i=0;i<2;i++)
            {
                var plan=Plan(i+1,"全幅",parameters);plan.Rows=1;plan.ExpectedProducts=3;
                plan.Grid=new GridCalibration{Width=120,Height=frames*500,Columns=3,Rows=1,
                    First=B(5,0,30,frames*500),Last=B(85,0,30,frames*500)};
                layout.Cameras[i]=plan;
            }
            return layout;
        }

        static Raster IssueImage(int height)
        {
            var image=new Raster(120,height,PixelFormats.Gray8);
            for(int y=0;y<height;y++){image.Bytes[y*image.Stride]=128;image.Bytes[y*image.Stride+1]=128;}
            return image;
        }

        static void VerifyIssueCard(MainWindow w,Tray tray,string cardName)
        {
            bool history=cardName=="HistoricalCard";
            if(history){Page(w,2);Ui<TextBox>(w,"Query").Text=tray.Id;Press(w,"SearchButton");}
            else Page(w,0);
            var card=Ui<TrayView>(w,cardName);
            var cells=(UniformGrid)card.FindName("Cells");
            Pump(()=>((TextBlock)card.FindName("Number")).Text.StartsWith(tray.Id) &&
                cells.Children.OfType<Button>().Count()==6 && cells.Children.OfType<Button>().All(b=>((Slot)b.Tag).Final),
                "盤面結算 "+tray.External);
            foreach(var slot in tray.Slots)
            {
                var btn=cells.Children.OfType<Button>().Single(b=>((Slot)b.Tag).Column==slot.Column);
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                string detail=Ui<TextBlock>(w,history?"HistoryDetail":"Detail").Text;
                Check(detail.Contains(tray.Id) && detail.Contains("CAM "+slot.Camera) &&
                    detail.Contains("整盤第 "+slot.Column+" 列、第 1 行") && detail.Contains(slot.State) &&
                    (slot.Reason==null || detail.Contains(slot.Reason)) &&
                    slot.Defects.All(d=>detail.Contains(d.Kind+" ("+d.Bounds.X+", "+d.Bounds.Y+")")),
                    cardName+" 片位／刮傷／原因不符 "+detail);
            }
            if(tray.Cameras.Any(c=>c.Unassigned.Count>0))
                DriveModal<Window>(()=>ClickControl(card,"OwnershipReview"),d=>CheckRegistrationMarks(d,tray));
        }

        static void GapBetweenCells(string parameters,Archive store,bool locationFailure)
        {
            string scenario=locationFailure?"lost-registration":"between-cells";
            var layout=IssueLayout(parameters,1,0);
            string dir=Fixture(scenario),master=Path.Combine(dir,"主配方.json");
            Json.Save(master,layout);
            string[] files=new string[2];
            for(int i=0;i<2;i++)
            {
                var img=IssueImage(500);
                if(i==0 && locationFailure)img.Bytes[3]=201;
                img.Bytes[120*img.Stride+10]=216; // Full OK in the first cell
                img.Bytes[120*img.Stride+50]=211; // Full NG in the second
                img.Bytes[120*img.Stride+90]=216;
                // CAM 1 returns a whole region in the gap. CAM 2 returns a region in
                // cell one with only its scratch in the gap (raw x=36).
                img.Bytes[150*img.Stride+(i==0?39:32)]=(byte)(i==0?211:217);
                files[i]=Path.Combine(dir,"CAM"+(i+1)+".tif");img.Save(files[i]);
            }
            var station=new Station(store,new MarkerDetector{UseRegistrationMarkers=true});
            var w=new MainWindow(station,Fixture("issue-settings")){ShowInTaskbar=false,ShowActivated=false};
            w.Show();
            try
            {
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");Page(w,0);
                w.ChooseFiles=(f,m)=>files;Press(w,"ImagesButton");
                Ui<ComboBox>(w,"Mode").SelectedIndex=1;Ui<TextBox>(w,"ExternalId").Text=scenario;
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"格間情境就緒");Press(w,"TriggerButton");
                Pump(()=>station.Current?.Closed==true && station.Unsaved.Length==0,"格間情境封存");
                var tray=store.Read(station.Current.Id);
                foreach(var c in tray.Cameras)
                {
                    bool lost=c.Id==1 && locationFailure;
                    var slots=tray.Slots.Where(s=>s.Camera==c.Id).OrderBy(s=>s.Column).ToArray();
                    var states=slots.Select(s=>s.State);
                    Check(states.SequenceEqual(lost?Enumerable.Repeat("檢測無效",3):new[]{"OK","NG","OK"}) &&
                        slots.Sum(s=>s.Defects.Count)==(lost?0:1) && c.Unassigned.Count==(lost?2:1),"格間／全幅失敗 "+c.Id);
                    Check(c.Unassigned.Any(u=>u.Camera==c.Id && u.Source.Frame==1 && u.Bounds.Y==150 && u.Bounds.X==(c.Id==1?39:36)) &&
                        (lost?slots.All(s=>s.Reason.Contains("測試整幅定位失敗")) && c.Unassigned.Any(u=>u.Bounds.X==50 && u.Bounds.Y==120):
                        slots[1].Defects.Single().Bounds.X==50 && slots.All(s=>s.Issues==null || s.Issues.Count==0)),"框錯歸或無效原因遺失");
                    Check(Raster.Load(files[c.Id-1]).Bytes.SequenceEqual(Raster.Load(store.FileFor(tray.Id,c.Image)).Bytes),"格間 TIFF");
                }
                VerifyIssueCard(w,tray,"CurrentCard");VerifyIssueCard(w,tray,"HistoricalCard");
                Console.WriteLine("PASS SLOT-GAP "+scenario+" "+tray.Id+" monitor/history all 6, TIFFs exact; "+
                    string.Join(" / ",tray.Cameras.Select(c=>"CAM"+c.Id+" "+string.Join(",",tray.Slots.Where(s=>s.Camera==c.Id).Select(s=>s.State))+" review="+c.Unassigned.Count)));
            }finally{w.Close();}
        }

        static string MultipleIssues(string parameters,Archive store,bool timeoutFirst)
        {
            string scenario=timeoutFirst?"timeout-first":"scratch-first";
            var layout=IssueLayout(parameters,4,50);
            var normal=IssueImage(2000);
            foreach(int x in new[]{10,50,90})normal.Bytes[1480*normal.Stride+x]=216;
            var broken=normal.Slice(0,2000);broken.Bytes[2]=209; // test DLL waits for cancellation on frame 1
            broken.Bytes[1480*broken.Stride+10]=211;
            string id=null;
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var detector=new MarkerDetector{UseRegistrationMarkers=true,
                OnInput=j=>j.TrayId==id && j.Camera==1 && j.Frame==4?release.Task:Task.CompletedTask};
            var station=new Station(store,detector,new StationOptions{TimeoutMs=4000});
            var settings=new[]{ReplayInput.From(broken,null).Settings,ReplayInput.From(normal,null).Settings};
            id=station.Trigger(layout,settings,false,scenario);
            var trayA=station.Current;
            Func<int,bool> finished=frame=>station.View(()=>trayA.Cameras[0].InspectionSchedule.Any(s=>s.Frame==frame && s.FinishedUtc.HasValue));
            string next;
            try
            {
                station.Receive(id,1,0,broken.Slice(0,500));
                if(timeoutFirst)Pump(()=>finished(1),"第一幅實際逾時先於漏拍與刮傷");
                station.Gap(id,1,1000,"漏拍 500 行");
                station.Receive(id,1,1000,broken.Slice(1000,1000));
                station.Receive(id,2,0,normal);station.Seal(id);
                Pump(()=>finished(3),"第 3 幅刮傷抵達");
                Check(timeoutFirst==finished(1),"未產生指定的回傳順序");
                // Frame 4 is held by the fixture so even the timeout-first case still
                // has outstanding inspection when the normal next tray starts.
                next=station.Trigger(layout,settings,false,scenario+"-next");
                station.Receive(next,1,0,normal);station.Receive(next,2,0,normal);station.Seal(next);
                Check(station.Unsaved.Contains(id) && station.Current.Id==next && station.Previous.Id==id,"下一盤未與 A 同時在站內");
            }
            finally{release.TrySetResult(true);}
            Saved(station);
            var a=store.Read(id);var b=store.Read(next);
            var slot=a.Slots.Single(s=>s.Column==1);
            var scratch=slot.Defects.Single();
            var issues=slot.Issues;
            var spans=a.Cameras[0].InspectionSchedule.ToDictionary(s=>s.Frame);
            Check(slot.HasIncompleteDefects() && !a.Counts.Missing.HasValue && issues.Count==2 &&
                issues[0].FirstFrame==1 && issues[0].LastFrame==1 && issues[0].Reason=="檢測回傳逾時" &&
                issues[1].FirstFrame==2 && issues[1].LastFrame==2 && issues[1].Start==500 && issues[1].End==1000 &&
                issues[1].Reason=="漏拍 500 行" && slot.Reason.Contains("第 1 幅　檢測回傳逾時") &&
                slot.Reason.Contains("第 2 幅　漏拍 500 行"),"封存逐項原因／幅號 "+slot.Reason);
            Check(scratch.Kind=="刮傷" && scratch.Bounds.X==10 && scratch.Bounds.Y==1480 &&
                scratch.Sources.Select(s=>s.Frame).OrderBy(f=>f).SequenceEqual(new[]{3,4}) &&
                spans[1].InspectorCall>0 && spans[1].Error=="檢測回傳逾時" &&
                (timeoutFirst?spans[1].FinishedUtc<spans[3].FinishedUtc:spans[3].FinishedUtc<spans[1].FinishedUtc),"亂序／去重／逾時證據");
            Check(a.Cameras[0].CompleteFrames==3 && a.Cameras[1].CompleteFrames==4 &&
                a.Slots.Where(s=>s.Camera==2).All(s=>s.State=="OK") && b.Slots.Count==6 &&
                b.Slots.All(s=>s.State=="OK" && s.Defects.Count==0 && (s.Issues==null || s.Issues.Count==0)) &&
                b.Cameras.All(c=>c.CompleteFrames==4),"跨盤、跨機結算");
            Array.Clear(broken.Bytes,500*broken.Stride,500*broken.Stride);
            foreach(var tray in new[]{a,b})foreach(var c in tray.Cameras)
                Check(Raster.Load(store.FileFor(tray.Id,c.Image)).Bytes.SequenceEqual((tray==a && c.Id==1?broken:normal).Bytes),"跨盤像素");
            var w=new MainWindow(station,Fixture("issue-settings")){ShowInTaskbar=false,ShowActivated=false};
            w.Show();
            try
            {
                VerifyIssueCard(w,a,"PreviousCard");VerifyIssueCard(w,b,"CurrentCard");
                VerifyIssueCard(w,a,"HistoricalCard");VerifyIssueCard(w,b,"HistoricalCard");
            }finally{w.Close();}
            Console.WriteLine("PASS MULTI-ISSUE "+scenario+" A="+id+" B="+next+" timeout F1="+spans[1].FinishedUtc.Value.ToString("O")+
                " scratch F3="+spans[3].FinishedUtc.Value.ToString("O")+"; one scratch at (10,1480), F3+4; A pending at B capture, B all 6 OK, four TIFFs exact; "+slot.Reason);
            return slot.Reason;
        }
    }
}
