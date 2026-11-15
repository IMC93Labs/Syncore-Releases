using System.Diagnostics;
using System.Globalization;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class PresentMonFrameTelemetryTests
{
    private const string Header = "Application,ProcessID,SwapChainAddress,msBetweenPresents,QPCTime";
    private static readonly long Now = Stopwatch.Frequency * 100;
    private static string Row(int pid, string swap, double ms, long qpc) => $"\"game, test.exe\",{pid},{swap},{ms.ToString(CultureInfo.InvariantCulture)},{qpc}";
    private static PresentMonFrameBuffer Buffer(params int[] pids) { var b = new PresentMonFrameBuffer(); b.Reset(pids); b.Accept(Header, Now); return b; }
    private static void Frames(PresentMonFrameBuffer b, int pid, string swap, double ms, int count = 3)
    { for (int i = 0; i < count; ++i) b.Accept(Row(pid, swap, ms, Now - Stopwatch.Frequency / 100 + i), Now); }

    [Theory][InlineData(33.333333,30)][InlineData(16.666667,60)][InlineData(8.333333,120)]
    public void RealIntervalsProduceFpsAndFrametime(double ms, double fps)
    { var b = Buffer(123); Frames(b, 123, "0x123", ms); var s = b.Read(DateTimeOffset.UtcNow, Now); Assert.Equal(fps, s.FramesPerSecond!.Value, 3); Assert.Equal(ms, s.FrameTimeMilliseconds); Assert.Equal(123, s.ProcessId); }

    [Fact] public void DoesNotAddAuxiliarySwapchainsOrOtherProcesses()
    { var b = Buffer(123); Frames(b, 123, "0x123", 10, 5); Frames(b, 123, "0x456", 50, 2); Frames(b, 456, "0x789", 1, 20); Assert.Equal(100, b.Read(DateTimeOffset.UtcNow, Now).FramesPerSecond); }

    [Fact] public void UsesMeanIntervalNotMeanOfInstantaneousFps()
    { var b = Buffer(123); b.Accept(Row(123,"0x1",10,Now-2),Now); b.Accept(Row(123,"0x1",30,Now-1),Now); Assert.Equal(50,b.Read(DateTimeOffset.UtcNow,Now).FramesPerSecond); }

    [Fact] public void StaleFramesDisappearInsteadOfKeepingLastFps()
    { var b = Buffer(123); Frames(b,123,"0x1",10); Assert.Null(b.Read(DateTimeOffset.UtcNow,Now+Stopwatch.Frequency*3).FramesPerSecond); }

    [Theory][InlineData(0)][InlineData(-1)][InlineData(double.NaN)][InlineData(double.PositiveInfinity)][InlineData(1001)]
    public void RejectsInvalidIntervals(double ms)
    { var b = Buffer(123); Frames(b,123,"0x1",ms); Assert.Null(b.Read(DateTimeOffset.UtcNow,Now).FramesPerSecond); }

    [Fact] public void RejectsBufferedOldFramesAndFutureTimestamps()
    { var b = Buffer(123); b.Accept(Row(123,"0x1",10,Now-Stopwatch.Frequency*3),Now); b.Accept(Row(123,"0x1",10,Now+1),Now); Assert.Null(b.Read(DateTimeOffset.UtcNow,Now).FramesPerSecond); }

    [Fact] public void DuplicateAndOutOfOrderFramesDoNotInflateResults()
    { var b = Buffer(123); b.Accept(Row(123,"0x1",10,Now-1),Now); b.Accept(Row(123,"0x1",1,Now-1),Now); b.Accept(Row(123,"0x1",1,Now-2),Now); Assert.Null(b.Read(DateTimeOffset.UtcNow,Now).FramesPerSecond); b.Accept(Row(123,"0x1",10,Now),Now); Assert.Equal(100,b.Read(DateTimeOffset.UtcNow,Now).FramesPerSecond); }

    [Fact] public void RendererHandoffClearsOldSamples()
    { var b = Buffer(123); Frames(b,123,"0x1",10); b.Reset([456]); Assert.Null(b.Read(DateTimeOffset.UtcNow,Now).FramesPerSecond); b.Accept(Header,Now); Frames(b,123,"0x1",10); Frames(b,456,"0x2",20); Assert.Equal(456,b.Read(DateTimeOffset.UtcNow,Now).ProcessId); }

    [Fact] public void UnknownSchemaAndMalformedCsvRemainUnavailable()
    { var b = Buffer(123); b.Accept("Application,ProcessID,FPS",Now); b.Accept("game,123,60",Now); b.Accept("\"unterminated",Now); Assert.Null(b.Read(DateTimeOffset.UtcNow,Now).FramesPerSecond); }

    [Fact] public async Task MissingBinaryDoesNotElevateOrInventMetrics()
    { using var s = new PresentMonFrameTelemetrySource(System.IO.Path.Combine(System.IO.Path.GetTempPath(),Guid.NewGuid()+".exe")); await s.StartAsync([123]); Assert.NotNull(s.Error); Assert.Null(s.Read(DateTimeOffset.UtcNow).FramesPerSecond); await s.StopAsync(); }

    [Fact] public async Task EmptySessionIsSafeAndIdempotent()
    { using var s = new PresentMonFrameTelemetrySource("missing.exe"); await s.StartAsync([]); await s.StopAsync(); await s.StopAsync(); Assert.Null(s.Read(DateTimeOffset.UtcNow).FramesPerSecond); }
}
