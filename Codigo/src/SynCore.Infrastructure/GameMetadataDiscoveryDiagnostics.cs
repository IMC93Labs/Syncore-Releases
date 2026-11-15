namespace SynCore.Infrastructure;

public sealed class GameMetadataDiscoveryDiagnostics(AppPaths paths)
{
    public string Path=>System.IO.Path.Combine(paths.LogsDirectory,"add-game-discovery.log");
    public void Write(string message)
    {
        try{Directory.CreateDirectory(paths.LogsDirectory);File.AppendAllText(Path,$"{DateTimeOffset.UtcNow:O} | {message}{Environment.NewLine}");}catch{ }
    }
}
