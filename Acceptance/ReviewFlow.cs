using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AoiStation;

namespace Acceptance
{
    partial class Program
    {
        sealed class ReviewFixture : IFrameDetector
        {
            public string Version=>"離線已知回傳／驗收專用";
            public void ValidateRecipe(int cam,Recipe recipe){}
            public Task<Reply> InspectAsync(Job j,CancellationToken token)
            {
                bool newVersion=j.Recipe.Version=="驗收 B";
                var f=new FrameOutcome{Grade="OK",Pass=true,Error=""};
                if(j.Camera==1 && j.Frame<=2)
                {
                    f.Grade="NG";f.Pass=false;
                    f.Defects.Add(new Defect{Kind="接縫點",Bounds=B(newVersion?12:10,95-j.SendStart,4,4)});
                    if(!newVersion && j.Frame==1)f.Defects.Add(new Defect{Kind="反光",Bounds=B(30,25,4,4)});
                }
                if(j.Camera==1 && j.Frame==3 && newVersion)f.Error="已知錯誤";
                if(j.Camera==1 && j.Frame==4 && newVersion)f.Grade="WARN";
                if(j.Camera==2 && j.Frame==1)
                {
                    foreach(int x in newVersion?new[]{9,5}:new[]{5,9})f.Defects.Add(new Defect{Kind="提示",Bounds=B(x,20,2,2)});
                }
                return Task.FromResult(new Reply{Key=j.Key,Outcome=f});
            }
        }
        static string reviewA,reviewB;
        static void ExpectInvalid(Action action,string msg)
        {
            try{action();}catch(InvalidDataException){return;}
            throw new Exception(msg);
        }
        static void ReviewEvidence()
        {
            var store=new Archive(Fixture("標準樣本示範"));var s=new Station(store,new ReviewFixture());
            var cfg=new Layout{FrameHeight=100,Frames=4,Overlap=20,Rows=1,Columns=2};
            var group=SampleInputs(2,400);
            group[1].Spans=Enumerable.Range(0,4).Select(i=>new SpanRecord{Start=i*100,Frame=i+1,Count=100,Issue=i==2?"漏幅":null}).ToList();
            string pa=Fixture("review-recipe-A"),pb=Fixture("review-recipe-B");
            foreach(var dir in new[]{pa,pb})
            {
                Samples.CreateRecipes(dir,2);
                for(int i=0;i<2;i++)
                {
                    var path=Path.Combine(dir,"CAM"+(i+1)+".json");var recipe=Json.Load<RecipeFile>(path);
                    recipe.Version=dir==pa?"驗收 A":"驗收 B";Json.Save(path,recipe);
                    if(dir==pa)group[i].Settings.RecipePath=path;
                }
            }
            var run=new ReplaySource(s,cfg,group,false,"標準樣本 A");while(!run.Done)run.Step();Saved(s);reviewA=run.Id;
            var tray=store.Read(reviewA);var raw=File.ReadAllBytes(store.FileFor(reviewA,"tray.json"));
            var sample=store.MakeSample(reviewA,"接縫、反光與漏檢");
            var first=tray.Cameras[0].Inspections.Single(f=>f.Frame==1);
            for(int i=0;i<2;i++)
            {
                var d=first.Outcome.Defects[i];var m=new HumanMark{Key=Archive.FrameBoxKey(1,first,i),Camera=1,Source=d.Kind,Bounds=d.Bounds,Status="待確認",Note="初判"};
                store.SaveMark(reviewA,m);m.Status=i==0?"確認缺陷":"誤判";m.Note=i==0?"跨幅同一位置":"反光";store.SaveMark(reviewA,m);
            }
            store.SaveMark(reviewA,new HumanMark{Key="manual/known",Camera=1,Source="人工框選",Status="漏檢",Bounds=B(22,235,3,4)});
            ExpectInvalid(()=>store.SaveMark(reviewA,new HumanMark{Key="gap",Camera=2,Status="漏檢",Bounds=B(2,215,2,2)}),"缺行可標漏檢");
            var log=new Archive(store.Root).Reviews(reviewA);
            Check(log.Changes.Count==5 && log.Latest().Count()==3 && raw.SequenceEqual(File.ReadAllBytes(store.FileFor(reviewA,"tray.json"))),"原始紀錄或人工修訂歷程");
            var replay=ReplayInput.History(store,tray);
            foreach(var input in replay){input.Settings.Archived=null;input.Settings.RecipePath=Path.Combine(pb,"CAM"+input.Settings.CameraId+".json");}
            var second=new ReplaySource(s,cfg,replay,false,"同樣本 B",reviewA);
            while(!second.Done)second.Step();Saved(s);reviewB=second.Id;
            var rows=store.CompareRuns(reviewA,reviewA,reviewB);
            Check(rows.Count==8 && rows.Count(r=>r.Different)==4 && rows.Single(r=>r.Camera==2 && r.Frame==3).Gap,"差異與缺行／回傳順序");
            var seam=rows.Single(r=>r.Camera==1 && r.Frame==2);
            Check(seam.Start==80 && seam.Height==120 && seam.A.Outcome.Defects.Single().Bounds.Y==15 &&
                seam.Human.Single().Bounds.Y==95 && rows[0].Human.Count==2,"原幅、送檢、重疊複判座標");
            var error=rows.Single(r=>r.Camera==1 && r.Frame==3);
            Check(error.AStatus=="OK" && error.BStatus=="NG" && error.B.Outcome.Pass && error.B.Outcome.Error=="已知錯誤" &&
                rows.Any(r=>r.AStatus=="OK" && r.BStatus=="OK" && r.Different),"Pass、Error、Grade 差異");
            var noDll=new ReplaySource(s,cfg,replay,true,"僅取像",reviewA);while(!noDll.Done)noDll.Step();Saved(s);
            Check(store.CompareRuns(reviewA,reviewB,noDll.Id).Where(r=>!r.Gap).All(r=>r.BStatus=="未檢測"),"同源雙回放與未檢測");
            var pathB=store.FileFor(reviewB,"CAM1.tif");var original=File.ReadAllBytes(pathB);
            try
            {
                var pixel=Raster.Load(pathB);pixel.Bytes[0]^=1;pixel.Save(pathB);
                ExpectInvalid(()=>store.CompareRuns(reviewA,reviewA,reviewB),"相差一個像素仍可比對");
            }finally{File.WriteAllBytes(pathB,original);}
            var manifest=store.FileFor(reviewB,"tray.json");var saved=File.ReadAllBytes(manifest);
            try
            {
                var b=store.Read(reviewB);b.Config.Overlap++;Json.Save(manifest,b);
                ExpectInvalid(()=>store.CompareRuns(reviewA,reviewA,reviewB),"重疊不同仍可比對");
                b.Config.Overlap--;var c=b.Cameras[0];
                var originalDigest=c.PixelSha256;c.PixelSha256=new string('0',64);Json.Save(manifest,b);
                ExpectInvalid(()=>store.CompareRuns(reviewA,reviewA,reviewB),"與執行時指紋不符仍可比對");
                c.PixelSha256=originalDigest;c.Image=null;Json.Save(manifest,b);
                Check(store.CompareRuns(reviewA,reviewA,reviewB).Count==8,"未留存 TIFF 的回放像素指紋");
                var hash=c.PixelSha256;c.PixelSha256=null;Json.Save(manifest,b);
                ExpectInvalid(()=>store.CompareRuns(reviewA,reviewA,reviewB),"缺像素證據仍可比對");
                c.PixelSha256=hash;
                b.Parent=null;Json.Save(manifest,b);
                ExpectInvalid(()=>store.CompareRuns(reviewA,reviewA,reviewB),"無關盤仍可比對");
            }finally{File.WriteAllBytes(manifest,saved);}
            Check(store.Samples(m=>{throw new Exception(m);}).Single().TrayId==sample.TrayId,"標準樣本未保存");
            var demo=new Archive(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"..","..","..","..","samples","標準樣本比對")));
            var shipped=demo.Samples(m=>{throw new Exception(m);}).Single();
            var candidate=demo.Search("同樣本 B").Single();
            Check(demo.CompareRuns(shipped.TrayId,shipped.TrayId,candidate.Id).Count(r=>r.Different)==4 &&
                ReplayInput.History(demo,demo.Read(shipped.TrayId)).Length==2,"隨附樣本或配方封存有誤");
            Console.WriteLine("PASS SHIPPED REVIEW: A/B demo archive and portable recipe package verified.");
            Console.WriteLine("PASS REVIEW: 2 cameras x 4 frames, 4 changed, reordered boxes equivalent, seam y=95 -> 15, gap protected; immutable tray and 5 human revisions; rejects 1 pixel, overlap and parent mismatch. A="+reviewA+" B="+reviewB);
        }
        static void ReviewWindow()
        {
            var store=new Archive(Path.Combine(root,"標準樣本示範"));var w=new MainWindow(new Station(store),null){ShowActivated=false,ShowInTaskbar=false};
            w.Show();
            try
            {
                Page(w,2);Ui<TextBox>(w,"Query").Text=reviewA;Press(w,"SearchButton");
                var marks=Ui<ListBox>(w,"ReviewList");var ds=Ui<ListBox>(w,"DefectList");
                Pump(()=>marks.Items.Count==3 && Ui<Button>(w,"DrawMiss").IsEnabled && ds.Items.Count==3,"歷史標準盤");
                ds.SelectedIndex=0;Ui<ComboBox>(w,"ReviewStatus").SelectedIndex=1;Ui<TextBox>(w,"ReviewNote").Text="WPF 現場覆核";
                Press(w,"SaveReview");Pump(()=>marks.SelectedItem is HumanMark && ((HumanMark)marks.SelectedItem).Note=="WPF 現場覆核","人工複判儲存");
                var view=Ui<ImageViewer>(w,"HistoryImage");var surface=(Canvas)view.FindName("Surface");
                var width=store.Read(reviewA).Cameras[0].Width;
                double scale=surface.Width/width;
                Ui<TextBox>(w,"ReviewNote").Text="OK 幅漏檢";Press(w,"DrawMiss");
                view.BeginDrag(new Point(12.2*scale,320.2*scale));view.EndDrag(new Point(16.2*scale,325.2*scale));
                Pump(()=>marks.Items.OfType<HumanMark>().Any(m=>m.Status=="漏檢" && m.Bounds.X==12 && m.Bounds.Y==320 && m.Bounds.W==5 && m.Bounds.H==6),"OK 畫幅框選漏檢");
                Press(w,"SaveStandard");Pump(()=>Ui<TextBlock>(w,"ReviewMessage").Text.Contains("已儲存標準樣本"),"樣本儲存");
                Ui<Button>(w,"SaveStandard").BringIntoView();Render(w,"UI-standard-review");
                Page(w,3);Ui<Expander>(w,"StandardPanel").IsExpanded=true;w.UpdateLayout();
                var b=Ui<ComboBox>(w,"VersionB");
                Pump(()=>b.Items.Count==3,"版本選單");
                b.SelectedItem=b.Items.Cast<HistoryRow>().Single(r=>r.Id==reviewB);
                Press(w,"CompareStandard");var rows=Ui<ListBox>(w,"ComparisonRows");
                Pump(()=>rows.Items.Count==8,"八段比對紀錄");
                var filter=Ui<CheckBox>(w,"OnlyDifferences");filter.IsChecked=true;
                filter.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent,filter));
                Check(rows.Items.Count==4,"差異篩選");
                rows.SelectedIndex=1;
                var va=Ui<ImageViewer>(w,"ImageA");var vb=Ui<ImageViewer>(w,"ImageB");
                Func<ImageViewer,int> boxes=v=>((Canvas)v.FindName("Marks")).Children.OfType<System.Windows.Shapes.Rectangle>().Count(r=>r.Stroke==Brushes.Red || r.Stroke==Brushes.DeepSkyBlue);
                Pump(()=>boxes(va)==2 && boxes(vb)==2 && Ui<TextBlock>(w,"ResultB").Text.Contains("(12, 95)"),"接縫同幅雙視圖與人工框");
                Check(Ui<TextBlock>(w,"ResultA").Text.Contains("驗收 A") && Ui<TextBlock>(w,"ResultB").Text.Contains("驗收 B"),"兩版配方標示");
                va.BringIntoView();Render(w,"UI-standard-comparison");
                Press(w,"LoadStandard");Pump(()=>Ui<TextBlock>(w,"Notice").Text.Contains("已載入樣本"),"以標準樣本重新載入");
                Ui<TextBox>(w,"Overlap").Text="10";
                Pump(()=>!Ui<Button>(w,"ReplayTrigger").IsEnabled && Ui<TextBlock>(w,"NextReady").Text.Contains("標準樣本"),"樣本重疊變更應阻擋觸發");
                Ui<TextBox>(w,"Overlap").Text="20";Pump(()=>Ui<Button>(w,"ReplayTrigger").IsEnabled,"還原樣本分幅應就緒");
                Press(w,"ReplayTrigger");
                Pump(()=>w.Runtime.Current!=null && w.Runtime.Current.Closed && w.Runtime.Unsaved.Length==0,"由標準樣本觸發至封存");
                Check(store.Read(w.Runtime.Current.Id).Parent==reviewA,"樣本回放新盤來源");
                Page(w,2);
                Pump(()=>Ui<ListBox>(w,"ReviewList").Items.OfType<HumanMark>().Any(m=>m.Note=="OK 幅漏檢"),"重開歷史");
                Console.WriteLine("PASS WPF-REVIEW: edited original mark, drew global (12,320,5,6) on OK frame, saved standard, reopened review; picked A/B, filtered 8 to 4, verified both seam overlays, loaded same sample for replay."); 
            }finally{w.Close();}
        }
    }
}
