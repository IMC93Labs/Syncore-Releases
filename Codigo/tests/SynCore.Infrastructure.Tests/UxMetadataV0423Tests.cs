using System.Xml.Linq;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class UxMetadataV0423Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v0423-"+Guid.NewGuid().ToString("N"));
    private static string Codigo
    {
        get{var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException("Codigo");}
    }

    [Fact] public async Task RemoteCatalogRestoresUsageWithoutDoubleCounting()
    {
        Directory.CreateDirectory(root);var sourcePaths=new AppPaths(false,Path.Combine(root,"source"),deviceIdOverride:Guid.NewGuid());sourcePaths.EnsureDirectories();var sourceDb=new SqliteDatabase(sourcePaths);await sourceDb.InitializeAsync();var sourceGames=new GameRepository(sourceDb);var played=DateTimeOffset.Parse("2026-07-30T19:42:00Z");var id=Guid.NewGuid();await sourceGames.UpsertAsync(new Game{Id=id,Name="Juego con historial",TrackedPlayTime=TimeSpan.FromHours(5),ImportedPlayTime=TimeSpan.FromMinutes(25),LastPlayedUtc=played});var sourceService=new RemoteLibraryService(new FileRemoteLibraryCatalogStore(Path.Combine(root,"drive")),sourceGames,new GameInstallationRepository(sourceDb),new CloudStateRepository(sourceDb),sourcePaths);var catalog=await sourceService.BuildLocalCatalogAsync(Guid.NewGuid());var entry=Assert.Single(catalog.Games);Assert.Equal(TimeSpan.FromHours(5)+TimeSpan.FromMinutes(25),TimeSpan.FromTicks(entry.TotalPlayTimeTicks));Assert.Equal(played,entry.LastPlayedUtc);
        var targetPaths=new AppPaths(false,Path.Combine(root,"target"),deviceIdOverride:Guid.NewGuid());targetPaths.EnsureDirectories();var targetDb=new SqliteDatabase(targetPaths);await targetDb.InitializeAsync();var targetGames=new GameRepository(targetDb);var targetService=new RemoteLibraryService(new FileRemoteLibraryCatalogStore(Path.Combine(root,"drive-target")),targetGames,new GameInstallationRepository(targetDb),new CloudStateRepository(targetDb),targetPaths);await targetService.ImportAsync(catalog);await targetService.ImportAsync(catalog);var restored=Assert.Single(await targetGames.GetAllAsync());Assert.Equal(TimeSpan.FromHours(5)+TimeSpan.FromMinutes(25),restored.TrackedPlayTime+restored.ImportedPlayTime);Assert.Equal(played,restored.LastPlayedUtc);
    }

        [Fact] public void OAuthCallbackIsCompactAndRetriesAutomaticClose()
    {
        var source=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.Infrastructure","GoogleOAuthServices.cs"));Assert.Contains("Abrir SYNCORE",source);Assert.Contains("Chrome permanecerá abierto",source);Assert.Contains("href='{returnUri}'",source);Assert.Contains("/oauth2return/",source);Assert.DoesNotContain("window.close()",source);
    }

    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
}
