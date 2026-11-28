using System;
using System.IO;
using System.Reflection;
using System.Threading;
using AoiStation;

namespace AoiHardware
{
    internal sealed class SensorInput : IDisposable
    {
        readonly ManualResetEvent stop=new ManualResetEvent(false);
        readonly TrayStartSettings settings;
        readonly SensorPolling polling;
        IDisposable controller;
        MethodInfo readBit;
        Thread worker;

        internal SensorInput(TrayStartSettings settings,SensorPolling polling){this.settings=settings;this.polling=polling;}

        static Assembly LoadDriver()
        {
            string configured=Environment.GetEnvironmentVariable("VISIONFLOW_BDAQ_DLL");
            if(!string.IsNullOrWhiteSpace(configured))return Assembly.LoadFrom(configured);
            string installed=Path.Combine(@"C:\Advantech\DAQNavi\Automation.BDaq","4.0.0.0","Automation.BDaq4.dll");
            if(File.Exists(installed))return Assembly.LoadFrom(installed);
            try{return Assembly.Load("Automation.BDaq4");}
            catch(FileNotFoundException ex){throw new IOException("找不到 DAQNavi，請將 VISIONFLOW_BDAQ_DLL 指向 Automation.BDaq4.dll",ex);}
        }

        internal void Start(Action edge,Action<string> fault)
        {
            var driver=LoadDriver();
            var type=driver.GetType("Automation.BDaq.InstantDiCtrl",true);
            controller=(IDisposable)Activator.CreateInstance(type);
            object identifier=int.TryParse(settings.Device,out int number)?(object)number:settings.Device;
            var device=Activator.CreateInstance(driver.GetType("Automation.BDaq.DeviceInformation",true),identifier);
            type.GetProperty("SelectedDevice").SetValue(controller,device);
            readBit=type.GetMethod("ReadBit",new[]{typeof(int),typeof(int),typeof(byte).MakeByRefType()});
            if(readBit==null)throw new IOException("DAQNavi 不支援 InstantDiCtrl.ReadBit");
            var args=new object[]{settings.Port,settings.Bit,(byte)0};
            polling.Sample(Read(args));
            worker=new Thread(()=>
            {
                try{while(!stop.WaitOne(1))if(polling.Sample(Read(args)))edge();}
                catch(Exception ex){fault(settings.Description()+"　"+ex.GetBaseException().Message);}
            }){IsBackground=true,Name="PCIe-1730 DI"};
            worker.Start();
        }
        bool Read(object[] args)
        {
            object result=readBit.Invoke(controller,args);
            if(result.ToString()!="Success")throw new IOException("DI 讀取失敗 "+result);
            return ((byte)args[2]!=0)==settings.ActiveHigh;
        }
        public void Dispose()
        {
            stop.Set();worker?.Join();
            try{controller?.Dispose();}finally{stop.Dispose();}
        }
    }
}
