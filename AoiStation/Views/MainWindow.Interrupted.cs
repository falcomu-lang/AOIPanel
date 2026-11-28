using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AoiStation
{
    public partial class MainWindow
    {
        void SetInterrupted(List<InterruptedRow> rows)
        {
            var old=InterruptedList.SelectedItem as InterruptedRow;
            InterruptedList.ItemsSource=rows;
            InterruptedList.SelectedItem=rows.FirstOrDefault(r=>r.Id==old?.Id)??rows.FirstOrDefault();
            RecoveryPanel.Visibility=rows.Count==0?Visibility.Collapsed:Visibility.Visible;
        }
        async void RecoveryChanged(object sender,SelectionChangedEventArgs e)
        {
            if(RecoveryDetail==null)return;
            var row=InterruptedList.SelectedItem as InterruptedRow;
            ExportRecovery.IsEnabled=PublishRecovery.IsEnabled=false;
            RecoveryDetail.Text=row==null?"":"正在核對各相機的有效行與 TIFF…";
            if(row==null)return;
            await ShowRecovery(row,false);
        }
        async Task ShowRecovery(InterruptedRow row,bool export)
        {
            ExportRecovery.IsEnabled=PublishRecovery.IsEnabled=false;
            try
            {
                var report=await Task.Run(()=>Runtime.Store.Recover(row.Id,export));
                if(InterruptedList.SelectedItem!=row)return;
                RecoveryDetail.Text=report.Describe()+(export?"\n已輸出至 "+report.ExportPath:"");
                ExportRecovery.IsEnabled=report.Cameras.Any(c=>c.Valid.Count>0);
                PublishRecovery.IsEnabled=report.Ready;
            }
            catch(Exception ex){if(InterruptedList.SelectedItem==row)RecoveryDetail.Text=ex.GetBaseException().Message;}
        }
        async void ExportRecovered(object sender,RoutedEventArgs e)
        {
            if(InterruptedList.SelectedItem is InterruptedRow row)await ShowRecovery(row,true);
        }
        async void PublishRecovered(object sender,RoutedEventArgs e)
        {
            if(!(InterruptedList.SelectedItem is InterruptedRow row))return;
            PublishRecovery.IsEnabled=ExportRecovery.IsEnabled=false;
            try
            {
                await Task.Run(()=>Runtime.Store.FinishRecovered(row.Id));
                Notice.Text="已完成原盤封存　"+row.Id;Query.Text=row.Id;Search(null,null);
            }
            catch(Exception ex){RecoveryDetail.Text=ex.GetBaseException().Message;}
        }
    }
}
