using System;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;
using AoiStation;
using SeamFixture;

namespace Acceptance
{
    partial class Program
    {
        static void ScratchOverlayExample()
        {
            CaptureScratchExample(false);
        }

        static string CaptureScratchExample(bool pair)
        {
            var plan=Plan(2,"頭尾",PlanFixtures());
            plan.Columns=2;plan.Rows=plan.ExpectedProducts=1;plan.FixedEmptySlots=new[]{1};
            plan.SeamReviewLines=80;
            plan.Grid=new GridCalibration{Width=640,Height=1500,Rows=1,Columns=2,
                First=B(12,925,292,455),Last=B(332,925,292,455)};
            string prefix=pair?"scratch-pair":"scratch";
            var input=Fixture(prefix+"-input");
            string master=Path.Combine(input,"master.json"),imagePath=Path.Combine(input,"CAM2.tif");
            Json.Save(master,new Layout{Frames=3,FrameHeight=500,Overlap=50,Cameras=new[]{plan}});
            var image=new Raster(640,1500,PixelFormats.Gray8);
            for(int y=1052;y<1184;y++)
                for(int x=355;x<515;x++)
                    image.Bytes[y*image.Stride+x]=(byte)(74+(x/6+y/7)%10);
            image.Bytes[1110*image.Stride+410]=100;
            image.Bytes[1110*image.Stride+430]=101;
            image.Bytes[900*image.Stride+10]=220;
            int[] offsets={0,1,3,5,8,9,10,13,16,17,20,22}, widths={3,5,6,6,5,6,6,6,6,6,6,6};
            for(int i=0;i<offsets.Length;i++)
                for(int x=0;x<widths[i];x++)
                {
                    int at=(1124+i)*image.Stride+436+offsets[i]+x;
                    image.Bytes[at]=211;
                    if(pair)image.Bytes[at+10]=211;
                }
            image.Save(imagePath);

            var store=new Archive(Fixture(prefix+"-history"));
            var station=new Station(store,new ScratchOutlineFixture());
            var window=new MainWindow(station,Fixture(prefix+"-settings")){ShowInTaskbar=false,ShowActivated=false};
            window.Show();
            try
            {
                Page(window,1);window.ChooseFiles=(f,m)=>new[]{master};Press(window,"OpenMasterButton");
                Page(window,0);window.ChooseFiles=(f,m)=>new[]{imagePath};Press(window,"ImagesButton");
                Ui<ComboBox>(window,"Mode").SelectedIndex=1;Ui<TextBox>(window,"ExternalId").Text=pair?"相鄰雙刮傷":"刮傷輪廓對照";
                Pump(()=>Ui<Button>(window,"TriggerButton").IsEnabled,"示例就緒");
                Press(window,"TriggerButton");
                Pump(()=>station.Current?.Closed==true && station.Unsaved.Length==0,"示例封存");
                var tray=store.Read(station.Current.Id);var cam=tray.Cameras.Single();
                var slot=tray.Slots.Single(s=>s.Defects.Any());
                var replies=cam.ContourSubmissions.Where(s=>s.Paths.Any()).ToArray();
                int count=pair?2:1;
                Check(slot.Camera==2 && slot.Column==2 && slot.Row==1 && slot.State=="NG" &&
                    slot.Defects.Count==count && replies.Length==2 && replies.Count(s=>s.IsSeamReview)==1,"相機、片位與兩次送檢");
                var defects=slot.Defects.OrderBy(d=>d.Bounds.X).ToArray();
                foreach(var reply in replies)
                {
                    Check(reply.SendStart==(reply.IsSeamReview?500:950) && reply.Height==(reply.IsSeamReview?1000:550)
                        && reply.Paths.Count==count && reply.Paths.All(p=>p.Closed),"刮傷來源高度及輪廓數");
                    for(int i=0;i<count;i++)
                    {
                        var d=defects[i];
                        var source=d.Sources.Single(s=>s.JobKey==reply.JobKey);
                        Check(d.Sources.Count==2 && d.AmbiguousObservations==null && d.Bounds.X==436+10*i &&
                            d.Bounds.Y==1124 && d.Bounds.W==28 && d.Bounds.H==12 && source.DefectIndex==(reply.IsSeamReview?count-1-i:i) &&
                            source.ProductU==40+10*i && source.ProductV==20,"逐筆刮傷框、反序索引及本體中心");
                    }
                }
                Check(Raster.Load(store.FileFor(tray.Id,cam.Image)).Bytes.SequenceEqual(image.Bytes),"原 TIFF 逐像素");
                Console.WriteLine("PASS SCRATCH-OVERLAY "+tray.Id+" CAM2 R1C2 NG, raw F3 (550) and seam F2+3 (1000) each returned "+count+"; final defects="+count);
                return tray.Id;
            }
            finally{window.Close();}
        }
    }
}
