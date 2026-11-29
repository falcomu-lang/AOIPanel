using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AoiStation
{
    public partial class MainWindow
    {
        int answerGeneration,answerImageGeneration;
        Raster answerPixels;
        int answerCamera;
        string[] areaLines;
        void AreaExpanded(object sender,RoutedEventArgs e)=>ShowAreaRows();
        void ShowAreaRows()
        {
            var cam=history?.Cameras.FirstOrDefault(c=>c.Id==historySlot?.Camera);
            string previous=AreaFrames.SelectedItem as string;
            areaLines=InspectionCoverage.Detail(cam,historySlot).ToArray();
            var frames=new[]{"全部"}.Concat(areaLines.Where(s=>s.Contains("　")).Select(s=>s.Split('　')[0]).Distinct()).ToArray();
            AreaFrames.ItemsSource=frames;AreaFrames.SelectedItem=frames.Contains(previous)?previous:"全部";
            FilterAreaRows(null,null);
        }
        void FilterAreaRows(object sender,SelectionChangedEventArgs e)
        {
            string frame=AreaFrames.SelectedItem as string;
            AreaRows.ItemsSource=frame==null || frame=="全部"?areaLines:areaLines.Where(line=>line.StartsWith(frame+"　",StringComparison.Ordinal)).ToArray();
        }
        void ClearAnswerView()
        {
            answerGeneration++;answerImageGeneration++;
            if(AnswerPanel==null)return;
            AnswerPanel.Visibility=Visibility.Collapsed;AnswerSlots.ItemsSource=null;AnswerFindings.ItemsSource=null;
            AnswerImage.Set(null,null);answerPixels=null;AnswerStatus.Text="";
        }
        void ImportSlotAnswersClick(object sender,RoutedEventArgs e)
        {
            var sample=StandardList.SelectedItem as StandardSample;
            if(sample==null){AnswerStatus.Text="請先選擇標準樣本";return;}
            var files=ChooseFiles("逐片答案 JSON|*.json",false);
            if(files==null || files.Length==0)return;
            ClearAnswerView();
            try{Runtime.Store.ImportAnswers(sample.TrayId,files[0]);AnswerStatus.Text="已儲存逐片答案，請選擇版本 A 並核對";}
            catch(Exception ex){AnswerStatus.Text=ex.Message;}
        }
        async void CompareSlotsClick(object sender,RoutedEventArgs e)
        {
            ClearAnswerView();int gen=answerGeneration;
            var sample=StandardList.SelectedItem as StandardSample;var version=VersionA.SelectedItem as HistoryRow;
            if(sample==null || version==null){AnswerStatus.Text="請選擇標準樣本及版本 A";return;}
            try
            {
                AnswerStatus.Text="正在核對原圖及逐片答案…";
                await comparisonIo.WaitAsync();
                try
                {
                    if(gen!=answerGeneration)return;
                    var result=await Task.Run(()=>Runtime.Store.CompareSlotAnswers(sample.TrayId,version.Id));
                    if(gen!=answerGeneration)return;
                    AnswerPanel.Visibility=Visibility.Visible;AnswerSlots.ItemsSource=result;AnswerSlots.SelectedIndex=0;
                    AnswerStatus.Text="已核對 "+result.Count+" 枚有答案的片位";
                }
                finally{comparisonIo.Release();}
            }catch(Exception ex){if(gen==answerGeneration)AnswerStatus.Text=ex.Message;}
        }
        async void AnswerSlotChanged(object sender,SelectionChangedEventArgs e)
        {
            int gen=++answerImageGeneration;
            var row=AnswerSlots.SelectedItem as ComparedSlot;var sample=StandardList.SelectedItem as StandardSample;
            AnswerImage.Set(null,null);AnswerFindings.ItemsSource=row?.Findings;
            if(row==null || sample==null)return;
            try
            {
                int cam=row.Actual.Camera;
                if(answerPixels==null || answerCamera!=cam)
                {
                    await comparisonIo.WaitAsync();
                    try
                    {
                        if(gen!=answerImageGeneration)return;
                        var pixels=await Task.Run(()=>{
                            var t=Runtime.Store.Read(sample.TrayId);
                            return Runtime.Store.SampleImage(sample,t,t.Cameras.Single(c=>c.Id==cam));
                        });
                        if(gen!=answerImageGeneration)return;
                        answerPixels=pixels;answerCamera=cam;
                    }
                    finally{comparisonIo.Release();}
                }
                var marks=row.Findings.Select(f=>new Mark{Box=f.Bounds,Dashed=f.Status=="漏檢",Color=
                    f.Status=="相符"?Brushes.LimeGreen:f.Status=="漏檢"?Brushes.Orange:f.Status=="多檢"?Brushes.OrangeRed:Brushes.MediumOrchid}).ToList();
                AnswerImage.Set(answerPixels,marks);
                var first=row.Findings.FirstOrDefault(f=>f.Status!="相符")??row.Findings.FirstOrDefault();
                AnswerFindings.SelectedItem=first;AnswerImage.Locate(first?.Bounds??row.Actual.Bounds);
            }catch(Exception ex){if(gen==answerImageGeneration)AnswerStatus.Text=ex.Message;}
        }
        void AnswerFindingChanged(object sender,SelectionChangedEventArgs e)
        {
            if(AnswerFindings.SelectedItem is AnswerFinding finding)AnswerImage.Locate(finding.Bounds);
        }
    }
}
