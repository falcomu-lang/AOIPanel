using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AoiStation
{
    public partial class CameraPlanEditor : UserControl
    {
        readonly Dictionary<string,TextBox> paths = new Dictionary<string,TextBox>();
        int camera;
        GridCalibration grid;
        public Func<string,bool,string[]> ChooseFiles;

        public CameraPlanEditor()
        {
            InitializeComponent();
            foreach (string part in new[] { "頭", "中", "尾", "全幅" })
            {
                var row = new DockPanel();
                var button = new Button { Content = part + "段參數…", MinWidth = 92 };
                var path = new TextBox { VerticalContentAlignment = VerticalAlignment.Center };
                button.Click += (s,e) => {
                    var selected = ChooseFiles("參數檔|*.json|所有檔案|*.*",false);
                    if (selected != null) path.Text = selected[0];
                };
                paths.Add(part,path);
                row.Children.Add(button);row.Children.Add(path);Files.Children.Add(row);
            }
        }
        public void ShowPlan(CameraPlan p)
        {
            camera=p.Camera;EnabledCamera.Content="CAM "+camera;EnabledCamera.IsChecked=p.Enabled;
            SetGrid(p.Grid);
            SeamLines.Text=p.SeamReviewLines.ToString();
            OffsetLimit.Text=p.RegistrationMargin.ToString();
            ColumnCount.Text=p.Columns.ToString();RowCount.Text=p.Rows.ToString();ProductCount.Text=p.ExpectedProducts.ToString();
            FixedEmpty.Text=p.FixedEmptySlots==null?"":string.Join(",",p.FixedEmptySlots);
            paths["頭"].Text=p.Head;paths["中"].Text=p.Middle;paths["尾"].Text=p.Tail;paths["全幅"].Text=p.Full;
            InspectionMode.SelectedIndex=p.Mode=="全幅"?2:p.Mode=="頭尾"?0:1;
        }
        void ChangeMode(object sender,SelectionChangedEventArgs e)
        {
            SeamOptions.Visibility=InspectionMode.SelectedIndex==2?Visibility.Collapsed:Visibility.Visible;
            foreach (var field in paths)
            {
                bool full=InspectionMode.SelectedIndex==2;
                bool visible=field.Key=="全幅"?full:!full && (field.Key!="中" || InspectionMode.SelectedIndex==1);
                ((DockPanel)field.Value.Parent).Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            }
        }
        public CameraPlan ReadPlan(string folder=null)
        {
            bool enabled=EnabledCamera.IsChecked==true;
            int rows,columns,expected;
            bool valid=int.TryParse(RowCount.Text,out rows);
            valid=int.TryParse(ColumnCount.Text,out columns) && valid;
            valid=int.TryParse(ProductCount.Text,out expected) && valid;
            if(enabled && !valid) throw new InvalidDataException("CAM "+camera+" 排列與預計片數須為整數");
            int[] fixedEmpty=null;
            if(!string.IsNullOrWhiteSpace(FixedEmpty.Text))
            {
                var tokens=FixedEmpty.Text.Split(new[]{',','，'});
                if(tokens.Any(token=>!int.TryParse(token.Trim(),out _)))throw new InvalidDataException("CAM "+camera+" 固定空位請輸入整數編號");
                fixedEmpty=tokens.Select(int.Parse).OrderBy(n=>n).ToArray();
            }
            int seamLines=0;
            if(InspectionMode.SelectedIndex!=2 && !int.TryParse(SeamLines.Text,out seamLines) && enabled)
                throw new InvalidDataException("CAM "+camera+" 跨幅補判範圍須為整數行數");
            if(!int.TryParse(OffsetLimit.Text,out var margin) && enabled)throw new InvalidDataException("CAM "+camera+" 定位容差須為非負整數");
            return new CameraPlan { RegistrationMargin=margin,SeamReviewLines=seamLines, Grid=grid, FixedEmptySlots=fixedEmpty, Camera=camera,Enabled=enabled,Rows=rows,Columns=columns,ExpectedProducts=expected,
                Mode=((ComboBoxItem)InspectionMode.SelectedItem).Content.ToString(),
                Head=PathValue("頭",folder),Middle=PathValue("中",folder),Tail=PathValue("尾",folder),Full=PathValue("全幅",folder) };
        }
        void SetGrid(GridCalibration value)
        {
            grid=value;ClearGrid.IsEnabled=value!=null;
            GridInfo.Text=value==null?"依原圖均分":string.Format("已校正 {0} × {1} px，{2} 列 × {3} 行",value.Width,value.Height,value.Columns,value.Rows);
        }
        void ClearGridClick(object sender,RoutedEventArgs e){SetGrid(null);}
        async void CalibrateClick(object sender,RoutedEventArgs e)
        {
            try
            {
                int cols,rows;
                if(!int.TryParse(ColumnCount.Text,out cols) || !int.TryParse(RowCount.Text,out rows) ||
                    cols<1 || rows<1 || (long)cols*rows>20000)throw new InvalidDataException("請先設定有效行列數");
                var selected=ChooseFiles("滿盤原圖|*.tif;*.tiff;*.png;*.bmp|所有檔案|*.*",false);
                if(selected==null)return;
                int named=ReplayInput.NamedCamera(selected[0]);
                if(named!=0 && named!=camera)throw new InvalidDataException("請選 CAM "+camera+" 的滿盤原圖");
                CalibrateGrid.IsEnabled=false;
                var image=await Task.Run(()=>Raster.Load(selected[0]));
                if(!IsLoaded)return;
                var dialog=new GridCalibrationWindow(camera,cols,rows,image,grid){Owner=Window.GetWindow(this)};
                if(dialog.ShowDialog()==true)SetGrid(dialog.Result);
            }
            catch(Exception ex){GridInfo.Text="格線校正失敗　"+ex.GetBaseException().Message;}
            finally{CalibrateGrid.IsEnabled=true;}
        }
        string PathValue(string key,string folder)
        {
            var path=paths[key].Text.Trim();
            return path.Length==0?null:Path.GetFullPath(Path.Combine(folder??Environment.CurrentDirectory,path));
        }
    }
}
