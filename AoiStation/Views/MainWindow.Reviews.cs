using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AoiStation
{
    public partial class MainWindow
    {
        ReviewLog humanLog;
        async void OpenSlotPixelsClick(object sender,RoutedEventArgs e)
        {
            var tray=selectedTray;var slot=selectedSlot;
            if(tray==null || slot==null)return;
            try
            {
                string detail=SlotText(tray,slot);
                var boxes=slot.Defects.SelectMany(d=>d.AmbiguousObservations==null?new[]{d.Bounds}:d.AmbiguousObservations.Select(o=>o.Bounds)).ToArray();
                var area=boxes.Aggregate(slot.Bounds,(a,b)=>a.Union(b));
                var pixels=await Task.Run(()=>Runtime.ReviewPixels(tray.Id,slot.Camera,area));
                if(!IsLoaded)return;
                var picture=new ImageViewer();
                var header=new TextBlock{Text=detail,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(8)};
                var panel=new DockPanel();DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);panel.Children.Add(picture);
                var dialog=new Window{Owner=this,Title="片位原圖 · CAM "+slot.Camera,Content=panel,
                    Width=760,Height=520,WindowStartupLocation=WindowStartupLocation.CenterOwner};
                picture.Set(pixels,boxes.Select(b=>new Mark{Box=b.Shift(-area.X,-area.Y),Color=Brushes.Red}).ToList());dialog.ShowDialog();
            }
            catch(Exception ex){Fail(ex);}
        }
        void ReviewUnassigned(Tray tray)
        {
            var dialog=new OwnershipReviewWindow(Runtime,tray){Owner=this};
            dialog.ShowDialog();
            if(history?.Id==tray.Id && dialog.SavedChanges){ReadHumanReview();DrawHistory();}
        }
        void LocateSlotClick(object sender,RoutedEventArgs e)
        {
            if(historySlot!=null && historyBitmap!=null)HistoryImage.Locate(historySlot.Bounds);
        }
        void ReviewPresenceClick(object sender,RoutedEventArgs e)
        {
            try
            {
                if(historySlot==null || historyBitmap==null)return;
                SaveHuman(new HumanMark{Key=Archive.PresenceKey(historySlot),Camera=historySlot.Camera,Bounds=historySlot.Bounds,
                    Source="第 "+historySlot.Column+" 列、第 "+historySlot.Row+" 行",Status=sender==MarkEmpty?"人工確認空位":"人工確認有片",Note=ReviewNote.Text.Trim()});
            }
            catch(Exception ex){ReviewMessage.Text=ex.Message;}
        }
        bool replayingStandard;
        void VerifySampleLayout(Layout layout,ReplayInput[] group)
        {
            if(!replayingStandard)return;
            var original=parent.Config;
            if(layout.FrameHeight!=original.FrameHeight || layout.Frames!=original.Frames || layout.Overlap!=original.Overlap ||
                !group.Select(i=>i.Settings.CameraId).OrderBy(i=>i).SequenceEqual(parent.Cameras.Select(c=>c.Id).OrderBy(i=>i)))
                throw new InvalidDataException("標準樣本回放須保留原相機、分幅及重疊設定");
        }
        void ResetReviewSelection()
        {
            if(ReviewList==null)return;
            HistoryImage.CancelBox();
            ReviewList.SelectedItem=null;DefectList.SelectedItem=null;ReviewNote.Clear();ReviewMessage.Text="";
        }
        void ReadHumanReview()
        {
            ResetReviewSelection();humanLog=null;SampleName.Clear();
            if(history==null)return;
            try
            {
                humanLog=Runtime.Store.Reviews(history.Id);
                if(File.Exists(Runtime.Store.FileFor(history.Id,"standard.json")))
                    SampleName.Text=Runtime.Store.LoadSample(history.Id).Name;
            }catch(Exception ex){Fail(ex);}
        }
        void RenderReviews(int camera,List<Mark> marks)
        {
            var selected=ReviewList.SelectedItem as HumanMark;
            var list=humanLog?.Latest().Where(m=>m.Camera==camera).ToList();
            ReviewList.ItemsSource=list;
            if(selected!=null && list!=null)ReviewList.SelectedItem=list.FirstOrDefault(m=>m.Key==selected.Key);
            if(list!=null)marks.AddRange(list.Where(m=>!m.IsOwnership).Select(m=>new Mark{Box=m.Bounds,Color=Brushes.DeepSkyBlue,Dashed=true}));
            DrawMiss.IsEnabled=DrawGood.IsEnabled=historyBitmap!=null && humanLog!=null;
            SaveStandard.IsEnabled=history!=null && history.Cameras.All(c=>c.Image!=null);
        }
        void ReviewSelected(object sender,SelectionChangedEventArgs e)
        {
            var m=ReviewList.SelectedItem as HumanMark;
            if(m==null)return;
            SetManualStatuses(m.Key.StartsWith("manual/",StringComparison.Ordinal));
            DefectList.SelectedItem=null;ReviewNote.Text=m.Note;HistoryImage.Locate(m.Bounds);
            ReviewStatus.SelectedItem=ReviewStatus.Items.Cast<ComboBoxItem>().FirstOrDefault(x=>(string)x.Content==m.Status);
            ReviewMessage.Text=m.Conclusion+"　"+m.Reviewer+"　"+m.At+(m.IsOwnership?"　可從盤卡的歸屬待複核紅框修改":"");
        }
        void SetManualStatuses(bool enabled)
        {
            foreach(var item in ReviewStatus.Items.Cast<ComboBoxItem>().Skip(3))item.IsEnabled=enabled;
        }
        void SaveHuman(HumanMark mark)
        {
            Runtime.Store.SaveMark(history.Id,mark);
            humanLog=Runtime.Store.Reviews(history.Id);DrawHistory();
            ReviewList.SelectedItem=ReviewList.Items.Cast<HumanMark>().Single(m=>m.Key==mark.Key);
        }
        void SaveReviewClick(object sender,RoutedEventArgs e)
        {
            try
            {
                var machine=DefectList.SelectedItem as CropItem;
                var old=ReviewList.SelectedItem as HumanMark;
                if(machine==null && old==null)throw new InvalidOperationException("請先選擇缺陷或人工標記");
                var status=(ReviewStatus.SelectedItem as ComboBoxItem)?.Content as string;
                if(machine!=null && status==null)throw new InvalidOperationException("請選擇複判狀態");
                SaveHuman(new HumanMark{Camera=history.Cameras[HistoryCamera.SelectedIndex].Id,Key=machine?.Key??old.Key,
                    Bounds=machine?.Defect.Bounds??old.Bounds,Source=machine?.Defect.Kind??old.Source,
                    Status=old!=null && old.Key.Contains("/presence/")?old.Status:status??old.Status,Note=ReviewNote.Text.Trim()});
            }catch(Exception ex){ReviewMessage.Text=ex.Message;}
        }
        void DrawMissClick(object sender,RoutedEventArgs e)=>DrawReview("漏檢");
        void DrawGoodClick(object sender,RoutedEventArgs e)=>DrawReview("確認良品");
        void DrawReview(string status)
        {
            try
            {
                var tray=history;int camera=tray.Cameras[HistoryCamera.SelectedIndex].Id;
                var note=ReviewNote.Text.Trim();ReviewMessage.Text="請在下方原圖按住滑鼠拖曳，放開即儲存「"+status+"」";
                HistoryImage.BeginBox(box=>{
                    try
                    {
                        if(history!=tray || history.Cameras[HistoryCamera.SelectedIndex].Id!=camera)return;
                        SaveHuman(new HumanMark{Camera=camera,Key="manual/"+Guid.NewGuid().ToString("N"),Bounds=box,
                            Source="人工框選",Status=status,Note=note});
                    }catch(Exception ex){ReviewMessage.Text=ex.Message;}
                });
            }catch(Exception ex){ReviewMessage.Text=ex.Message;}
        }
        async void MakeStandardClick(object sender,RoutedEventArgs e)
        {
            var t=history;var name=SampleName.Text;if(t==null)return;
            try
            {
                SaveStandard.IsEnabled=false;ReviewMessage.Text="核對各相機原圖像素中…";
                await Task.Run(()=>Runtime.Store.MakeSample(t.Id,name));
                if(t==history)ReviewMessage.Text="已儲存標準樣本，可至回放驗證選取";
            }catch(Exception ex){if(t==history)ReviewMessage.Text=ex.Message;}
            finally{if(history==t)SaveStandard.IsEnabled=t.Cameras.All(c=>c.Image!=null);}
        }
        List<ComparisonFrame> compared;
        int comparisonGeneration,pictureGeneration,catalogGeneration;
        readonly System.Threading.SemaphoreSlim comparisonIo=new System.Threading.SemaphoreSlim(1);
        Tray comparedA,comparedB,sampleTray;
        Raster standardCameraImage;
        int standardCamera;
        void VersionsChanged(object sender,SelectionChangedEventArgs e)
        {
            if(ComparisonRows==null)return;
            ClearAnswerView();
            comparisonGeneration++;pictureGeneration++;compared=null;standardCameraImage=null;comparedA=comparedB=sampleTray=null;
            ComparisonRows.ItemsSource=null;ClearComparedImages();
            ComparisonInfo.Text="選兩筆同樣本的執行紀錄即可比對。若需新增版本，先以此樣本回放，再於配方頁改選配方並觸發。";
        }
        void ClearComparedImages()
        {
            ImageA.Set(null,null);ImageB.Set(null,null);ResultA.Text=ResultB.Text=ComparisonHuman.Text="";
        }
        async void RefreshStandards(object sender,RoutedEventArgs e)
        {
            if(StandardList==null || Runtime==null)return;
            int n=++catalogGeneration;var previous=StandardList.SelectedItem as StandardSample;
            try
            {
                var warnings=new List<string>();var list=await Task.Run(()=>Runtime.Store.Samples(warnings.Add));
                if(n!=catalogGeneration)return;
                StandardList.ItemsSource=list;
                StandardList.SelectedItem=list.FirstOrDefault(k=>k.TrayId==previous?.TrayId)??list.FirstOrDefault();
                if(warnings.Count>0)ComparisonInfo.Text=string.Join("\n",warnings);
                else if(list.Count==0)ComparisonInfo.Text="請先在歷史查閱將一盤設為標準樣本。";
            }catch(Exception ex){if(n==catalogGeneration)ComparisonInfo.Text=ex.Message;}
        }
        async void StandardChanged(object sender,SelectionChangedEventArgs e)
        {
            var sample=StandardList.SelectedItem as StandardSample;
            VersionA.ItemsSource=VersionB.ItemsSource=null;VersionsChanged(null,null);
            if(sample==null)return;
            try
            {
                var rows=await Task.Run(()=>Runtime.Store.Rows("",null).Where(r=>r.Id==sample.TrayId || r.Parent==sample.TrayId).ToList());
                if(StandardList.SelectedItem!=sample)return;
                VersionA.ItemsSource=rows;VersionB.ItemsSource=rows.ToList();
                var baseline=rows.Single(r=>r.Id==sample.TrayId);
                var inspected=rows.Where(r=>r.HasFrames).ToList();
                var left=baseline.HasFrames || inspected.Count<2?baseline:inspected.Last();
                VersionA.SelectedItem=left;
                VersionB.SelectedItem=inspected.FirstOrDefault(r=>r!=left)??rows.FirstOrDefault(r=>r!=left);
            }catch(Exception ex){if(StandardList.SelectedItem==sample)ComparisonInfo.Text=ex.Message;}
        }
        async void ReplayStandard(object sender,RoutedEventArgs e)
        {
            var sample=StandardList.SelectedItem as StandardSample;
            if(sample==null || busy || hardwareBusy || hardware!=null)return;
            CaptureSource.SelectedIndex=0;
            await RunBusy(async ()=>{
                var tray=Runtime.Store.Read(sample.TrayId);
                var group=await Task.Run(()=>{
                    var values=ReplayInput.History(Runtime.Store,tray);
                    foreach(var item in values)
                        if(Archive.PixelHash(item.Image)!=sample.Pixels[item.Settings.CameraId.ToString()])
                            throw new InvalidDataException("原圖與標準樣本像素不符");
                    return values;
                });
                BindInputs(group,tray);replayingStandard=true;nextValidationKey=null;Notice.Text=masterSwitchError??"已載入樣本，可改選新版配方後觸發；存盤完成後重新整理版本";
            },loadingImages:true);
        }
        async void CompareStandardClick(object sender,RoutedEventArgs e)
        {
            VersionsChanged(null,null);int n=comparisonGeneration;
            var sample=StandardList.SelectedItem as StandardSample;var a=VersionA.SelectedItem as HistoryRow;var b=VersionB.SelectedItem as HistoryRow;
            if(sample==null || a==null || b==null){ComparisonInfo.Text="請選擇標準樣本及 A、B 兩筆紀錄";return;}
            try
            {
                ComparisonInfo.Text="核對各相機原圖、分幅及重疊行中…";
                await comparisonIo.WaitAsync();
                try
                {
                    if(comparisonGeneration!=n)return;
                    var result=await Task.Run(()=>new{Rows=Runtime.Store.CompareRuns(sample.TrayId,a.Id,b.Id),
                        A=Runtime.Store.Read(a.Id),B=Runtime.Store.Read(b.Id),Source=Runtime.Store.Read(sample.TrayId)});
                    if(comparisonGeneration!=n)return;
                    compared=result.Rows;comparedA=result.A;comparedB=result.B;sampleTray=result.Source;
                }finally{comparisonIo.Release();}
                var list=compared;
                ComparisonInfo.Text="共 "+list.Count+" 段，"+list.Count(r=>r.Different)+" 段有差異，"+list.Count(r=>!r.Gap && (r.A==null || r.B==null))+" 段缺少單方或雙方逐幅判定。紅框為各版機判，藍框為樣本人工複判。";
                FilterComparison(null,null);
            }catch(Exception ex){if(n==comparisonGeneration)ComparisonInfo.Text=ex.Message;}
        }
        void FilterComparison(object sender,RoutedEventArgs e)
        {
            ComparisonRows.ItemsSource=compared?.Where(r=>OnlyDifferences.IsChecked!=true || r.Different).ToList();
            ComparisonRows.SelectedIndex=ComparisonRows.Items.Count>0?0:-1;
        }
        async void ComparisonSelected(object sender,SelectionChangedEventArgs e)
        {
            int n=++pictureGeneration;ClearComparedImages();
            var row=ComparisonRows.SelectedItem as ComparisonFrame;var sample=StandardList.SelectedItem as StandardSample;
            if(row==null || sample==null)return;
            try
            {
                var a=comparedA;var b=comparedB;
                ResultA.Text=VersionTitle("A",a,row.Camera)+ComparisonFrame.Description(row.A,row.AStatus);
                ResultB.Text=VersionTitle("B",b,row.Camera)+ComparisonFrame.Description(row.B,row.BStatus);
                ComparisonHuman.Text=string.Join("\n",row.Human.Select(m=>m.ToString()));
                if(row.Gap)return;
                var image=standardCamera==row.Camera?standardCameraImage:null;
                if(image==null)
                {
                    await comparisonIo.WaitAsync();
                    try
                    {
                        if(n!=pictureGeneration)return;
                        var t=sampleTray;int gen=comparisonGeneration;
                        image=standardCamera==row.Camera?standardCameraImage:null;
                        if(image==null)image=await Task.Run(()=>Runtime.Store.SampleImage(sample,t,t.Cameras.Single(c=>c.Id==row.Camera)));
                        if(gen==comparisonGeneration){standardCameraImage=image;standardCamera=row.Camera;}
                    }finally{comparisonIo.Release();}
                }
                if(n!=pictureGeneration)return;
                var pixels=image.Slice(row.Start,row.Height);
                ImageA.Set(pixels,ComparisonMarks(row,row.A,pixels.Width));ImageB.Set(pixels,ComparisonMarks(row,row.B,pixels.Width));
            }catch(Exception ex){if(n==pictureGeneration)ComparisonInfo.Text=ex.Message;}
        }
        static string VersionTitle(string label,Tray t,int cam)
        {
            var r=t.Cameras.Single(c=>c.Id==cam).Recipe;
            return label+"　"+r.Name+"　"+r.Version+"　"+r.Hash.Substring(0,12)+"　"+t.Detector+"\n";
        }
        static List<Mark> ComparisonMarks(ComparisonFrame row,FrameInspection f,int width)
        {
            var marks=new List<Mark>();
            if(row.Raw>row.Start)marks.Add(new Mark{Box=new Box{W=width,H=row.Raw-row.Start},Color=Brushes.Teal,Band=true});
            if(f!=null)marks.AddRange(f.Outcome.Defects.Select(d=>new Mark{Box=d.Bounds,Color=Brushes.Red}));
            marks.AddRange(row.Human.Select(m=>new Mark{Box=m.Bounds.Shift(0,-row.Start),Color=Brushes.DeepSkyBlue,Dashed=true}));
            return marks;
        }
    }
}
