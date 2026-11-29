using SynCore.Core;

namespace SynCore.Infrastructure;

/// <summary>What was used the last time this game was set up. It is only ever offered, never applied on its own.</summary>
public sealed record RememberedGameSetup(string GameName,string? SavePath,string? PortableSavePath,string? ExecutablePath);

public static class RememberedGameSetupFinder
{
    // Known games include the ones removed from the library; the remote entry is what was synchronised to Drive.
    public static async Task<RememberedGameSetup?> FindAsync(IEnumerable<Game> knownGames,Func<Guid,Task<RemoteGameCatalogEntry?>> remoteEntry,
        string? name,string? providerId,string? externalId,Func<string,string>? expand=null,Func<string,bool>? fileExists=null)
    {
        expand??=Infrastructure.PortableSavePath.Expand;fileExists??=File.Exists;
        var games=knownGames.ToArray();
        // The store identity is exact. The normalised name is only the fallback when no game shares that identity.
        var matches=string.IsNullOrWhiteSpace(providerId)||string.IsNullOrWhiteSpace(externalId)?[]:games.Where(game=>
            string.Equals(game.MetadataProviderId,providerId,StringComparison.OrdinalIgnoreCase)&&
            string.Equals(game.MetadataExternalId,externalId,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(matches.Length==0&&!string.IsNullOrWhiteSpace(name))
        {
            var wanted=GameNameNormalizer.Normalize(name);
            if(wanted.Length>0)matches=games.Where(game=>GameNameNormalizer.Normalize(game.Name).Equals(wanted,StringComparison.OrdinalIgnoreCase)
                // A different store identity means a different edition: its paths must not be offered.
                &&(string.IsNullOrWhiteSpace(externalId)||string.IsNullOrWhiteSpace(game.MetadataExternalId)
                    ||!string.Equals(game.MetadataProviderId,providerId,StringComparison.OrdinalIgnoreCase))).ToArray();
        }
        var found=new List<(Game Game,RemoteGameCatalogEntry Entry)>();
        foreach(var game in matches)if(await remoteEntry(game.Id).ConfigureAwait(false) is {} entry)found.Add((game,entry));
        foreach(var (game,entry) in found.OrderByDescending(value=>value.Entry.LastKnownSavePathConfirmedUtc??DateTimeOffset.MinValue))
        {
            var portable=new[]{entry.LastKnownSavePathPortable}
                .Concat(entry.KnownSavePaths.OrderByDescending(value=>value.UpdatedUtc).Select(value=>value.PortablePath))
                .FirstOrDefault(Infrastructure.PortableSavePath.IsSafe);
            string? savePath=null;
            if(portable is not null)
            {
                try{savePath=expand(portable);}
                catch(Exception ex) when(ex is ArgumentException or DirectoryNotFoundException){portable=null;}
            }
            if(savePath is null&&IsFullPath(entry.LastKnownSavePathHint))savePath=entry.LastKnownSavePathHint;
            var executable=entry.LastKnownExecutablePathHint;
            // An executable is only useful when that very file is present on this PC.
            if(!IsFullPath(executable)||!Path.GetExtension(executable!).Equals(".exe",StringComparison.OrdinalIgnoreCase)||!fileExists(executable!))executable=null;
            if(savePath is not null||executable is not null)return new(game.Name,savePath,portable,executable);
        }
        return null;
    }

    private static bool IsFullPath(string? path)=>!string.IsNullOrWhiteSpace(path)&&path.IndexOfAny(Path.GetInvalidPathChars())<0&&Path.IsPathFullyQualified(path);
}
