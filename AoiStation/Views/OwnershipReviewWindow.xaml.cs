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
    public partial class OwnershipReviewWindow : Window
    {
        readonly Station station;
        readonly Tray tray;
        Dictionary<string,HumanMark> latest;
        bool previewReady,saving;
        int generation;
        internal bool SavedChanges {get;private set;}
        internal OwnershipReviewWindow(Station station,Tray tray)
        {
            this.station=station;this.tray=tray;
            InitializeComponent();
            Title="歸屬待複核 · "+tray.Id;
            Reviewer.Text=Environment.UserName;
            Observations.ItemsSource=tray.Cameras.SelectMany(c=>c.Unassigned).ToArray();
            Loaded+=LoadReview;
            Closing+=(s,e)=>{if(saving)e.Cancel=true;};
        }
        UnassignedObservation Selected => Observations.SelectedItem as UnassignedObservation;
        int Index(UnassignedObservation obs)=>tray.Cameras.Single(c=>c.Id==obs.Camera).Unassigned.IndexOf(obs);

        async void LoadReview(object sender,RoutedEventArgs e)
        {
            Observations.SelectedIndex=0;
            try
            {
                // Live previews can open before the archive publishes the immutable manifest.
                while(!File.Exists(station.Store.FileFor(tray.Id,"tray.json")))
                {
                    Message.Text="原圖可先查看，本盤封存完成後可儲存人工結論。";
                    await Task.Delay(500);
                    if(!IsVisible)return;
                }
                var log=await Task.Run(()=>station.Store.Reviews(tray.Id));
                if(!IsVisible)return;
                latest=log.Latest().ToDictionary(m=>m.Key);
                ShowConclusion();
                if(previewReady)Message.Text="";
            }
            catch(Exception ex){Message.Text=ex.GetBaseException().Message;}
        }
        async void PickObservation(object sender,SelectionChangedEventArgs e)
        {
            var obs=Selected;
            if(obs==null)return;
            int current=++generation;
            previewReady=false;
            Picture.Set(null,null);
            var box=obs.Bounds;
            Origin.Text="觀測 "+(Index(obs)+1)+"　"+obs+"　"+obs.Reason+"\n"+obs.Source.Describe();
            TargetSlot.ItemsSource=tray.Slots.Where(s=>s.Camera==obs.Camera).OrderBy(s=>s.Row).ThenBy(s=>s.Column).ToArray();
            ShowConclusion();
            if(latest!=null)Message.Text="";
            try
            {
                int left=Math.Max(0,box.X-64),top=Math.Max(0,box.Y-64);
                int width=tray.Cameras.Single(c=>c.Id==obs.Camera).Width;
                var area=new Box{X=left,Y=top,W=(int)Math.Min(width,(long)box.Right+64)-left,
                    H=(int)Math.Min(tray.Config.TotalLines,(long)box.End+64)-top};
                var pixels=await Task.Run(()=>station.ReviewPixels(tray.Id,obs.Camera,area));
                if(!IsVisible || current!=generation)return;
                Picture.Set(pixels,new[]{new Mark{Box=box.Shift(-left,-top),Color=Brushes.Red,Dashed=true}});
                previewReady=true;EnableEdit();
            }
            catch(Exception ex){if(current==generation)Message.Text=ex.GetBaseException().Message;}
        }
        void ShowConclusion()
        {
            var obs=Selected;
            if(obs==null)return;
            HumanMark mark=null;
            latest?.TryGetValue(Archive.OwnershipKey(obs.Camera,Index(obs)),out mark);
            Decision.SelectedIndex=mark==null?-1:mark.AssignedRow.HasValue?0:1;
            TargetSlot.SelectedItem=mark?.AssignedRow==null?null:TargetSlot.Items.Cast<Slot>()
                .FirstOrDefault(s=>s.Row==mark.AssignedRow && s.Column==mark.AssignedColumn);
            Note.Text=mark?.Note??"";
            SavedConclusion.Text=mark!=null?mark.Conclusion+"　複核人員 "+mark.Reviewer+"　"+mark.At+"\n備註　"+mark.Note:
                latest==null?"":"尚無人工結論";
            EnableEdit();
        }
        void EditChanged(object sender,RoutedEventArgs e)
        {
            if(sender==Decision && Decision.SelectedIndex!=0 && TargetSlot!=null)TargetSlot.SelectedItem=null;
            EnableEdit();
        }
        void EnableEdit()
        {
            if(SaveConclusion==null)return;
            bool editable=latest!=null && previewReady && !saving;
            Decision.IsEnabled=Reviewer.IsEnabled=Note.IsEnabled=editable;
            TargetSlot.IsEnabled=editable && Decision.SelectedIndex==0;
            SaveConclusion.IsEnabled=editable && !string.IsNullOrWhiteSpace(Reviewer.Text) &&
                (Decision.SelectedIndex==1 || (Decision.SelectedIndex==0 && TargetSlot.SelectedItem!=null));
        }
        async void SaveClick(object sender,RoutedEventArgs e)
        {
            if(!SaveConclusion.IsEnabled)return;
            var obs=Selected;
            int index=Index(obs);
            var slot=Decision.SelectedIndex==0?TargetSlot.SelectedItem as Slot:null;
            string person=Reviewer.Text,note=Note.Text;
            saving=true;Observations.IsEnabled=false;EnableEdit();
            try
            {
                var mark=await Task.Run(()=>station.Store.SaveOwnership(tray.Id,index,obs,slot,person,note));
                latest[mark.Key]=mark;SavedChanges=true;ShowConclusion();Message.Text="人工結論已儲存";
            }
            catch(Exception ex){Message.Text=ex.GetBaseException().Message;}
            finally{saving=false;Observations.IsEnabled=true;EnableEdit();}
        }
    }
}
