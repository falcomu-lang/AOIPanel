using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace AoiStation
{
    public partial class CameraPlanEditor : UserControl
    {
        readonly Dictionary<string,TextBox> paths = new Dictionary<string,TextBox>();
        int camera;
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
            ColumnCount.Text=p.Columns.ToString();RowCount.Text=p.Rows.ToString();ProductCount.Text=p.ExpectedProducts.ToString();
            FixedEmpty.Text=p.FixedEmptySlots==null?"":string.Join(",",p.FixedEmptySlots);
            paths["頭"].Text=p.Head;paths["中"].Text=p.Middle;paths["尾"].Text=p.Tail;paths["全幅"].Text=p.Full;
            InspectionMode.SelectedIndex=p.Mode=="全幅"?2:p.Mode=="頭尾"?0:1;
        }
        void ChangeMode(object sender,SelectionChangedEventArgs e)
        {
            foreach (var field in paths)
            {
                bool full=InspectionMode.SelectedIndex==2;
                bool visible=field.Key=="全幅"?full:!full && (field.Key!="中" || InspectionMode.SelectedIndex==1);
                ((DockPanel)field.Value.Parent).Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            }
        }
        public CameraPlan ReadPlan()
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
            return new CameraPlan { FixedEmptySlots=fixedEmpty, Camera=camera,Enabled=enabled,Rows=rows,Columns=columns,ExpectedProducts=expected,
                Mode=((ComboBoxItem)InspectionMode.SelectedItem).Content.ToString(),
                Head=PathValue("頭"),Middle=PathValue("中"),Tail=PathValue("尾"),Full=PathValue("全幅") };
        }
        string PathValue(string key)
        {
            var path=paths[key].Text.Trim();
            return path.Length==0?null:Path.GetFullPath(path);
        }
    }
}
