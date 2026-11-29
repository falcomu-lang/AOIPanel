using System;

namespace AoiStation
{
    internal static class StationEntry
    {
        [STAThread]
        static int Main(string[] args)
        {
            if(args.Length>0 && args[0]=="--product-worker")
            {
                if(args.Length!=2 || !int.TryParse(args[1],out var owner))return 2;
                try {return ProductWorker.Run(owner);}
                catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
            }
            App.Main();
            return Environment.ExitCode;
        }
    }
}
