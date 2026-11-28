using System.IO;

namespace AoiStation
{
    // Native, zero-based pixels. Both boxes use exclusive right and bottom edges.
    public sealed class GridCalibration
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public int Columns { get; set; }
        public int Rows { get; set; }
        public Box First { get; set; }
        public Box Last { get; set; }

        static int Edge(int first, int last, int index, int count)
        {
            return count == 1 ? first : first + (int)((long)(last - first) * index / (count - 1));
        }

        public Box Cell(int column, int row)
        {
            int x = Edge(First.X, Last.X, column, Columns);
            int y = Edge(First.Y, Last.Y, row, Rows);
            return new Box { X=x, Y=y, W=Edge(First.Right, Last.Right, column, Columns)-x,
                H=Edge(First.End, Last.End, row, Rows)-y };
        }

        internal void Validate(int columns, int rows)
        {
            if (Columns != columns || Rows != rows || columns < 1 || rows < 1 ||
                (long)columns * rows > 20000 || First == null || Last == null ||
                !First.Inside(Width, Height) || !Last.Inside(Width, Height))
                throw new InvalidDataException("格線校正的影像尺寸、格數或框選範圍無效，請重新校正");
            CheckAxis(First.X, First.Right, Last.X, Last.Right, columns);
            CheckAxis(First.Y, First.End, Last.Y, Last.End, rows);
        }

        static void CheckAxis(int start, int end, int lastStart, int lastEnd, int count)
        {
            if (count == 1 && (start != lastStart || end != lastEnd))
                throw new InvalidDataException("單行或單列的校正範圍不一致");
            int previousEnd = end;
            for (int i = 1; i < count; i++)
            {
                int nextStart = Edge(start, lastStart, i, count);
                int nextEnd = Edge(end, lastEnd, i, count);
                if (nextStart < previousEnd || nextEnd <= nextStart)
                    throw new InvalidDataException("格線重疊或方向錯誤，請依序框選左上和右下格");
                previousEnd = nextEnd;
            }
        }
    }
}
