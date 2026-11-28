using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace AoiStation
{
    // A single numbered edge is broadcast to every lane before the clock advances.
    internal sealed class CompareSimulation : ICaptureRig, IBurstRig
    {
        const int Width=120;
        sealed class Lane
        {
            internal int Camera,Rows;
            internal long FirstInFrame;
            internal Raster Buffer;
            internal Action<int,long?,long?> Frame;
        }
        readonly List<int> connected=new List<int>();
        readonly List<Lane> armed=new List<Lane>();
        int frameHeight,encoder,compare;
        long pulse=126;
        volatile bool stopped;
        Task worker;
        internal bool DelayCameraTwo;
        public event Action<int> FrameTrigger;
        public event Action SensorEdge;
        public event Action<int,int,Raster> Strip;
        public event Action<string> Fault;

        internal static void Validate(DeviceProfile profile,Layout layout)
        {
            var cameras=profile.Selected(layout);
            if(layout.Clock!="Encoder")throw new InvalidDataException("共用 Compare 模擬需選用 Encoder 配方");
            if(profile.TrayStart.Mode==TrayStartMode.CameraInput && !cameras.Any(c=>c.Id==profile.TrayStart.Camera))
                throw new InvalidDataException("指定的開盤相機未啟用");
        }
        public DeviceReading Connect(CameraDevice camera,Layout layout)
        {
            connected.Add(camera.Id);frameHeight=layout.FrameHeight;
            return new DeviceReading{Camera=camera.Id,Width=Width,Features="模擬行號測試圖，寬 120 px"};
        }
        internal void Trigger(TrayStartSettings source,Action manual)
        {
            switch(source.Mode)
            {
                case TrayStartMode.SensorDI: SensorEdge();break;
                case TrayStartMode.CameraInput: FrameTrigger(source.Camera);break;
                default: manual();break;
            }
        }
        public void BeginCamera(int camera,int frames,Action<int,long?,long?> frameReceived)
        {
            int height=checked(frames*frameHeight);
            // Advance the same clock once while CAM 1 is already armed and CAM 2 is still idle.
            if(DelayCameraTwo && camera==2)EmitPulse(armed,height);
            armed.Add(new Lane{Camera=camera,Frame=frameReceived,Buffer=new Raster(Width,frameHeight,PixelFormats.Gray8)});
            if(armed.Count!=connected.Count)return;
            var lanes=armed.ToArray();armed.Clear();
            worker=Task.Run(()=>Generate(lanes,height));
        }
        void Generate(Lane[] lanes,int height)
        {
            try
            {
                while(!stopped)
                    if(EmitPulse(lanes,height))break;
            }
            catch(Exception ex){Fault?.Invoke("共用 Compare 模擬失敗　"+ex.Message);}
        }
        bool EmitPulse(IList<Lane> lanes,int height)
        {
            long edge=Interlocked.Increment(ref pulse);
            Interlocked.Increment(ref encoder);
            bool complete=true;
            foreach(var lane in lanes)
            {
                if(lane.Rows==height)continue;
                var frame=lane.Buffer;
                int row=lane.Rows%frameHeight;
                if(row==0)lane.FirstInFrame=edge;
                int offset=row*frame.Stride;
                for(int x=0;x<Width;x++)frame.Bytes[offset+x]=(byte)(edge+x+lane.Camera*41);
                // Encode the actual accepted pulse and camera ID for independent TIFF verification.
                for(int b=0;b<8;b++)frame.Bytes[offset+b]=(byte)(edge>>(8*b));
                frame.Bytes[offset+8]=(byte)lane.Camera;
                lane.Rows++;
                if(row+1==frameHeight)
                {
                    lane.Frame(lane.Rows/frameHeight,lane.FirstInFrame,edge);
                    Strip(lane.Camera,lane.Rows-frameHeight,frame);
                    if(lane.Rows<height)lane.Buffer=new Raster(Width,frameHeight,PixelFormats.Gray8);
                }
                if(lane.Rows<height)complete=false;
            }
            return complete;
        }
        public void OpenWheel(WheelDevice wheel){}
        public int Encoder()=>Volatile.Read(ref encoder);
        public int Compare()=>Volatile.Read(ref compare);
        public void TriggerWheel(WheelDevice wheel,Action<string> written=null)
        {
            Interlocked.Exchange(ref compare,wheel.Compare);written?.Invoke("Compare="+wheel.Compare);
            if(wheel.SetEncoder){Interlocked.Exchange(ref encoder,wheel.Encoder);written?.Invoke("Encoder="+wheel.Encoder);}
        }
        public void Start(){}
        public void Stop(){stopped=true;worker?.GetAwaiter().GetResult();}
        public void Dispose(){Stop();}
    }
}
