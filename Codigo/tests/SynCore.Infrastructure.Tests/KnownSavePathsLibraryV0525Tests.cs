using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class KnownSavePathsLibraryV0525Tests
{
    [Fact]
    public void EquivalentPortablePathsAreCanonicalizedAndDeduplicated()
    {
        var values=new[]{
            new RemoteKnownSavePath{PortablePath=@"%APPDATA%\Studio\Game"},
            new RemoteKnownSavePath{PortablePath=@"%USERPROFILE%\AppData\Roaming\Studio\Game\"},
            new RemoteKnownSavePath{PortablePath=@"%APPDATA%/Studio/Game"}};
        var result=PortableSavePath.Deduplicate(values);
        Assert.Single(result);Assert.Equal(@"%APPDATA%\Studio\Game",result[0].PortablePath);
        Assert.DoesNotContain(Environment.UserName,result[0].PortablePath,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DistinctPathsForSameGameArePreservedAcrossHistoricalCatalogDuplicates()
    {
        var root=Path.Combine(Path.GetTempPath(),"gsh-known-paths-"+Guid.NewGuid().ToString("N"));
        var id=Guid.NewGuid();var catalog=new RemoteLibraryCatalog{Games=[
            new(){GameId=id,Name="Juego",KnownSavePaths=[new(){PortablePath=@"%APPDATA%\Juego"},new(){PortablePath=@"%LOCALAPPDATA%\Juego"}]},
            new(){GameId=id,Name="Juego",KnownSavePaths=[new(){PortablePath=@"%USERPROFILE%\AppData\Roaming\Juego\"}]}]};
        try{var store=new FileRemoteLibraryCatalogStore(root);await store.PublishAsync(catalog);var normalized=(await store.ReadAsync())!;
            var game=Assert.Single(normalized.Games);Assert.Equal(id,game.GameId);Assert.Equal(2,game.KnownSavePaths.Count);
            Assert.Contains(game.KnownSavePaths,value=>value.PortablePath==@"%APPDATA%\Juego");
            Assert.Contains(game.KnownSavePaths,value=>value.PortablePath==@"%LOCALAPPDATA%\Juego");}
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public void LibraryGroupsRoutesByGameAndSearchesNameAliasAndPath()
    {
        var id=Guid.NewGuid();var values=new[]{
            new KnownSavePathKnowledgeItem(id,"Red Dead Redemption 2",null,"RDR2 Rockstar",@"%APPDATA%\.1911",@"C:\Users\test\AppData\Roaming\.1911",""),
            new KnownSavePathKnowledgeItem(id,"Red Dead Redemption 2",null,"RDR2 Rockstar",@"%USERPROFILE%\AppData\Roaming\.1911\",@"C:\Users\test\AppData\Roaming\.1911",""),
            new KnownSavePathKnowledgeItem(id,"Red Dead Redemption 2",null,"RDR2 Rockstar",@"%LOCALAPPDATA%\Rockstar",@"C:\Users\test\AppData\Local\Rockstar","")};
        var games=KnownSavePathsWindow.BuildLibrary(values);var game=Assert.Single(games);Assert.Equal(2,game.Paths.Count);
        Assert.True(KnownSavePathsWindow.Matches(game,"red dead"));Assert.True(KnownSavePathsWindow.Matches(game,"rdr2"));Assert.True(KnownSavePathsWindow.Matches(game,"appdata"));Assert.True(KnownSavePathsWindow.Matches(game,"local"));Assert.False(KnownSavePathsWindow.Matches(game,"starfield"));
        Assert.False(string.IsNullOrWhiteSpace(game.DisplayIconPath));
    }

    [Fact]
    public void HistoricalGameIdsWithTheSameIdentityProduceOneCardAndPreferTheActiveScraperIcon()
    {
        var root=Path.Combine(Path.GetTempPath(),"gsh-known-icons-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);var oldIcon=Path.Combine(root,"old.ico");var scraperIcon=Path.Combine(root,"scraper.ico");File.WriteAllBytes(oldIcon,[1]);File.WriteAllBytes(scraperIcon,[2]);
        try
        {
            var values=new[]{
                new KnownSavePathKnowledgeItem(Guid.NewGuid(),"Red Dead Redemption 2",oldIcon,"RDR2",@"%APPDATA%\.1911",@"C:\Users\test\AppData\Roaming\.1911","",false,DateTimeOffset.UtcNow.AddDays(-2)),
                new KnownSavePathKnowledgeItem(Guid.NewGuid(),"Red Dead Redemption 2",scraperIcon,"RDR2",@"%USERPROFILE%\AppData\Roaming\.1911\",@"C:\Users\test\AppData\Roaming\.1911","",true,DateTimeOffset.UtcNow)};
            var game=Assert.Single(KnownSavePathsWindow.BuildLibrary(values));Assert.Single(game.Paths);Assert.Equal(scraperIcon,game.DisplayIconPath);
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public void AboutUsesCompactButtonAndLibraryIsReadOnlyScrollableAndClosable()
    {
        var codigo=FindCodigo();var main=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml"));var window=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","KnownSavePathsWindow.xaml"));
        Assert.Contains("OpenKnownSavePaths_Click",main);Assert.Contains("KnownSavePathGameCount",main);Assert.DoesNotContain("ItemsSource=\"{Binding KnownSavePathKnowledge",main);
        Assert.Contains("SearchBox_TextChanged",window);Assert.Contains("GameList",window);Assert.Contains("ScrollViewer.VerticalScrollBarVisibility=\"Auto\"",window);Assert.DoesNotContain("Cambiar",window);Assert.Contains("Window_KeyDown",window);Assert.Contains("IsReadOnly=\"True\"",window);
        var viewModel=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainViewModel.cs"));Assert.Contains("string.IsNullOrWhiteSpace(game.IconPath)||!File.Exists(game.IconPath)",viewModel);Assert.Contains("GeneratedIcons",viewModel);Assert.Contains("ResolveKnownPathIcon",viewModel);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
}
