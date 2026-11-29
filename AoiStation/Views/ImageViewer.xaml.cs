using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace AoiStation
{
    public class Mark { public Box Box; public Brush Color; public bool Band,Dashed; public InspectionContour Contour; public int SendStart; }
    public partial class ImageViewer : UserControl
    {
        Raster source; double scale=1; bool fit=true;
        Raster tileSource;
        Int32Rect tileArea;
        int tileWidth,tileHeight;
        IList<Mark> marks=new List<Mark>();
        public ImageViewer(){InitializeComponent();}
        internal event Action<Point?> PointerPixel;
        public void Set(Raster b,IList<Mark> overlay)
        {
            if(source!=b){fit=true;CancelBox();}
            source=b; marks=overlay??new List<Mark>(); UpdateScale();
        }
        Action<Box> finishBox;
        Point? anchor;
        Rectangle outline;
        public void BeginBox(Action<Box> completed)
        {
            CancelBox(); if(source==null)throw new InvalidOperationException("原圖尚未載入");
            finishBox=completed;Surface.Cursor=System.Windows.Input.Cursors.Cross;
        }
        public void CancelBox()
        {
            finishBox=null;anchor=null;
            if(Surface==null)return;
            if(outline!=null){Surface.Children.Remove(outline);outline=null;}
            Surface.Cursor=null;if(Surface.IsMouseCaptured)Surface.ReleaseMouseCapture();
        }
        Point Pixel(Point p)=>new Point(Math.Max(0,Math.Min(source.Width-1,Math.Floor(p.X/scale))),
            Math.Max(0,Math.Min(source.Height-1,Math.Floor(p.Y/scale))));
        Box DragBounds(Point end)
        {
            var a=anchor.Value;var b=Pixel(end);
            return new Box{X=(int)Math.Min(a.X,b.X),Y=(int)Math.Min(a.Y,b.Y),W=(int)Math.Abs(a.X-b.X)+1,H=(int)Math.Abs(a.Y-b.Y)+1};
        }
        void BoxStart(object sender,System.Windows.Input.MouseButtonEventArgs e)
        {
            if(finishBox==null)return;
            BeginDrag(e.GetPosition(Surface));e.Handled=true;
        }
        internal void BeginDrag(Point position)
        {
            if(finishBox==null)return;
            anchor=Pixel(position);Surface.CaptureMouse();
            outline=new Rectangle{Stroke=Brushes.DeepSkyBlue,StrokeThickness=2,IsHitTestVisible=false};
            Surface.Children.Add(outline);
        }
        void BoxMove(object sender,System.Windows.Input.MouseEventArgs e)
        {
            ReportPointer(e.GetPosition(Surface));
            if(anchor==null || outline==null)return;
            var b=DragBounds(e.GetPosition(Surface));
            Canvas.SetLeft(outline,b.X*scale);Canvas.SetTop(outline,b.Y*scale);
            outline.Width=b.W*scale;outline.Height=b.H*scale;
        }
        void BoxEnd(object sender,System.Windows.Input.MouseButtonEventArgs e)
        {
            if(anchor==null)return;
            EndDrag(e.GetPosition(Surface));e.Handled=true;
        }
        internal void EndDrag(Point position)
        {
            if(anchor==null)return;
            var b=DragBounds(position);var complete=finishBox;
            CancelBox();complete(b);
        }
        void BoxLost(object sender,System.Windows.Input.MouseEventArgs e){if(anchor!=null)CancelBox();}
        public void Locate(Box b)
        {
            if(source==null) return;
            fit=false;scale=Math.Max(1,Math.Min(8,Scroll.ViewportWidth/Math.Max(1,b.W*3)));UpdateScale();
            Scroll.ScrollToHorizontalOffset((b.X+b.W/2.0)*scale-Scroll.ViewportWidth/2);
            Scroll.ScrollToVerticalOffset((b.Y+b.H/2.0)*scale-Scroll.ViewportHeight/2);
        }
        void Fit(object s,RoutedEventArgs e){fit=true;UpdateScale();}
        void ZoomIn(object s,RoutedEventArgs e)=>Zoom(Math.Min(16,scale*1.6));
        void ZoomOut(object s,RoutedEventArgs e)=>Zoom(Math.Max(.005,scale/1.6));
        void Zoom(double zoom)
        {
            if(source==null)return;
            // Locate queues scroll offsets in WPF. Apply them before reading the zoom center.
            Scroll.UpdateLayout();
            double x=(Scroll.HorizontalOffset+Math.Min(Surface.Width,Scroll.ViewportWidth)/2)/scale;
            double y=(Scroll.VerticalOffset+Math.Min(Surface.Height,Scroll.ViewportHeight)/2)/scale;
            fit=false;scale=zoom;UpdateScale();Scroll.UpdateLayout();
            Scroll.ScrollToHorizontalOffset(x*scale-Scroll.ViewportWidth/2);
            Scroll.ScrollToVerticalOffset(y*scale-Scroll.ViewportHeight/2);
        }
        void SurfaceLeft(object sender,System.Windows.Input.MouseEventArgs e)=>PointerPixel?.Invoke(null);
        internal void ReportPointer(Point surfacePosition)
        {
            if(source!=null)PointerPixel?.Invoke(new Point(surfacePosition.X/scale,surfacePosition.Y/scale));
        }
        void Resized(object s,SizeChangedEventArgs e){UpdateScale();}
        void Scrolled(object s,ScrollChangedEventArgs e)
        {
            Draw();
            if(PointerPixel!=null && Surface.IsMouseOver)
                ReportPointer(System.Windows.Input.Mouse.GetPosition(Surface));
        }
        void UpdateScale()
        {
            if(source==null){ScaleLabel.Text="";Tile.Source=null;tileSource=null;Marks.Children.Clear();Surface.Width=Surface.Height=0;return;}
            if(fit) scale=Math.Max(.0001,Math.Min(Math.Max(1,Scroll.ActualWidth-18)/source.Width,Math.Max(1,Scroll.ActualHeight-18)/source.Height));
            Surface.Width=source.Width*scale;Surface.Height=source.Height*scale;
            RenderOptions.SetBitmapScalingMode(Tile,scale>=1?BitmapScalingMode.NearestNeighbor:BitmapScalingMode.Linear);
            ScaleLabel.Text=string.Format("{0} × {1} px　{2:P0}",source.Width,source.Height,scale);
            Draw();
        }
        void Draw()
        {
            if(source==null || scale<=0) return;
            int x=Math.Min(source.Width-1,(int)(Scroll.HorizontalOffset/scale)),y=Math.Min(source.Height-1,(int)(Scroll.VerticalOffset/scale));
            int w=Math.Min(source.Width-x,(int)Math.Ceiling((Math.Max(1,Scroll.ViewportWidth)+2)/scale));
            int h=Math.Min(source.Height-y,(int)Math.Ceiling((Math.Max(1,Scroll.ViewportHeight)+2)/scale));
            var area=new Int32Rect(x,y,w,h);
            int tw=Math.Min(w,(int)Math.Ceiling(w*scale)),th=Math.Min(h,(int)Math.Ceiling(h*scale));
            if(tileSource!=source || tileArea!=area || tw!=tileWidth || th!=tileHeight)
            {
                Tile.Source=source.Sample(new Box {X=x,Y=y,W=w,H=h},tw,th).Bitmap();
                tileSource=source;tileArea=area;tileWidth=tw;tileHeight=th;
            }
            Tile.Width=w*scale;Tile.Height=h*scale;Canvas.SetLeft(Tile,x*scale);Canvas.SetTop(Tile,y*scale);
            Marks.Children.Clear();
            foreach(var m in marks)
            {
                if(m.Contour!=null)
                {
                    var line=new Polyline{Stroke=m.Color,StrokeThickness=1.5,IsHitTestVisible=false};
                    if(m.Dashed)line.StrokeDashArray=new DoubleCollection{4,3};
                    foreach(var point in m.Contour.Points)
                        line.Points.Add(new Point(point.X*scale,(point.Y+m.SendStart)*scale));
                    if(m.Contour.Closed)line.Points.Add(line.Points[0]);
                    Marks.Children.Add(line);
                    continue;
                }
                var b=m.Box;if(b==null || b.Y>y+h || b.End<y || b.X>x+w || b.Right<x)continue;
                var rect=new Rectangle {Width=Math.Max(1,b.W*scale),Height=Math.Max(1,b.H*scale),Stroke=m.Color,StrokeThickness=1.5,
                    Fill=m.Band?m.Color:Brushes.Transparent,Opacity=m.Band?.42:1};
                if(m.Dashed)rect.StrokeDashArray=new DoubleCollection{2,2};
                Canvas.SetLeft(rect,b.X*scale);Canvas.SetTop(rect,b.Y*scale);Marks.Children.Add(rect);
            }
        }
    }
}
