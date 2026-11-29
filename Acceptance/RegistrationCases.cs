using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using AoiStation;
using SeamFixture;
using Path=System.IO.Path;

namespace Acceptance
{
    partial class Program
    {
        static void RegistrationWindow()
        {
            var parameters=PlanFixtures();
            RegistrationTray(parameters,"within",2,-2,-2,2);
            RegistrationTray(parameters,"limit",3,3,-3,-3);
            RegistrationTray(parameters,"over-x-positive",4,0,-3,0);
            RegistrationTray(parameters,"over-x-negative",2,0,-4,0);
            RegistrationTray(parameters,"over-y",0,4,0,-4);
            RegistrationTray(parameters,"straddle",0,0,0,0);
            RegistrationTray(parameters,"outside-grid",0,0,0,0);
            RegistrationTray(parameters,"location-error",0,0,0,0);
            RegistrationTray(parameters,"mixed-timeout",0,0,0,0);
        }

        static void RegistrationTray(string parameters,string name,int x1,int y1,int x2,int y2)
        {
            bool mixed=name=="mixed-timeout",straddle=name=="straddle",outside=name=="outside-grid";
            bool unlocated=name=="location-error";
            int height=mixed?1000:5000;
            string input=Fixture("registration-"+name),master=Path.Combine(input,"master.json");
            var files=new string[2];
            var layout=new Layout{Cameras=new CameraPlan[2],FrameHeight=500,Frames=height/500,Overlap=0,OnlyAbnormal=true};
            for(int i=0;i<2;i++)
            {
                int cam=i+1,dx=i==0?x1:x2,dy=i==0?y1:y2,boundary=cam*40;
                var plan=Plan(cam,mixed?"頭尾":"全幅",parameters);
                plan.RegistrationMargin=3;
                if(mixed)
                {
                    plan.Rows=1;plan.ExpectedProducts=3;plan.SeamReviewLines=20;
                    plan.Grid=new GridCalibration{Width=120,Height=1000,Rows=1,Columns=3,
                        First=B(0,100,40,410),Last=B(80,100,40,410)};
                }
                layout.Cameras[i]=plan;
                if(outside)
                {
                    plan.ExpectedProducts=0;
                    plan.Grid=new GridCalibration{Width=120,Height=height,Rows=10,Columns=3,
                        First=B(0,0,40,180),Last=B(80,2700,40,180)};
                }
                var img=new Raster(120,height,PixelFormats.Gray8);
                for(int y=0;y<height;y++)
                {
                    img.Bytes[y*img.Stride]=(byte)(128+dx);
                    img.Bytes[y*img.Stride+1]=(byte)(128+dy);
                }
                if(outside)img.Bytes[4100*img.Stride+boundary]=211;
                else if(mixed)
                {
                    img.Bytes[110*img.Stride+10]=210;
                    if(cam==2)img.Bytes[505*img.Stride+10]=214;
                }
                else if(straddle)
                {
                    img.Bytes[990*img.Stride+boundary-1]=(byte)(cam==1?212:213);
                    img.Bytes[980*img.Stride+(cam==1?110:10)]=211;
                }
                else
                {
                    byte marker=unlocated?(byte)215:(byte)211;
                    img.Bytes[(999+dy)*img.Stride+boundary-1+dx]=marker;
                    img.Bytes[(1000+dy)*img.Stride+boundary+dx]=marker;
                }
                files[i]=Path.Combine(input,"CAM"+cam+".tif");img.Save(files[i]);
            }
            Json.Save(master,layout);
            var station=new Station(new Archive(Fixture("RegistrationHistory")),new MarkerDetector{UseRegistrationMarkers=true},
                new StationOptions{TimeoutMs=mixed?1200:10000});
            var w=new MainWindow(station,Fixture("registration-settings")){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                var editors=Ui<StackPanel>(w,"PlanRows").Children.Cast<CameraPlanEditor>().Take(2).ToArray();
                Check(editors.Length==2 && editors.All(ed=>((TextBox)ed.FindName("OffsetLimit")).Text=="3"),"主配方未載入兩機容差");
                if(name=="within")
                {
                    Ui<Expander>(w,"MasterEditor").IsExpanded=true;w.UpdateLayout();
                    ((TextBox)editors[0].FindName("OffsetLimit")).Text="2";
                    string saved=Path.Combine(input,"edited.json");w.ChooseMasterDestination=()=>saved;Press(w,"SaveMasterButton");
                    var limits=Json.Load<Layout>(saved).ActiveCameras().Select(p=>p.RegistrationMargin);
                    Check(limits.SequenceEqual(new[]{2,3}),"每機定位容差須獨立存入主配方");
                    w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                }
                Page(w,0);w.ChooseFiles=(f,m)=>files;Press(w,"ImagesButton");
                Ui<ComboBox>(w,"Mode").SelectedIndex=1;Ui<TextBox>(w,"ExternalId").Text=name;
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"雙機就緒 "+name);
                Press(w,"TriggerButton");
                Pump(()=>station.Current?.Closed==true && (station.Unsaved.Length==0 || station.HasSaveFailure),"監控開盤及結算 "+name,30000);
                var tray=station.Store.Read(station.Current.Id);
                Check(tray.Config.Columns==6 && tray.Config.Rows==(mixed?1:10) && tray.Slots.Count==(mixed?6:60),"雙機盤面 "+name);
                foreach(var cam in tray.Cameras)
                {
                    int id=cam.Id,dx=id==1?x1:x2,dy=id==1?y1:y2;
                    bool uncertain=unlocated || Math.Abs(dx)>3 || Math.Abs(dy)>3;
                    Check(cam.CompleteFrames==layout.Frames && cam.Recipe.Parameters.RegistrationMargin==3 && cam.InspectionSchedule
                        .Where(s=>s.SeamTargets==null).All(s=>s.OffsetX==dx && s.OffsetY==dy),"逐幅偏移或快照 "+name);
                    Check(Raster.Load(files[id-1]).Bytes.SequenceEqual(Raster.Load(station.Store.FileFor(tray.Id,cam.Image)).Bytes),"TIFF 原圖不符");
                    var slots=tray.Slots.Where(s=>s.Camera==id).ToArray();
                    int assigned=slots.Sum(s=>s.Defects.Count);
                    Check(assigned==(outside?0:mixed||straddle?1:uncertain?0:2) && cam.Unassigned.Count==(outside||straddle?1:uncertain?2:0),
                        name+" CAM "+id+" 已歸屬 "+assigned+" 待複核 "+cam.Unassigned.Count);
                    if(outside)
                    {
                        var observation=cam.Unassigned.Single();
                        Check(tray.Counts.Missing==0 && observation.Bounds.X==id*40 && observation.Bounds.Y==4100 && observation.Source.Frame==9 &&
                            observation.Reason.Contains("未定位到唯一片位"),"校正格外刮傷");
                    }
                    else if(mixed)
                    {
                        var s=slots.Single(p=>p.Column==(id-1)*3+1);
                        Check(s.Defects.Single().Bounds.Y==110 && (id==1?s.HasIncompleteDefects() &&
                            s.Reason.Contains("尾段未確認") && s.Reason.Contains("逾時") && !tray.Counts.Missing.HasValue:s.State=="NG"),"混合判定 "+s.State+" "+s.Reason);
                    }
                    else if(straddle)
                    {
                        Check(slots.Count(s=>s.Row==2 && s.State=="檢測無效")==2 && slots.Single(s=>s.State=="NG").Column==(id==1?3:4),"格線兩側受影響格");
                        Check(cam.Unassigned.Single().Bounds.W==2 && cam.Unassigned[0].Bounds.X==id*40-1 && cam.Unassigned[0].Bounds.Y==990,"跨格原圖框");
                    }
                    else for(int k=0;k<2;k++)
                    {
                        int col=(id-1)*3+id+k,x=id*40-1+k+dx,y=999+k+dy;
                        var s=slots.Single(p=>p.Row==2+k && p.Column==col);
                        var src=uncertain?cam.Unassigned.Single(u=>u.Camera==id && u.Bounds.X==x && u.Bounds.Y==y &&
                            u.OffsetX==dx && u.OffsetY==dy && u.Reason.Contains(unlocated?"測試定位標記遺失":"超過")).Source:s.Defects.Single(d=>d.Bounds.X==x && d.Bounds.Y==y).Sources.Single();
                        Check(s.State==(uncertain?"檢測無效":"NG") && src.Frame==y/500+1 && src.LocalBounds.Y==y%500 && src.LocalBounds.X==x,
                            "刮傷歸屬／送檢座標 "+name);
                    }
                }
                foreach(bool history in new[]{false,true})
                {
                    if(history){Page(w,2);Ui<TextBox>(w,"Query").Text=tray.Id;Press(w,"SearchButton");}
                    var card=Ui<TrayView>(w,history?"HistoricalCard":"CurrentCard");
                    var cells=(UniformGrid)card.FindName("Cells");
                    Pump(()=>cells.Children.OfType<Button>().Count()==tray.Slots.Count &&
                        cells.Children.OfType<Button>().All(b=>((Slot)b.Tag).Final),"盤面就緒 "+name);
                    foreach(var s in tray.Slots)
                    {
                        var button=cells.Children.OfType<Button>().Single(b=>((Slot)b.Tag).Row==s.Row && ((Slot)b.Tag).Column==s.Column);
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        string detail=Ui<TextBlock>(w,history?"HistoryDetail":"Detail").Text;
                        Check(detail.Contains(tray.Id) && detail.Contains("CAM "+s.Camera) && detail.Contains("整盤第 "+s.Column+" 列、第 "+s.Row+" 行") &&
                            s.Defects.All(d=>detail.Contains("刮傷 ("+d.Bounds.X+", "+d.Bounds.Y+")")),name+" 點格 "+detail);
                        if(s.HasIncompleteDefects())Check(detail.Contains("已發現缺陷") && detail.Contains("尾段未確認") &&
                            ((TextBlock)card.FindName("Summary")).Text.Contains("無效中已發現缺陷 1 片"),"盤面混合狀態");
                    }
                    if(tray.Cameras.Any(c=>c.Unassigned.Count>0))
                        DriveModal<Window>(()=>ClickControl(card,"OwnershipReview"),d=>CheckRegistrationMarks(d,tray));
                }
                Console.WriteLine("PASS WPF-REGISTRATION {0} {1} CAM1 ({2},{3}), CAM2 ({4},{5}), assigned={6}, unassigned={7}, both TIFFs exact, monitor/history each clicked {8} cells; raw review overlays verified.",
                    name,tray.Id,x1,y1,x2,y2,tray.Slots.Sum(s=>s.Defects.Count),tray.Cameras.Sum(c=>c.Unassigned.Count),tray.Slots.Count);
            }
            finally{w.Close();}
        }

