using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Media;

namespace AoiStation
{
    internal sealed class ProductRequest
    {
        public string Operation,Tray,Hash,Format;
        public int Camera,Frame,FrameStart,RawStart,SendStart,Overlap,Width,Height;
        public bool Seam;
        public Recipe Snapshot;
        public Dictionary<string,string> Origins;
        public InspectionCell[] Cells;
    }

    internal static class ProductWorker
    {
        internal const int Version=2, MaxMetadata=32*1024*1024;
        internal const string Plugin="ProductDetector.dll";
        internal const string LegacyPlugin="DetectorAdapter.dll";
        internal sealed class Descriptor { public bool FrameOnly,LegacyFrame,SimulationOnly; public string Version; }

        internal static int Run(int ownerId)
        {
            // Formal startup/authentication must be integrated with the supplied template first.
            if(File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"VisionAuto.Core.dll")))return 2;
            using(var owner=Process.GetProcessById(ownerId))
            using(var input=new BinaryReader(Console.OpenStandardInput()))
            using(var output=new BinaryWriter(Console.OpenStandardOutput()))
            {
                owner.Exited+=(s,e)=>Environment.Exit(0);
                owner.EnableRaisingEvents=true;
                if(owner.HasExited)return 0;
                Console.SetOut(Console.Error);
                output.Write(Version);output.Flush();
                IDetector adapter=null,worker=null;
                Recipe recipe=null;
                try
                {
                    while(true)
                    {
                        string json;
                        try {json=FrameProcessWire.ReadText(input,MaxMetadata);}
                        catch(EndOfStreamException){return 0;}
                        string result;
                        try
                        {
                            var r=Json.Read<ProductRequest>(json);
                            if(adapter==null)
                            {
                                var path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,Plugin);
                                if(!File.Exists(path))path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,LegacyPlugin);
                                var type=Assembly.LoadFrom(path).GetExportedTypes().Single(t=>typeof(IDetector).IsAssignableFrom(t) && !t.IsAbstract);
                                if(typeof(IFrameDetector).IsAssignableFrom(type) && !typeof(IIsolatedFrameDetector).IsAssignableFrom(type))
                                {
                                    if(r.Operation!="version" || Path.GetFileName(path)!=LegacyPlugin)
                                        throw new InvalidDataException("逐片介接器需提供產品位置與段別");
                                    output.Write(true);FrameProcessWire.WriteText(output,Json.Write(new Descriptor{FrameOnly=true,LegacyFrame=true}));
                                    output.Flush();return 0;
                                }
                                adapter=(IDetector)Activator.CreateInstance(type);
                            }
                            if(r.Snapshot!=null)
                            {
                                recipe=r.Snapshot.Restore();
                                recipe.Origins=r.Origins??new Dictionary<string,string>();
                            }
                            if(r.Operation!="version" && (recipe==null || recipe.Hash!=r.Hash))
                                throw new InvalidDataException("工作程序配方快照不符");
                            switch(r.Operation)
                            {
                                case "version":
                                    result=Json.Write(new Descriptor{Version=adapter.Version,FrameOnly=adapter is IFrameDetector,
                                        SimulationOnly=DetectorDeployment.IsSimulationOnly(adapter)});
                                    break;
                                case "validate": adapter.ValidateRecipe(r.Camera,recipe);result="null";break;
                                case "areas": result=Json.Write((adapter as IInspectionAreaCatalog)?.RequiredAreas(r.Camera,recipe));break;
                                case "inspect":
                                    var format=(PixelFormat)new PixelFormatConverter().ConvertFromInvariantString(r.Format);
                                    var pixels=new Raster(r.Width,r.Height,format);
                                    int offset=0;
                                    while(offset<pixels.Bytes.Length)
                                    {
                                        int read=input.Read(pixels.Bytes,offset,pixels.Bytes.Length-offset);
                                        if(read==0)throw new EndOfStreamException();
                                        offset+=read;
                                    }
                                    var job=new Job{TrayId=r.Tray,Camera=r.Camera,Frame=r.Frame,FrameStart=r.FrameStart,
                                        RawStart=r.RawStart,SendStart=r.SendStart,Overlap=r.Overlap,IsSeamReview=r.Seam,
                                        InspectionCells=r.Cells,Recipe=recipe,Pixels=pixels};
                                    if(worker==null)worker=(adapter as IDetectorWorkerFactory)?.CreateWorker()??adapter;
                                    result=Json.Write(worker.InspectAsync(job,CancellationToken.None).GetAwaiter().GetResult());
                                    break;
                                default: throw new InvalidDataException("未知的工作程序指令");
                            }
                            if(System.Text.Encoding.UTF8.GetByteCount(result)>MaxMetadata)
                                throw new InvalidDataException("逐片回傳超過工作程序訊息上限");
                        }
                        catch(Exception e)
                        {
                            output.Write(false);FrameProcessWire.WriteText(output,e.GetBaseException().Message);
                            output.Flush();return 1;
                        }
                        output.Write(true);FrameProcessWire.WriteText(output,result);output.Flush();
                    }
                }
                finally
                {
                    if(!ReferenceEquals(worker,adapter))(worker as IDisposable)?.Dispose();
                    (adapter as IDisposable)?.Dispose();
                }
            }
        }
    }
}
