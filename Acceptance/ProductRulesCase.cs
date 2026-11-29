using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AoiStation;
using SeamFixture;

namespace Acceptance
{
    partial class Program
    {
        static Raster DotImage(params int[] xy)
        {
            var r=new Raster(120,1000,PixelFormats.Gray8);
            for(int i=0;i<xy.Length;i+=2)r.Bytes[xy[i+1]*r.Stride+xy[i]]=251;
            return r;
        }
        static void ProductRulesWindow()
        {
            CompareClusterSearch();
            string dir=Fixture("product-rule-input"),parameters=Directory.CreateDirectory(Path.Combine(dir,"params")).FullName;
            string file=Path.Combine(parameters,"stage.json");File.WriteAllText(file,"{}");
            var cfg=new Layout{MasterName="逐片黑點",Frames=2,FrameHeight=500,Overlap=50,
                Cameras=new[]{new CameraPlan{Camera=1,Enabled=true,Mode="頭尾",Head=file,Tail=file,Rows=1,Columns=2,ExpectedProducts=2}},
                ProductRules=new ProductRuleSet{Enabled=true}};
            cfg.ProductRules.Scales.Add(new ProductScale{Camera=1,X=0.1m,Y=0.1m});
            cfg.ProductRules.Rules.Add(new DefectRule{Kind="黑點",WindowW=2,WindowH=2,Local=3});
            cfg.ApplyArrangement();
            var archive=new Archive(Fixture("product-rule-history"));
            var station=new Station(archive,new ProductDotDetector());
            var spread=DotImage(4,70,30,110,50,320);
            var seam=DotImage(15,491,20,499,30,511);
            Func<string,Raster,Tray> scan=(name,image)=>{
                var input=ReplayInput.From(image,null);input.Settings.CameraId=1;
                var run=new ReplaySource(station,cfg,new[]{input},false,name);
                while(!run.Done)run.Step();Saved(station);
                var tray=archive.Read(run.Id);
                Check(ReplayInput.History(archive,tray)[0].Image.Bytes.SequenceEqual(image.Bytes),"TIFF "+name);
                Console.WriteLine("PRODUCT-RULE "+name+" "+run.Id+" "+string.Join(" | ",tray.Slots.Select(s=>s.State+" "+s.Reason)));
                return tray;
            };
            Check(scan("分散",spread).Slots[0].State=="OK","分散誤判");
            var group=scan("集中",DotImage(18,80,27,88,34,94)).Slots[0];
            Check(group.State=="NG" && group.RuleResults.Single().Defects.Length==3,"集中未命中");
            var border=scan("兩枚各兩點",DotImage(54,100,58,105,60,101,64,106));
            Check(border.Slots.All(s=>s.State=="OK" && s.Defects.Count==2),"跨片相加");
            var crossed=scan("跨接縫",seam);
            var left=crossed.Slots[0];
            Check(left.State=="NG" && left.Defects.Count==3 && left.Defects.Count(d=>d.Sources.Count==2)==2 &&
                left.RuleResults.Single().Defects.SequenceEqual(new[]{1,2,3}),"跨幅去重與邊界等號");
            cfg.ProductRules.Enabled=false;
            var old=scan("相同分散圖關閉",spread);
            Check(old.Slots[0].State=="NG" && old.Slots[0].RuleResults==null && !old.Config.ProductRules.Enabled,"關閉未沿用原判");
            cfg.ProductRules.Enabled=true;
            var rule=cfg.ProductRules.Rules[0];
            rule.Metric="核心面積";rule.CountFloor=.01m;rule.Size=.01m;rule.Total=3;
            var exact=scan("面積數量等號",spread).Slots[0];
            Check(exact.RuleResults.Count(r=>r.Hit)==4 && exact.State=="NG","面積與總數等號");
            rule.CountFloor=.011m;rule.Size=.02m;
            Check(scan("小點未達計數下限",seam).Slots[0].State=="OK","計數下限");
            var unknown=DotImage(12,100);unknown.Bytes[100*unknown.Stride+12]=252;
            Check(scan("缺少實際面積",unknown).Slots[0].State=="檢測無效","未知面積放行");
            rule.Kind="未知種類";
            Check(scan("未列類型",spread).Slots[0].State=="檢測無效","未列類型放行");
            rule.Kind="黑點";rule.Size=null;rule.Total=null;rule.CountFloor=null;rule.Metric="外框寬";
            rule.Action="只記錄";Check(scan("只記錄",seam).Slots[0].State=="OK","明示只記錄");
            rule.Action="直接 NG";Check(scan("直接NG",spread).Slots[0].State=="NG","直接NG");
            rule.Action="依門檻";
            var bad=Json.Copy(cfg);bad.ProductRules.Scales.Clear();
            try{bad.Validate(1);throw new Exception("缺少校正仍可用局部規則");}
            catch(InvalidDataException ex) when(ex.Message.Contains("CAM 1")){}
            bad.ProductRules.Rules.Clear();
            try{bad.Validate(1);throw new Exception("空規則仍可啟用");}
            catch(InvalidDataException ex) when(ex.Message.Contains("缺陷類型")){}
            ProductRuleUi(cfg,dir,station,seam);
            Console.WriteLine("PASS PRODUCT-RULES: off/on, spread, cluster, adjacent products, 500-row seam, inclusive size/count/floor, unknown measurements, snapshots and TIFFs.");
        }
        static void ProductRuleUi(Layout cfg,string dir,Station station,Raster image)
        {
            var master=Path.Combine(dir,"master.json");Json.Save(master,cfg);
            var original=Path.Combine(dir,"CAM1.tif");image.Save(original);
            var w=new MainWindow(station,null){ShowInTaskbar=false,ShowActivated=false};
            string id;
            w.Show();
            try
            {
                Page(w,1);w.ChooseFiles=(f,m)=>new[]{master};Press(w,"OpenMasterButton");
                Ui<Expander>(w,"MasterEditor").IsExpanded=true;
                var editor=Ui<ProductRuleEditor>(w,"RuleEditor");
                ((Expander)editor.FindName("Panel")).IsExpanded=true;
                w.UpdateLayout();
                var grid=(DataGrid)editor.FindName("RulesGrid");
                Check(grid.Items.Count==1 && ((ProductRuleEditor.Entry)grid.Items[0]).Local=="3","主配方欄位載入");
                var row=(ProductRuleEditor.Entry)grid.Items[0];row.Local="0";Press(w,"ApplyMasterButton");
                Check(station.MasterSwitchError!=null,"錯誤門檻仍就緒");
                row.Local="3";Press(w,"ApplyMasterButton");
                Check(station.MasterSwitchError==null,"修復未生效");
                w.ChooseMasterDestination=()=>Path.Combine(dir,"saved.json");Press(w,"SaveMasterButton");
                Check(Json.Load<Layout>(w.ChooseMasterDestination()).ProductRules.Rules.Single().Local==3,"儲存門檻");
                editor.BringIntoView();w.UpdateLayout();Render(w,"rules-editor");
                Page(w,0);Ui<ComboBox>(w,"Mode").SelectedIndex=1;
                w.ChooseFiles=(f,m)=>new[]{original};Press(w,"ImagesButton");
                Pump(()=>Ui<Button>(w,"TriggerButton").IsEnabled,"逐片主配方就緒");
                Press(w,"TriggerButton");Pump(()=>Ui<Button>(w,"MonitorStep").IsEnabled,"可送第一幅");
                Press(w,"MonitorStep");Pump(()=>station.Current.Cameras[0].CompleteFrames>=1,"第一幅");
                Pump(()=>Ui<Button>(w,"MonitorStep").IsEnabled,"可送第二幅");Press(w,"MonitorStep");Pump(()=>station.Current.Closed && station.Unsaved.Length==0,"第二幅封存");
                id=station.Current.Id;
                SelectRuleSlot(w,false);
                Check(Ui<TextBlock>(w,"Detail").Text.Contains("區內最多 3"),"監控缺判定理由");
                Render(w,"rules-monitor");
            }
            finally {w.Close();}
            var reopened=new Station(new Archive(station.Store.Root));
            var history=new MainWindow(reopened,null){ShowInTaskbar=false,ShowActivated=false};
            history.Show();
            try
            {
                Page(history,2);Ui<TextBox>(history,"Query").Text=id;Press(history,"SearchButton");
                Pump(()=>((TextBlock)Ui<TrayView>(history,"HistoricalCard").FindName("Number")).Text.Contains(id),"重開歷史盤");
                SelectRuleSlot(history,true);
                var marks=(Canvas)Ui<ImageViewer>(history,"HistoryImage").FindName("Marks");
                Pump(()=>marks.Children.OfType<System.Windows.Shapes.Rectangle>().Any(r=>r.Stroke==Brushes.Gold),"歷史群聚框");
                Check(Ui<TextBlock>(history,"HistoryDetail").Text.Contains("缺陷 #1、2、3"),"缺少命中缺陷索引");
                Render(history,"rules-history");
                var viewer=Ui<ImageViewer>(history,"HistoryImage");
                viewer.BringIntoView();history.UpdateLayout();
                viewer.Locate(reopened.Store.Read(id).Slots[0].RuleResults.Single().Window);
                Pump(()=>marks.Children.OfType<System.Windows.Shapes.Rectangle>().Count(r=>r.Stroke==Brushes.OrangeRed)==3,"三個群聚成員");
                Render(viewer,"rules-cluster-zoom",96);
            }
            finally {history.Close();}
        }
        static void CompareClusterSearch()
        {
            var rng=new Random(1824);
            for(int sample=0;sample<160;sample++)
            {
                var slot=new Slot();
                for(int i=0;i<25;i++)slot.Defects.Add(new Defect{Bounds=new Box{X=rng.Next(36),Y=rng.Next(36),W=rng.Next(1,5),H=rng.Next(1,5)}});
                var ids=Enumerable.Range(1,slot.Defects.Count).ToList();
                var rule=new DefectRule{Kind="點",WindowW=rng.Next(1,22)*.1m,WindowH=rng.Next(1,22)*.2m,Local=1};
                var scale=new ProductScale{X=.1m,Y=.2m};
                var dots=slot.Defects.Select(d=>new {X=d.Bounds.X+d.Bounds.W/2m,Y=d.Bounds.Y+d.Bounds.H/2m}).ToArray();
                int max=(from a in dots from b in dots select dots.Count(p=>p.X>=a.X && (p.X-a.X)*.1m<=rule.WindowW &&
                    p.Y>=b.Y && (p.Y-b.Y)*.2m<=rule.WindowH)).Max();
                var result=ProductCluster.Find(slot,ids,rule,scale,40,40);
                Check(result.Defects.Length==max && result.Window.Inside(40,40),"群聚與窮舉不同");
            }
            Console.WriteLine("PASS RULE-CLUSTER: 160 seeded layouts vs exhaustive X/Y center enumeration, anisotropic calibration and exact edges.");
        }
        static void SelectRuleSlot(MainWindow w,bool history)
        {
            var card=Ui<TrayView>(w,history?"HistoricalCard":"CurrentCard");
            var cells=(System.Windows.Controls.Primitives.UniformGrid)card.FindName("Cells");
            var button=cells.Children.OfType<Button>().First();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        }
    }
}
