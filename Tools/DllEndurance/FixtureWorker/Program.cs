using System;
using EnduranceIntegration;

internal static class Program
{
    static int Main(string[] args)
    {
        try
        {
            if(args.Length==2 && args[0]=="--station-worker")return StationWorker.Run(int.Parse(args[1]));
            int code=InspectorAdapter.Run("Fixture",VisionAutoIntegration.Inspector.AssignLane);
            VisionAutoIntegration.Inspector.SaveCounters(Environment.GetEnvironmentVariable(AoiEndurance.Worker.RunFolderVariable));
            return code;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex.Message); return 3; }
    }
}
