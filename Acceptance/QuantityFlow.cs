using System;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        static void QuantityEvidenceGaps()
        {
            var plan=new CameraPlan {Camera=1,Enabled=true,Rows=2,Columns=2,ExpectedProducts=3};
            var tray=new Tray {Config=new Layout {Cameras=new[]{plan}},Closed=true};
            // A pre-upgrade archive with verified empty slots but no ProductSeen field.
            foreach(var state in new[]{"OK","NG","缺片","缺片"})
                tray.Slots.Add(new Slot{Camera=1,Row=tray.Slots.Count/2+1,Column=tray.Slots.Count%2+1,State=state});
            Check(ProductCounts.For(tray).Missing==1 && ProductCounts.DisplayState(tray,tray.Slots.Last())=="空位","舊盤空位與缺片");
            tray.FrameOnly=true;Check(ProductCounts.For(tray).Missing==null && ProductCounts.For(tray).Observed==null,"逐幅推算片數");
            tray.FrameOnly=false;tray.Slots.Last().State="檢測無效";
            Check(ProductCounts.For(tray).Missing==null && ProductCounts.For(tray).Observed==null,"漏幅或錯誤不得確認缺片");
            tray.Slots.Last().State="空位";
            tray.Config.Cameras=new[]{plan,new CameraPlan{Camera=2,Enabled=true,Columns=1,Rows=1,ExpectedProducts=0}};
            tray.Slots.Add(new Slot{Camera=2,Row=1,Column=3,State="OK"});
            Check(ProductCounts.For(tray).Observed==3 && ProductCounts.For(tray).Missing==1 && ProductCounts.For(tray).Unexpected==1,"跨相機多片抵銷缺片");
            Console.WriteLine("PASS QUANTITY-EDGE: older archives, frame-only/invalid results, camera-local shortages and unexpected products.");
        }

        static void QuantityWindow()
        {
            var present=new[]{1,2,4};
            var detector=new Detector {Answer=job=>{
                var reply=Empty(job);
                foreach(int position in present)
                {
                    int y=100+(position-1)/2*2500-job.SendStart;
                    if(y>=0 && y+15<=job.Pixels.Height)
                        reply.Regions.Add(new Region {Stage="Full",Bounds=new Box {X=10+(position-1)%2*60,Y=y,W=12,H=15}});
                }
                return reply;
            }};
            var station=new Station(new Archive(Fixture("QuantityUI")),detector);
            var w=new MainWindow(station,Fixture("quantity-recipes")){ShowActivated=false,ShowInTaskbar=false};
            string dir=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","..","samples","雙機3列10行"));
            w.Show();
            try
            {
                Pump(()=>w.IsLoaded,"片數視窗啟動");
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{Path.Combine(dir,"單機4格預計3片.json")};Press(w,"OpenMasterButton");
                Page(w,0);w.ChooseFiles=(f,m)=>new[]{Path.Combine(dir,"CAM1.tif")};Press(w,"ImagesButton");
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"四格就緒");
                Page(w,1);Ui<ComboBox>(w,"FrameHeight").SelectedItem=500;Page(w,0);
                Check(!Ui<Button>(w,"TriggerButton").IsEnabled && Ui<TextBlock>(w,"NextReady").Text.Contains("5000"),"尺寸錯誤未擋住");
                Page(w,1);Ui<ComboBox>(w,"FrameHeight").SelectedItem=1000;Page(w,0);
                w.ChooseFiles=(f,m)=>new[]{Path.Combine(root,"missing-image.tif")};Press(w,"ImagesButton");
                Pump(()=>Ui<TextBlock>(w,"NextReady").Text.Contains("原圖載入失敗"),"更換原圖失敗");
                Check(!Ui<Button>(w,"TriggerButton").IsEnabled,"換圖失敗沿用舊圖");
                w.ChooseFiles=(f,m)=>new[]{Path.Combine(dir,"CAM1.tif")};Press(w,"ImagesButton");
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"重新載入原圖");
                var capture=RunQuantity(w,station,"未檢測","未檢測");
                Check(capture.Slots.All(s=>s.State=="未檢測"),"僅取像推算出產品");
                Ui<ComboBox>(w,"Mode").SelectedIndex=1;
                var normal=RunQuantity(w,station,"3","0");
                Check(normal.Slots.Count(s=>s.State=="空位")==1 && normal.Cameras.Single().Image==null,"可變空位誤報異常");
                present=new[]{1,4};
                var shortTray=RunQuantity(w,station,"2","1");
                Check(shortTray.Slots.Count(s=>s.State=="空位")==2 && shortTray.Cameras.Single().Image!=null,"缺片盤保存或格位結果");
                Render(w,"Quantity-short");
                Page(w,1);Ui<Expander>(w,"MasterEditor").IsExpanded=true;w.UpdateLayout();
                var editor=Ui<StackPanel>(w,"PlanRows").Children.Cast<CameraPlanEditor>().First();
                var field=(TextBox)editor.FindName("FixedEmpty");field.Text="3,3";
                Press(w,"ApplyMasterButton");Check(Ui<TextBlock>(w,"Validation").Text.Contains("固定空位"),"不合法固定空位");
                field.Text="3";Press(w,"ApplyMasterButton");Check(Ui<TextBlock>(w,"Validation").Text.Contains("已預選"),"固定空位套用");
                Page(w,0);present=new[]{1,2,4};
                var fixedNormal=RunQuantity(w,station,"3","0");
                Check(fixedNormal.Slots.Single(s=>s.Row==2 && s.Column==1).State=="預留空位","固定空位位置");
                present=new[]{1,2,3};
                var misplaced=RunQuantity(w,station,"3","1");
                Check(ProductCounts.For(misplaced).Unexpected==1 && misplaced.Slots.Single(s=>s.Row==2 && s.Column==2).State=="缺片" &&
                    misplaced.Slots.Single(s=>s.Row==2 && s.Column==1).Reason.Contains("預留空位出現產品"),"放錯格抵銷缺片");
                Console.WriteLine("PASS QUANTITY-WPF: four slots / expected three: capture unknown; variable observed 3 -> missing 0, observed 2 -> missing 1 with two empty cells. Fixed slot 3 reserved; misplaced product did not cancel missing required slot. Live/history and abnormal-only image policy checked.");
            }
            finally{w.Close();}
        }
        static Tray RunQuantity(MainWindow w,Station station,string seen,string missing)
        {
            string previous=station.Current?.Id;Press(w,"TriggerButton");
            Pump(()=>station.Current!=null && station.Current.Id!=previous && station.Current.Closed && station.Unsaved.Length==0,"四格盤保存");
            var tray=station.Store.Read(station.Current.Id);
            string expected="格位 4　預計 3 片　實見 "+seen+"　缺片 "+missing;
            Check(tray.Counts.Description().Contains(expected) && tray.Cameras.Single().Counts.Description().Contains(expected) && ProductCounts.For(tray).Description().Contains(expected),"封存數量 "+ProductCounts.For(tray).Description());
            var live=(TextBlock)Ui<TrayView>(w,"CurrentCard").FindName("Progress");
            Pump(()=>live.Text.Contains(expected),"監控 "+expected);
            Page(w,2);Ui<TextBox>(w,"Query").Text=tray.Id;Press(w,"SearchButton");
            var historical=(TextBlock)Ui<TrayView>(w,"HistoricalCard").FindName("Progress");
            Pump(()=>((TextBlock)Ui<TrayView>(w,"HistoricalCard").FindName("Number")).Text.Contains(tray.Id) && historical.Text.Contains(expected) && Ui<TextBox>(w,"HistorySnapshot").Text.Contains(expected),"歷史 "+expected);
            Page(w,0);Console.WriteLine("Quantity tray "+tray.Id+" "+expected);return tray;
        }
    }
}
