using System.Xml.Linq;
using SynCore.App;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LibrarySettingsPolishV0425Tests
{
    private static readonly string Codigo=FindCodigo();
    private static readonly string AppRoot=Path.Combine(Codigo,"src","SynCore.App");
    private static readonly XNamespace X="http://schemas.microsoft.com/winfx/2006/xaml";

        [Fact]
    public async Task ExistingLaunchBehaviorValuesRoundTripWithoutChangingTheirMeaning()
    {
        var root=Path.Combine(Path.GetTempPath(),"GameSyncHub-v0425-"+Guid.NewGuid().ToString("N"));
        try
        {
            var database=new SqliteDatabase(new AppPaths(false,root));await database.InitializeAsync();var repository=new SettingsRepository(database);
            foreach(var stored in new[]{"Minimize","KeepVisible"}){await repository.SetAsync("launcher.behavior",stored);var label=MainViewModel.LaunchBehaviorLabel(await repository.GetAsync("launcher.behavior"));Assert.Equal(stored,MainViewModel.LaunchBehaviorSettingValue(label));}
        }
        finally{SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }

        private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){if(File.Exists(Path.Combine(current.FullName,"SynCore.sln")))return current.FullName;current=current.Parent;}throw new DirectoryNotFoundException("Codigo no encontrado");}
}