        static void CheckRegistrationMarks(Window dialog,Tray tray)
        {
            var children=((DockPanel)dialog.Content).Children;
            var choose=children.OfType<ComboBox>().Single();
            var viewer=children.OfType<ImageViewer>().Single();
            var marks=(Canvas)viewer.FindName("Marks");
            Check(choose.Items.Count==tray.Cameras.Sum(c=>c.Unassigned.Count),"待複核觀測數");
            for(int i=0;i<choose.Items.Count;i++)
            {
                choose.SelectedIndex=i;
                var obs=(UnassignedObservation)choose.SelectedItem;
                Pump(()=>marks.Children.OfType<Rectangle>().Any(r=>r.Stroke==Brushes.Red && r.StrokeDashArray.Count>0),"原圖待複核紅框 "+obs);
                var box=obs.Bounds;
                int left=Math.Max(0,box.X-64),top=Math.Max(0,box.Y-64);
                int width=Math.Min(tray.Cameras.Single(c=>c.Id==obs.Camera).Width,box.Right+64)-left;
                double scale=((Canvas)viewer.FindName("Surface")).Width/width;
                var mark=marks.Children.OfType<Rectangle>().Single();
                Check(Math.Abs(Canvas.GetLeft(mark)/scale+left-box.X)<0.01 && Math.Abs(Canvas.GetTop(mark)/scale+top-box.Y)<0.01 &&
                    children.OfType<TextBlock>().Single().Text.Contains(obs.Reason),"複核紅框原圖位置／原因");
            }
        }
    }
}
