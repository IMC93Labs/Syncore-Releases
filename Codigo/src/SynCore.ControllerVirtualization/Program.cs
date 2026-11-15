using System.Windows;

namespace SynCore.ControllerVirtualization;

internal static class ControllerVirtualizationFeature
{
    internal const string HelperArgument="--controller-virtualization-helper";
    internal const string WatchdogArgument="--controller-virtualization-watchdog";
    internal const string BenchmarkArgument="--controller-virtualization-benchmark";
    internal const string GuideIntegrationTestArgument="--guide-integration-test";
    internal const string RumbleIntegrationTestArgument="--rumble-integration-test";
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if(args.Length==1&&args[0]=="--cpu-telemetry")return CpuTemperatureRelay.Run();
        var application=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};int exitCode=1;
        application.Startup+=async(_,_)=>
        {
            try
            {
                exitCode=args.Any(value=>value.Equals(ControllerVirtualizationFeature.HelperArgument,StringComparison.OrdinalIgnoreCase))?await ControllerVirtualizationHost.RunHelperAsync(args):
                    args.Any(value=>value.Equals(ControllerVirtualizationFeature.WatchdogArgument,StringComparison.OrdinalIgnoreCase))?await ControllerVirtualizationHost.RunWatchdogAsync(args):
                    args.Any(value=>value.Equals(ControllerVirtualizationFeature.GuideIntegrationTestArgument,StringComparison.OrdinalIgnoreCase))?await ControllerVirtualizationHost.RunGuideIntegrationTestAsync(args):
                    args.Any(value=>value.Equals(ControllerVirtualizationFeature.RumbleIntegrationTestArgument,StringComparison.OrdinalIgnoreCase))?await ControllerVirtualizationHost.RunRumbleIntegrationTestAsync(args):
                    args.Any(value=>value.Equals(ControllerVirtualizationFeature.BenchmarkArgument,StringComparison.OrdinalIgnoreCase))?await ControllerVirtualizationHost.RunBenchmarkAsync(args):1;
            }
            finally{application.Shutdown(exitCode);}
        };
        application.Run();return exitCode;
    }
}
