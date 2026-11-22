using System.Reflection;
using SynCore.Infrastructure;

namespace SynCore.Infrastructure.Tests;

internal static class EngineTestExtensions
{
    // These fixtures use a Drive fake without CAS support, so a finished session cannot flip its remote
    // lease to "Completed" (production does, through IGoogleDriveCasApi). Without a short lease the other
    // simulated PC would be blocked for the default three minutes after every session.
    internal static ResilientCloudEngine WithShortLease(ResilientCloudEngine engine)
    {
        typeof(ResilientCloudEngine).GetField("leaseDuration",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(engine,TimeSpan.FromMilliseconds(1));
        return engine;
    }
}
