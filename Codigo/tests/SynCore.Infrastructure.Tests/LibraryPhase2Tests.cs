using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LibraryPhase2Tests : IDisposable
{
    private readonly string temp = Path.Combine(Path.GetTempPath(), "GameSyncHubPhase2Tests", Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(temp)) Directory.Delete(temp, true); }

    [Fact]
    public async Task MigrationTwoPreservesVersionOneGames()
    {
        var paths = new AppPaths(false, temp); paths.EnsureDirectories(); var db = new SqliteDatabase(paths); var game = new Game { Name = "Conservado", SortName = "Conservado" };
        await using (var connection = db.CreateConnection()) { await connection.OpenAsync(); var command = connection.CreateCommand(); command.CommandText = "CREATE TABLE SchemaMigrations (Version INTEGER PRIMARY KEY, AppliedUtc TEXT NOT NULL); CREATE TABLE Games (Id TEXT PRIMARY KEY, Name TEXT NOT NULL, Json TEXT NOT NULL, ModifiedUtc TEXT NOT NULL); INSERT INTO SchemaMigrations VALUES(1,'2026-01-01'); INSERT INTO Games VALUES($id,$name,$json,$date)"; command.Parameters.AddWithValue("$id", game.Id.ToString()); command.Parameters.AddWithValue("$name", game.Name); command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(game)); command.Parameters.AddWithValue("$date", game.ModifiedUtc.ToString("O")); await command.ExecuteNonQueryAsync(); }
        await db.InitializeAsync(); Assert.Equal(game.Id, Assert.Single(await new GameRepository(db).GetAllAsync()).Id); Assert.NotNull(await TableAsync(db, "GameInstallations")); Assert.NotNull(await TableAsync(db, "Categories"));
    }

    [Fact]
    public async Task LibraryFavoriteCategoriesAndRemovalTombstoneArePersistent()
    {
        var context = await CreateAsync(); var game = new Game { Name = "Orion", Categories = ["Acción"] }; var installation = new GameInstallation { IsInstalled = true, LaunchUri = "gamesync-test://orion" };
        await context.Library.SaveAsync(game, installation); await context.Library.SetFavoriteAsync(game.Id, true); await context.Library.RemoveFromLibraryAsync(game.Id); var removed=Assert.IsType<Game>(await context.Games.GetAsync(game.Id));Assert.True(removed.IsFavorite);Assert.True(removed.IsRemovedFromLibrary);Assert.True(removed.LibraryStateSyncPending);Assert.Single(await context.Categories.GetAllAsync());
        Assert.NotNull(await context.Installations.GetAsync(game.Id, context.Paths.CurrentDeviceId));Assert.Empty(await context.Games.QueryAsync(new GameQuery()));
    }

    [Fact]
    public async Task SearchFiltersSortAndTwoEditionsRemainSeparate()
    {
        var context = await CreateAsync(); var a = new Game { Name = "Alpha Edition", SortName = "B", IsFavorite = true, Categories = ["Rol"] }; var b = new Game { Name = "Alpha Deluxe", SortName = "A", Categories = ["Acción"] };
        await context.Library.SaveAsync(a, new GameInstallation { IsInstalled = true,LaunchUri="gamesync-test://alpha" }); await context.Library.SaveAsync(b, new GameInstallation { IsInstalled = false });
        var results = await context.Games.QueryAsync(new GameQuery("alpha", null, null, null, false, "Name", context.Paths.CurrentDeviceId)); Assert.Equal([b.Id, a.Id], results.Select(value => value.Id)); Assert.Single(await context.Games.QueryAsync(new GameQuery(null, "Rol", true)));
        Assert.Single(await context.Games.QueryAsync(new GameQuery(null, null, null, true, false, "Name", context.Paths.CurrentDeviceId)));
    }

    [Fact]
    public async Task LibrarySortsByRecentUseAndDateAdded()
    {
        var context=await CreateAsync();var older=new Game{Name="Older",CreatedUtc=DateTimeOffset.Parse("2026-01-01"),LastPlayedUtc=DateTimeOffset.Parse("2026-09-01")};var newer=new Game{Name="Newer",CreatedUtc=DateTimeOffset.Parse("2026-09-01")};await context.Games.UpsertAsync(older);await context.Games.UpsertAsync(newer);Assert.Equal(older.Id,(await context.Games.QueryAsync(new GameQuery(SortBy:"Modified"))).First().Id);Assert.Equal(newer.Id,(await context.Games.QueryAsync(new GameQuery(SortBy:"Created"))).First().Id);
    }

    [Fact]
    public async Task CategoryRenameUpdatesAssignedGamesAndAudit()
    {
        var context = await CreateAsync(); var game = new Game { Name = "Categorías", Categories = ["Rol"] }; await context.Library.SaveAsync(game, null); var category = Assert.Single(await context.Categories.GetAllAsync());
        await context.Library.RenameCategoryAsync(category.Id, "RPG"); Assert.Contains("RPG", (await context.Games.GetAsync(game.Id))!.Categories); Assert.Contains(await context.Audit.ReadAsync(), value => value.EventType == "CategoryChanged");
    }

    [Fact]
    public async Task SaveAssociationIsPortableAndDoesNotCreateJunctions()
    {
        var context = await CreateAsync(); var game = new Game { Name = "Save" }; await context.Library.SaveAsync(game, null); var save = Path.Combine(temp, "AllowedSave"); Directory.CreateDirectory(save);
        var result = await context.Library.AssociateSavePathAsync(game.Id, save, true);var profile=Assert.IsType<SaveProfile>(result.Profile);Assert.Equal(SaveProfileAssociationStatus.Associated,result.Status);Assert.Equal(game.Id, profile.GameId); Assert.NotEmpty(profile.OriginalPathTemplate); Assert.Equal("Disabled", profile.JunctionStatus); Assert.Single(await context.Profiles.GetByGameAsync(game.Id));
        var blocked=await context.Library.AssociateSavePathAsync(game.Id,Path.GetPathRoot(save)!,true);Assert.Equal(SaveProfileAssociationStatus.Blocked,blocked.Status);Assert.Single(await context.Profiles.GetByGameAsync(game.Id));
    }

    [Fact]
    public async Task ControlledAssetsAreIsolatedAndStable()
    {
        var context = await CreateAsync(); var source = Path.Combine(temp, "cover.png"); await File.WriteAllBytesAsync(source, [1, 2, 3]); var id = Guid.NewGuid();
        var first = await new LibraryAssetService(context.Paths).CopyAsync(id, source, "cover"); var second = await new LibraryAssetService(context.Paths).CopyAsync(id, source, "cover"); Assert.Equal(first, second); Assert.StartsWith(context.Paths.LibraryAssetsDirectory, first, StringComparison.OrdinalIgnoreCase); Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task ExecutableInspectionReadsControlledFileAndFlagsUpdater()
    {
        var context = await CreateAsync(); var source = Environment.ProcessPath!; var gameExe = Path.Combine(temp, "ControlledGame.exe"); var updater = Path.Combine(temp, "GameUpdater.exe"); File.Copy(source, gameExe); File.Copy(source, updater);
        var service = new ExecutableInspectionService(context.Paths); var valid = await service.InspectAsync(gameExe); var suspicious = await service.InspectAsync(updater); Assert.True(valid.Success); Assert.Equal("ControlledGame", valid.MainProcessName); Assert.True(suspicious.IsSuspicious);
    }

    [Fact]
    public async Task DiscoveryExtractsCandidateIconWhenExecutableProvidesOne()
    {
        if (!OperatingSystem.IsWindows()) return; var context = await CreateAsync(); var folder = Path.Combine(temp, "Icons"); Directory.CreateDirectory(folder); File.Copy(Environment.ProcessPath!, Path.Combine(folder, "IconGame.exe"));
        var candidate = Assert.Single((await CreateDiscovery(context).AnalyzeAsync(new DiscoveryRequest([new(folder, "Iconos", true, false)], false))).Candidates); Assert.False(string.IsNullOrWhiteSpace(candidate.IconPath)); Assert.True(File.Exists(candidate.IconPath)); Assert.EndsWith(".ico", candidate.IconPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ShortcutInspectionReadsArgumentsAndBrokenTargets()
    {
        if (!OperatingSystem.IsWindows()) return; Directory.CreateDirectory(temp); var target = Path.Combine(temp, "Emulator.exe"); File.Copy(Environment.ProcessPath!, target); var validPath = Path.Combine(temp, "Game.lnk"); var brokenPath = Path.Combine(temp, "Broken.lnk"); CreateShortcut(validPath, target, "--rom sample.rom"); CreateShortcut(brokenPath, Path.Combine(temp, "missing.exe"), null);
        var service = new WindowsShortcutInspectionService(); var valid = await service.InspectAsync(validPath); var broken = await service.InspectAsync(brokenPath); Assert.True(valid.Success); Assert.Equal("--rom sample.rom", valid.Arguments); Assert.Equal(LaunchTargetKind.Executable, valid.TargetKind); Assert.True(broken.IsBroken);
        Assert.False((await service.InspectAsync(target)).Success);
    }

    [Fact]
    public async Task DiscoveryRejectsUnauthorizedLocationsAndCanCancel()
    {
        var context = await CreateAsync(); var folder = Path.Combine(temp, "Scan"); Directory.CreateDirectory(folder); File.Copy(Environment.ProcessPath!, Path.Combine(folder, "Game.exe")); var discovery = CreateDiscovery(context);
        var rejected = await discovery.AnalyzeAsync(new DiscoveryRequest([new(folder, "No autorizada", false)], false)); Assert.Empty(rejected.Candidates); Assert.Contains(rejected.Warnings, value => value.Contains("autorizada", StringComparison.OrdinalIgnoreCase));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel(); var cancelled = await discovery.AnalyzeAsync(new DiscoveryRequest([new(folder, "Prueba", true)], false), ct: cancellation.Token); Assert.True(cancelled.Cancelled);
    }

    [Fact]
    public async Task DiscoveryClassifiesGamesAndIgnoresInstallerHelpers()
    {
        var context = await CreateAsync(); var folder = Path.Combine(temp, "Scan"); Directory.CreateDirectory(folder); File.Copy(Environment.ProcessPath!, Path.Combine(folder, "Adventure.exe")); foreach(var name in new[]{"setup-helper.exe","uninstall.exe","GameUpdater.exe","CrashReporter.exe","vc_redist.exe","SupportTool.exe","UnityCrashHandler64.exe"}) File.Copy(Environment.ProcessPath!, Path.Combine(folder, name));
        var result = await CreateDiscovery(context).AnalyzeAsync(new DiscoveryRequest([new(folder, "Prueba autorizada", true, false)], false)); Assert.Single(result.Candidates); Assert.EndsWith("Adventure.exe", result.Candidates[0].SourcePath, StringComparison.OrdinalIgnoreCase); Assert.Equal(7, result.Progress.CandidatesDiscarded); Assert.Equal(result.Candidates.Count,result.Progress.CandidatesAccepted);
    }

    [Fact]
    public async Task SelectedFolderAndDefaultLocationModesRemainIsolated()
    {
        var context = await CreateAsync(); var manual = Path.Combine(temp, "Manual"); var habitual = Path.Combine(temp, "Habitual"); Directory.CreateDirectory(manual); Directory.CreateDirectory(habitual); File.Copy(Environment.ProcessPath!, Path.Combine(manual, "ManualGame.exe")); File.Copy(Environment.ProcessPath!, Path.Combine(habitual, "HabitualGame.exe"));
        var discovery = CreateDiscovery(context, [new(habitual, "Habitual controlada", true, false)]);
        var selected = await discovery.AnalyzeAsync(new DiscoveryRequest([new(manual, "Manual controlada", true, false)], false)); Assert.Single(selected.Candidates); Assert.StartsWith(manual, selected.Candidates[0].SourcePath, StringComparison.OrdinalIgnoreCase);
        var defaults = await discovery.AnalyzeAsync(new DiscoveryRequest([], true)); Assert.Single(defaults.Candidates); Assert.StartsWith(habitual, defaults.Candidates[0].SourcePath, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain(defaults.Candidates, value => value.SourcePath.StartsWith(manual, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SelectedFolderRecursionIsExplicitAndStaysInsideRoot()
    {
        var context = await CreateAsync(); var folder = Path.Combine(temp, "Recursive"); var child = Path.Combine(folder, "Child"); Directory.CreateDirectory(child); File.Copy(Environment.ProcessPath!, Path.Combine(folder, "RootGame.exe")); File.Copy(Environment.ProcessPath!, Path.Combine(child, "NestedGame.exe")); var discovery = CreateDiscovery(context);
        var flat = await discovery.AnalyzeAsync(new DiscoveryRequest([new(folder, "Manual", true, false)], false)); Assert.Single(flat.Candidates); Assert.DoesNotContain(flat.Candidates, value => value.SourcePath.Contains("NestedGame", StringComparison.OrdinalIgnoreCase));
        var recursive = await discovery.AnalyzeAsync(new DiscoveryRequest([new(folder, "Manual", true, true)], false)); Assert.Equal(2, recursive.Candidates.Count); Assert.Contains(recursive.Candidates, value => value.SourcePath.StartsWith(child, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task NewAnalysisReturnsFreshResultsWithoutAccumulation()
    {
        var context = await CreateAsync(); var first = Path.Combine(temp, "First"); var second = Path.Combine(temp, "Second"); Directory.CreateDirectory(first); Directory.CreateDirectory(second); File.Copy(Environment.ProcessPath!, Path.Combine(first, "FirstGame.exe")); File.Copy(Environment.ProcessPath!, Path.Combine(second, "SecondGame.exe")); var discovery = CreateDiscovery(context);
        Assert.Single((await discovery.AnalyzeAsync(new DiscoveryRequest([new(first, "Primera", true, false)], false))).Candidates);
        var replacement = await discovery.AnalyzeAsync(new DiscoveryRequest([new(second, "Segunda", true, false)], false)); Assert.Single(replacement.Candidates); Assert.Contains("SecondGame", replacement.Candidates[0].SourcePath, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain(replacement.Candidates, value => value.SourcePath.Contains("FirstGame", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task BatCmdRemainConfigurableAndUnsupportedDocumentsAreDiscarded()
    {
        var context = await CreateAsync(); var folder = Path.Combine(temp, "Types"); Directory.CreateDirectory(folder); File.Copy(Environment.ProcessPath!, Path.Combine(folder, "SafeGame.exe")); foreach(var name in new[]{"unsafe.bat","unsafe.cmd","website.url","settings.ini","library.dll","metadata.json","notes.txt"}) await File.WriteAllTextAsync(Path.Combine(folder,name),"not a game"); Directory.CreateDirectory(Path.Combine(folder,"NotACandidate"));
        var result = await CreateDiscovery(context).AnalyzeAsync(new DiscoveryRequest([new(folder, "Tipos", true, false)], false)); Assert.Equal(3,result.Candidates.Count); Assert.Equal(5, result.Progress.TypesDiscarded); Assert.Equal(3,result.Progress.CandidatesAccepted); Assert.Equal(result.Candidates.Count,result.Progress.CandidatesAccepted); Assert.All(result.Candidates,value=>Assert.Contains(Path.GetExtension(value.SourcePath),new[]{".exe",".lnk",".bat",".cmd"},StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MainExecutableIsPrioritizedWithinSameGameFolder()
    {
        var context = await CreateAsync(); var folder = Path.Combine(temp,"SpaceQuest"); Directory.CreateDirectory(folder); File.Copy(Environment.ProcessPath!,Path.Combine(folder,"Renderer.exe")); File.Copy(Environment.ProcessPath!,Path.Combine(folder,"SpaceQuest.exe"));
        var result=await CreateDiscovery(context).AnalyzeAsync(new DiscoveryRequest([new(folder,"Prioridad",true,false)],false)); Assert.Equal(2,result.Candidates.Count); Assert.EndsWith("SpaceQuest.exe",result.Candidates[0].SourcePath,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ShortcutAndItsTargetAreCountedOnce()
    {
        if (!OperatingSystem.IsWindows()) return; var context = await CreateAsync(); var folder = Path.Combine(temp, "Dedup"); Directory.CreateDirectory(folder); var target = Path.Combine(folder, "LinkedGame.exe"); File.Copy(Environment.ProcessPath!, target); CreateShortcut(Path.Combine(folder, "LinkedGame.lnk"), target, null);
        var result = await CreateDiscovery(context).AnalyzeAsync(new DiscoveryRequest([new(folder, "Deduplicación", true, false)], false)); Assert.Single(result.Candidates); Assert.Equal(1, result.Progress.DuplicatesDiscarded); Assert.Equal(1, result.Progress.CandidatesAccepted);
    }

    [Fact]
    public async Task GeneralUtilitiesNeverReceiveHighConfidence()
    {
        var context = await CreateAsync(); var folder = Path.Combine(temp, "Confidence"); Directory.CreateDirectory(folder); foreach (var name in new[] { "Arduino IDE.exe", "Fusion.exe", "AdventureGame.exe" }) File.Copy(Environment.ProcessPath!, Path.Combine(folder, name));
        var result = await CreateDiscovery(context).AnalyzeAsync(new DiscoveryRequest([new(folder, "Clasificación", true, false)], false)); var arduino = Assert.Single(result.Candidates, value => value.SourcePath.Contains("Arduino", StringComparison.OrdinalIgnoreCase)); var fusion = Assert.Single(result.Candidates, value => value.SourcePath.Contains("Fusion", StringComparison.OrdinalIgnoreCase)); Assert.Equal(CandidateConfidence.Low, arduino.Confidence); Assert.Equal(CandidateConfidence.Low, fusion.Confidence); Assert.False(arduino.IsSelected); Assert.False(fusion.IsSelected); Assert.Equal(CandidateConfidence.High, Assert.Single(result.Candidates, value => value.SourcePath.Contains("AdventureGame", StringComparison.OrdinalIgnoreCase)).Confidence);
    }

    [Fact]
    public async Task DuplicateCanUseExistingOrBeImportedAsAnotherEdition()
    {
        var context = await CreateAsync(); var existing = new Game { Name = "Nebula", LaunchUri = "gamesync://nebula" }; await context.Library.SaveAsync(existing, new GameInstallation { IsInstalled = false, LaunchUri = existing.LaunchUri }); var discovery = CreateDiscovery(context); var duplicate = await discovery.InspectManualAsync("gamesync://nebula");
        var byName = new GameCandidate { SuggestedName = "Nebula", SourcePath = "edition://one", ResolvedTarget = "edition://one", Kind = LaunchTargetKind.Uri, Confidence = CandidateConfidence.High, IsSelected = true, DuplicateGameId = existing.Id, IsAlreadyRegistered = true, DuplicateResolution = DuplicateResolution.UseExisting };
        var associated = await context.Library.ImportCandidatesAsync([byName]); Assert.Equal(1, associated.InstallationsCreated); Assert.Equal(1, await context.Games.CountAsync());
        byName.SourcePath = byName.ResolvedTarget = "edition://two"; byName.DuplicateResolution = DuplicateResolution.AddSeparate; var edition = await context.Library.ImportCandidatesAsync([byName]); Assert.Equal(1, edition.GamesCreated); Assert.Equal(2, await context.Games.CountAsync()); Assert.NotNull(duplicate.DuplicateGameId);
    }

    [Fact]
    public async Task CandidateImportRollsBackFailureAndContinues()
    {
        var context = await CreateAsync(); var invalid = new GameCandidate { SuggestedName = null!, SourcePath = "bad://", ResolvedTarget = "bad://", Kind = LaunchTargetKind.Uri, Confidence = CandidateConfidence.High, IsSelected = true }; var valid = new GameCandidate { SuggestedName = "Valid", SourcePath = "ok://", ResolvedTarget = "ok://", Kind = LaunchTargetKind.Uri, Confidence = CandidateConfidence.High, IsSelected = true };
        var result = await context.Library.ImportCandidatesAsync([invalid, valid]); Assert.Single(result.Errors); Assert.Equal(1, result.GamesCreated); Assert.Equal("Valid", Assert.Single(await context.Games.GetAllAsync()).Name);
    }

    [Fact]
    public async Task DemoAndNormalKeepDatabaseAssetsAuditAndDeviceSeparate()
    {
        var normal = await CreateAsync(false); var demo = await CreateAsync(true); Assert.NotEqual(normal.Paths.DatabasePath, demo.Paths.DatabasePath); Assert.NotEqual(normal.Paths.LibraryAssetsDirectory, demo.Paths.LibraryAssetsDirectory); Assert.NotEqual(normal.Paths.CurrentDeviceId, demo.Paths.CurrentDeviceId); await normal.Library.SaveAsync(new Game { Name = "Normal" }, null); Assert.Empty(await demo.Games.GetAllAsync());
    }

    [Fact]
    public async Task LibraryOperationsKeepAuditHashChainValid()
    {
        var context = await CreateAsync(); var game = new Game { Name = "Audit" }; await context.Library.SaveAsync(game, new GameInstallation { IsInstalled = true }); await context.Library.SetFavoriteAsync(game.Id, true); await context.Library.RemoveFromLibraryAsync(game.Id);
        var verification = await context.Audit.VerifyAsync(); Assert.True(verification.IsValid); var events = (await context.Audit.ReadAsync()).Select(value => value.EventType).ToArray(); Assert.Contains("GameAdded", events); Assert.Contains("FavoriteChanged", events); Assert.Contains("GameRemovedFromLibrary", events);
    }

    [Fact] public async Task ConsoleFavoriteWritesPreserveOrderAndPersistWithoutReload()
    {
        var context=await CreateAsync();var game=new Game{Name="Favorito consola aislado"};await context.Library.SaveAsync(game,null);
        WpfTestHost.Run(async()=>
        {
            var source=new SynCore.App.MainViewModel(true);typeof(SynCore.App.MainViewModel).GetField("library",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(source,context.Library);
            var item=new SynCore.App.LibraryGameItem(game,null);var first=source.PersistConsoleFavoriteAsync(item,true);var second=source.PersistConsoleFavoriteAsync(item,false);await Task.WhenAll(first,second);
            Assert.False((await new GameRepository(new SqliteDatabase(context.Paths)).GetAsync(game.Id))!.IsFavorite);
            await source.PersistConsoleFavoriteAsync(item,true);Assert.True((await new GameRepository(new SqliteDatabase(context.Paths)).GetAsync(game.Id))!.IsFavorite);
        });
    }
    [Fact] public async Task FavoritesPersistAndCanBeRemovedAfterRepositoryRecreation()
    {
        var context=await CreateAsync();var game=new Game{Name="Favorito de prueba"};await context.Library.SaveAsync(game,null);await context.Library.SetFavoriteAsync(game.Id,true);
        var reopened=new GameRepository(new SqliteDatabase(context.Paths));Assert.True((await reopened.GetAsync(game.Id))!.IsFavorite);
        await context.Library.SetFavoriteAsync(game.Id,false);Assert.False((await reopened.GetAsync(game.Id))!.IsFavorite);
    }
    private async Task<Context> CreateAsync(bool demo = false)
    {
        var root = Path.Combine(temp, demo ? "DemoRoot" : "NormalRoot"); var paths = new AppPaths(demo, root); var db = new SqliteDatabase(paths); await db.InitializeAsync(); var games = new GameRepository(db); var installations = new GameInstallationRepository(db); var categories = new CategoryRepository(db); var profiles = new SaveProfileRepository(db); var audit = new AuditTrailService(paths, db); var library = new LibraryService(games, installations, categories, profiles, new PathSafetyService(), audit, db, paths); return new(paths, db, games, installations, categories, profiles, audit, library);
    }

    private static GameDiscoveryService CreateDiscovery(Context context, IReadOnlyList<DiscoveryLocation>? defaults = null) => new(new ExecutableInspectionService(context.Paths), new WindowsShortcutInspectionService(), context.Games, context.Installations, context.Audit, context.Paths, defaults);
    private static async Task<object?> TableAsync(SqliteDatabase db, string name) { await using var connection = db.CreateConnection(); await connection.OpenAsync(); var command = connection.CreateCommand(); command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name=$name"; command.Parameters.AddWithValue("$name", name); return await command.ExecuteScalarAsync(); }

    [SupportedOSPlatform("windows")]
    private static void CreateShortcut(string shortcut, string target, string? arguments)
    {
        object value = new ShellLinkObject(); try { var shell = (IShellLinkW)value; shell.SetPath(target); if (arguments is not null) shell.SetArguments(arguments); ((IPersistFile)shell).Save(shortcut, true); } finally { if (Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value); }
    }

    private sealed record Context(AppPaths Paths, SqliteDatabase Database, GameRepository Games, GameInstallationRepository Installations, CategoryRepository Categories, SaveProfileRepository Profiles, AuditTrailService Audit, LibraryService Library);
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private sealed class ShellLinkObject { }
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int maxPath, out Win32FindData data, uint flags); void GetIDList(out IntPtr idList); void SetIDList(IntPtr idList); void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int maxName); void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name); void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int maxPath); void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory); void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int maxPath); void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments); void GetHotkey(out short hotkey); void SetHotkey(short hotkey); void GetShowCmd(out int showCommand); void SetShowCmd(int showCommand); void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int maxPath, out int iconIndex); void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex); void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved); void Resolve(IntPtr hwnd, uint flags); void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct Win32FindData { public uint Attributes; public FILETIME CreationTime, LastAccessTime, LastWriteTime; public uint FileSizeHigh, FileSizeLow, Reserved0, Reserved1; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string FileName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AlternateFileName; }
}
