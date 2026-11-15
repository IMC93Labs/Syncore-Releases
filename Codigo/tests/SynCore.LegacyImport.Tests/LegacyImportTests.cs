using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.LegacyImport.Tests;

public sealed class LegacyImportTests : IDisposable
{
    private readonly string temp=Path.Combine(Path.GetTempPath(),"GameSyncHubLegacyTests",Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(temp))Directory.Delete(temp,true);}
    private async Task<(LegacyImportService Service,GameRepository Games,SaveProfileRepository Profiles)> CreateAsync(string profilesJson,string settingsJson="{\"last_backup_parent\":\"X\"}")
    {Directory.CreateDirectory(temp);await File.WriteAllTextAsync(Path.Combine(temp,"profiles.json"),profilesJson);await File.WriteAllTextAsync(Path.Combine(temp,"settings.json"),settingsJson);var paths=new AppPaths(false,Path.Combine(temp,"app"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);var installations=new GameInstallationRepository(db);var categories=new CategoryRepository(db);var profiles=new SaveProfileRepository(db);var safety=new PathSafetyService();var audit=new AuditTrailService(paths,db);var library=new LibraryService(games,installations,categories,profiles,safety,audit,db,paths);return(new LegacyImportService(safety,games,library),games,profiles);}
    [Fact] public async Task ReadsProfilesAndSettings(){var x=await CreateAsync("{\"profiles\":[{\"name\":\"Game A\",\"original_save_path\":\"%APPDATA%\\\\Vendor\\\\GameA\",\"drive_rel_path\":\"Game A\\\\Save\"}]}");var preview=await x.Service.PreviewAsync(temp);var item=Assert.Single(preview.Items);Assert.Equal("Game A",item.Name);Assert.Equal("X",preview.Settings["last_backup_parent"]);}
    [Fact] public async Task ReadsArrayFormat(){var x=await CreateAsync("[{\"name\":\"Game A\",\"path\":\"%LOCALAPPDATA%\\\\GameA\\\\Save\"}]");Assert.Single((await x.Service.PreviewAsync(temp)).Items);}
    [Fact] public async Task RejectsDangerousProfile(){var root=Path.GetPathRoot(Environment.SystemDirectory);var json="{\"profiles\":[{\"name\":\"Danger\",\"original_save_path\":"+System.Text.Json.JsonSerializer.Serialize(root)+"}]}";var x=await CreateAsync(json);var item=Assert.Single((await x.Service.PreviewAsync(temp)).Items);Assert.Equal(PathSafetyLevel.Blocked,item.Safety.Level);var imported=await x.Service.ImportAsync(new[]{item with{Selected=true}});Assert.Equal(0,imported);Assert.Equal(0,await x.Profiles.CountAsync());}
    [Fact] public async Task ImportsOnlyExplicitlySelectedSafeItems(){var x=await CreateAsync("{\"profiles\":[{\"name\":\"A\",\"original_save_path\":\"%APPDATA%\\\\Vendor\\\\A\"},{\"name\":\"B\",\"original_save_path\":\"%APPDATA%\\\\Vendor\\\\B\"}]}");var preview=await x.Service.PreviewAsync(temp);var selected=new[]{preview.Items[0] with{Selected=true},preview.Items[1]};Assert.Equal(1,await x.Service.ImportAsync(selected));Assert.Equal(1,await x.Games.CountAsync());Assert.Equal(1,await x.Profiles.CountAsync());}
    [Fact] public async Task DoesNotWriteIntoLegacyFolder(){var x=await CreateAsync("{\"profiles\":[]}");var before=Directory.GetFiles(temp).ToDictionary(p=>Path.GetFileName(p)!,p=>File.GetLastWriteTimeUtc(p));await x.Service.PreviewAsync(temp);var after=Directory.GetFiles(temp).ToDictionary(p=>Path.GetFileName(p)!,p=>File.GetLastWriteTimeUtc(p));Assert.Equal(before,after);}
    [Fact] public async Task ReportsMalformedSettings(){var x=await CreateAsync("{\"profiles\":[]}","not-json");var preview=await x.Service.PreviewAsync(temp);Assert.Contains(preview.Warnings,w=>w.Contains("settings.json inválido",StringComparison.Ordinal));}
}
