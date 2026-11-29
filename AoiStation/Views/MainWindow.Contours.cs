using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AoiStation
{
    public partial class MainWindow
    {
        List<Mark> historyOverviewMarks=new List<Mark>();
        readonly List<Mark> selectedRawContours=new List<Mark>(),selectedSeamContours=new List<Mark>();
        CropItem contourItem;

        void SelectHistoryContours(CropItem item)
        {
            selectedRawContours.Clear();selectedSeamContours.Clear();
            contourItem=item?.Slot==null?null:item;
            SelectedContourPanel.Visibility=contourItem==null?Visibility.Collapsed:Visibility.Visible;
            var camera=contourItem==null?null:history.Cameras.Single(c=>c.Id==item.Slot.Camera);
            if(camera?.ContourSubmissions?.Count>0 && item.Defect.Sources?.Count>0)
            {
                var submissions=camera.ContourSubmissions.ToLookup(s=>s.JobKey);
                var neighbors=history.Slots.Where(slot=>slot.Camera==camera.Id).SelectMany(slot=>slot.Defects)
                    .SelectMany(d=>d.Sources??Enumerable.Empty<DefectSource>())
                    .Concat(camera.Unassigned.Select(o=>o.Source)).ToLookup(s=>s?.JobKey);
                foreach(var source in item.Defect.Sources)
                {
                    foreach(var submission in submissions[source.JobKey])
                        foreach(var path in DefectContours.Find(source,submission,neighbors[source.JobKey]))
                        {
                            var layer=source.IsSeamReview?selectedSeamContours:selectedRawContours;
                            layer.Add(new Mark{Contour=path,SendStart=source.SendStart,Dashed=source.IsSeamReview,
                                Color=source.IsSeamReview?Brushes.Coral:Brushes.DeepSkyBlue});
                        }
                }
            }
            SelectedContourMode.SelectedIndex=selectedRawContours.Count+selectedSeamContours.Count>0?3:-1;
            PaintContourMode();
        }

        static string Pair(double x,double y)=>string.Format(CultureInfo.InvariantCulture,"({0:0.###}, {1:0.###})",x,y);
        static string BodyPair(DefectSource s)=>s.Pose?.Valid==true && ProductPose.Finite(s.ProductU) && ProductPose.Finite(s.ProductV)
            ?Pair(s.ProductU.Value,s.ProductV.Value)+" 參考 px":"未知";
        IEnumerable<DefectSource> VisibleSources()
        {
            int mode=SelectedContourMode.SelectedIndex;
            return (contourItem?.Defect.Sources??Enumerable.Empty<DefectSource>())
                .Where(s=>mode==1?!s.IsSeamReview:mode==2?s.IsSeamReview:true).OrderBy(s=>s.IsSeamReview).ThenBy(s=>s.Frame);
        }
        void PaintContourMode()
        {
            if(HistoryImage==null)return;
            int mode=SelectedContourMode.SelectedIndex;
            bool comparing=contourItem!=null && mode>=0;
            HistoryOverlay.IsEnabled=ShowContours.IsEnabled=ShowGaps.IsEnabled=!comparing;
            var marks=historyOverviewMarks;
            if(comparing)
            {
                marks=new List<Mark>();
                if(mode==1 || mode==3)marks.AddRange(selectedRawContours);
                if(mode==2 || mode==3)marks.AddRange(selectedSeamContours);
            }
            HistoryImage.Set(historyBitmap,marks);
            if(contourItem==null)return;
            string prefix="CAM "+contourItem.Slot.Camera+"　第 "+contourItem.Slot.Column+" 列、第 "+contourItem.Slot.Row+" 行　"+
                contourItem.Defect.Kind+"　盤號 "+history.Id;
            var centers=VisibleSources().Select(s=>{
                var b=s.LocalBounds;
                return new{Label=s.IsSeamReview?"補判 第 "+s.Frame+"＋"+(s.Frame+1)+" 幅":"原幅 第 "+s.Frame+" 幅",
                    Coordinates="中心 TIFF "+Pair(b.X+b.W/2.0,s.SendStart+b.Y+b.H/2.0)+" px　產品本體 "+BodyPair(s)};
            }).ToList();
            var bounds=contourItem.Defect.Bounds;
            string centerText=centers.Select(s=>s.Coordinates).Distinct().Count()==1?centers[0].Coordinates:
                string.Join("　／　",centers.Select(s=>s.Label+" "+s.Coordinates));
            ContourCoordinates.Text=prefix+"\n"+(centers.Count>0?centerText:
                "封存缺陷框中心 TIFF "+Pair(bounds.X+bounds.W/2.0,bounds.Y+bounds.H/2.0)+" px　此來源本體座標未知");
            ContourStatus.Text=(historyBitmap==null?"原 TIFF 尚未載入　":"")+
                (mode<0?"整盤疊圖":((ComboBoxItem)SelectedContourMode.SelectedItem).Content.ToString())+"　｜　封存紀錄　"+
                (selectedRawContours.Count==0?"原幅無可確認輪廓":"原幅藍實線 "+selectedRawContours.Count+" 條")+"　"+
                (selectedSeamContours.Count==0?"補判無可確認輪廓":"補判橘虛線 "+selectedSeamContours.Count+" 條");
            ShowContourPointer(null);
        }
        void ShowContourPointer(Point? position)
        {
            if(contourItem==null)return;
            if(!position.HasValue){PointerCoordinates.Text="移動游標可讀取 TIFF 與選定產品的本體座標";return;}
            var p=position.Value;
            var values=VisibleSources().Select(s=>{
                double u=0,v=0;
                bool known=s.Pose!=null && s.Pose.TryMap(p.X,p.Y-s.SendStart,out u,out v);
                return (s.IsSeamReview?"補判":"原幅")+" "+(known?Pair(u,v):"未知");
            }).Distinct();
            string body=string.Join("　",values);
            PointerCoordinates.Text="游標 TIFF "+Pair(p.X,p.Y)+" px　產品本體 "+(body.Length==0?"未知":body);
        }
        void ContourModeChanged(object sender,SelectionChangedEventArgs e)=>PaintContourMode();
        void ExitContourView(object sender,RoutedEventArgs e)=>DefectList.SelectedItem=null;
    }
}
