using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace AoiStation
{
    public partial class GridCalibrationWindow : Window
    {
        readonly Raster image;
        readonly GridCalibration draft;
        public GridCalibration Result { get; private set; }

        public GridCalibrationWindow(int camera, int columns, int rows, Raster reference, GridCalibration existing)
        {
            InitializeComponent();
            image = reference;
            Title = "CAM " + camera + " 格線校正";
            Instruction.Text = "橫向 " + columns + " 列，縱向 " + rows + " 行。在正常滿盤原圖框出第一格與最後一格的產品檢視範圍，確認每一框都對準產品。";
            draft = new GridCalibration { Width=image.Width, Height=image.Height, Columns=columns, Rows=rows };
            if (existing != null && existing.Width == image.Width && existing.Height == image.Height &&
                existing.Columns == columns && existing.Rows == rows) draft = Json.Copy(existing);
            RefreshGrid();
        }

        void FirstClick(object sender, RoutedEventArgs e) { Pick(true); }
        void LastClick(object sender, RoutedEventArgs e) { Pick(false); }
        void Pick(bool first)
        {
            Picture.CancelBox();
            AcceptGrid.IsEnabled = false;
            GridMessage.Text = first ? "請在原圖拖曳框選左上第一格" : "請在原圖拖曳框選右下最後一格";
            Picture.BeginBox(box => {
                if (first) draft.First = box;
                else draft.Last = box;
                RefreshGrid();
            });
        }
        void RefreshGrid()
        {
            bool single = draft.Columns == 1 && draft.Rows == 1;
            if (single) draft.Last = draft.First;
            PickLast.IsEnabled = !single && draft.First != null;
            var marks = new List<Mark>();
            AcceptGrid.IsEnabled = false;
            if (draft.First != null && draft.Last != null)
            {
                if (draft.Columns == 1) { draft.Last.X=draft.First.X; draft.Last.W=draft.First.W; }
                if (draft.Rows == 1) { draft.Last.Y=draft.First.Y; draft.Last.H=draft.First.H; }
                try
                {
                    draft.Validate(draft.Columns,draft.Rows);
                    for (int row=0; row<draft.Rows; row++)
                        for (int col=0; col<draft.Columns; col++)
                            marks.Add(new Mark { Box=draft.Cell(col,row), Color=Brushes.Cyan });
                    GridMessage.Text = "請核對 " + marks.Count + " 個格框，必要時可重新框選。";
                    AcceptGrid.IsEnabled = true;
                }
                catch (InvalidDataException ex) { GridMessage.Text = ex.Message; }
            }
            else GridMessage.Text = draft.First == null ? "請先框選第一格" : "請接著框選最後一格";
            if (draft.First != null) marks.Add(new Mark { Box=draft.First, Color=Brushes.Gold });
            if (draft.Last != null) marks.Add(new Mark { Box=draft.Last, Color=Brushes.Lime });
            Picture.Set(image,marks);
        }
        void AcceptClick(object sender, RoutedEventArgs e) { Result=draft; DialogResult=true; }
    }
}
