using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace SynCore.Infrastructure;

public sealed class TechnicalFileLoggerProvider(AppPaths paths) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new TechnicalFileLogger(paths, categoryName);
    public void Dispose() { }
}

internal sealed class TechnicalFileLogger(AppPaths paths, string category) : ILogger
{
    private static readonly ConcurrentDictionary<string, object> FileGates = new(StringComparer.OrdinalIgnoreCase);
    private static long sinkFailures;

    internal static long SinkFailures => Interlocked.Read(ref sinkFailures);

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
    public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(level)) return;
        try
        {
            paths.EnsureDirectories();
            var safeMessage = formatter(state, exception).Replace(Environment.UserName, "[USER]", StringComparison.OrdinalIgnoreCase);
            var details=exception?.ToString().Replace(Environment.UserName,"[USER]",StringComparison.OrdinalIgnoreCase).Replace(Environment.NewLine," ↩ ");
            var line = $"{DateTimeOffset.UtcNow:O}|{level}|{category}|{eventId.Id}|{safeMessage}" + (details is null ? "" : $"|{details}") + Environment.NewLine;
            var file=Path.Combine(paths.LogsDirectory,$"gamesynchub-{DateTime.UtcNow:yyyyMMdd}.log");
            lock(FileGates.GetOrAdd(file,_=>new object()))
            {
                using var stream=new FileStream(file,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete,4096,FileOptions.SequentialScan);
                using var writer=new StreamWriter(stream);
                writer.Write(line);
            }
        }
        catch(Exception ex)
        {
            Interlocked.Increment(ref sinkFailures);
            try{Debug.WriteLine($"SYNCORE technical log sink failure: {ex.GetType().Name}: {ex.Message}");}catch{}
        }
    }
}
