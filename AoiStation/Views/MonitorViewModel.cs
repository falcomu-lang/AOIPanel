using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace AoiStation
{
    public abstract class ObservableState : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Set(ref string field,string value,[CallerMemberName] string name=null)
        {
            if(field==value)return;
            field=value;PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(name));
        }
    }
    public class CameraStatusCard : ObservableState
    {
        string label,count,recipe;
        public string Label {get{return label;}set{Set(ref label,value);}}
        public string Count {get{return count;}set{Set(ref count,value);}}
        public string Recipe {get{return recipe;}set{Set(ref recipe,value);}}
    }
    public class MonitorViewModel : ObservableState
    {
        class ActionCommand : ICommand
        {
            readonly Action action;
            public ActionCommand(Action action){this.action=action;}
            public bool CanExecute(object p){return true;}
            public void Execute(object p){action();}
            public event EventHandler CanExecuteChanged {add{} remove{}}
        }
        public ObservableCollection<CameraStatusCard> Cameras {get;}=new ObservableCollection<CameraStatusCard>();
        public ICommand ToggleReceiving {get;}
        public ICommand RetryWrites {get;}
        string backlog,source;
        public string Backlog {get{return backlog;}private set{Set(ref backlog,value);}}
        public string Source {get{return source;}private set{Set(ref source,value);}}
        public MonitorViewModel(Station station,Action refresh)
        {
            ToggleReceiving=new ActionCommand(async ()=>{
                bool next=!station.Accepting;
                await System.Threading.Tasks.Task.Run(()=>station.SetAccepting(next));
                refresh();
            });
            RetryWrites=new ActionCommand(()=>{foreach(var id in station.Unsaved)station.Retry(id);refresh();});
        }
        public void Update(Tray tray,ReplayInput[] next,QueueStatus q)
        {
            Source=q.Source+"\n"+string.Join("\n",q.Cameras.Select(c=>string.Format("CAM {0}　運算 {1}　排隊 {2}　最久排隊 {3:F1} 秒",c.Camera,c.Running,c.Queued,c.WaitSeconds)));
            Backlog=string.Format("未完成 {0} 幅　運算 {1}/{2}　排隊 {3}　最久排隊 {4:F1} 秒　待存圖 {5} 盤　{6}",
                q.Jobs,q.Running,q.Limit,q.Queued,q.QueueSeconds,q.Saves,q.Warning);
            if(q.TimedOutRunning>0)Backlog+="　逾時仍佔用 "+q.TimedOutRunning+" 幅";
            if(q.Warning!="")Backlog+="　"+q.Source;
            int n=tray?.Cameras.Count??next.Length;
            while(Cameras.Count<n)Cameras.Add(new CameraStatusCard());
            while(Cameras.Count>n)Cameras.RemoveAt(Cameras.Count-1);
            for(int i=0;i<n;i++)
            {
                var card=Cameras[i];string prefix="CAM "+(tray?.Cameras[i].Id??next[i].Settings.CameraId).ToString("00")+"　·　";
                if(tray==null)
                {
                    card.Label=prefix+"待機";card.Count=next[i].Image.Width+" × "+next[i].Image.Height;
                    card.Recipe=next[i].Settings.Archived?.Name??System.IO.Path.GetFileName(next[i].Settings.RecipePath);
                }
                else
                {
                    var c=tray.Cameras[i];
                    card.Label=prefix+(c.CompleteFrames==tray.Config.Frames?"取像完成":tray.Closed?"取像不完整":"取像中");
                    card.Count=c.CompleteFrames+" / "+tray.Config.Frames+" 幅";card.Recipe=c.Recipe.Name+"　"+c.Recipe.Version+"\n"+ProductCounts.For(tray,c.Id).Description();
                }
                int camera=tray?.Cameras[i].Id??next[i].Settings.CameraId;
                var load=q.Cameras.FirstOrDefault(c=>c.Camera==camera);
                if(load!=null)
                    card.Label+=string.Format("　運算 {0}/{1}　排隊 {2}　最久 {3:F1} 秒",load.Running,q.CameraLimit,load.Queued,load.WaitSeconds);
            }
        }
    }
}
