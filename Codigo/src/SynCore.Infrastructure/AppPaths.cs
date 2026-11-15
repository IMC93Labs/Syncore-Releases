using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class AppPaths
{
    private const string TestModeVariable = "GAMESYNCHUB_TEST_MODE";
    private const string TestRootVariable = "GAMESYNCHUB_DATA_ROOT";
    private const string TestGoogleCredentialsVariable = "GSH_GOOGLE_CREDENTIALS_DIR";
    private const string DataRootArgument = "--data-root";
    private readonly string? isolatedTestRoot;

    public AppPaths(
        bool demo,
        string? localAppDataOverride = null,
        Func<string, string?>? environmentReader = null,
        Guid? deviceIdOverride = null,
        string? explicitDataRoot = null,
        Action<string>? explicitRootProbe = null)
    {
        IsDemo = demo;
        environmentReader ??= Environment.GetEnvironmentVariable;
        IsExplicitDataRoot = !string.IsNullOrWhiteSpace(explicitDataRoot);
        isolatedTestRoot = IsExplicitDataRoot || localAppDataOverride is not null ? null : ResolveIsolatedTestRoot(environmentReader);
        var local = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Root = IsExplicitDataRoot
            ? PrepareExplicitRoot(explicitDataRoot!, explicitRootProbe)
            : isolatedTestRoot is null
                ? Path.Combine(local, "SynCore", demo ? "Demo" : "")
                : Path.Combine(isolatedTestRoot, demo ? "Demo" : "Normal");
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root));
        IdentityRoot = OperatingSystem.IsWindows() ? Root.ToUpperInvariant() : Root;

        ConfigDirectory = IsExplicitDataRoot ? Path.Combine(Root, "Config") : Root;
        DataDirectory = IsExplicitDataRoot ? Path.Combine(Root, "Database") : Path.Combine(Root, "Data");
        CacheDirectory = IsExplicitDataRoot ? Path.Combine(Root, "Cache") : Root;
        OperationsDirectory = IsExplicitDataRoot ? Path.Combine(Root, "Operations") : Root;
        TempDirectory = IsExplicitDataRoot ? Path.Combine(Root, "Temp") : Path.Combine(Root, "Temp");
        MediaDirectory = IsExplicitDataRoot ? Path.Combine(Root, "Media") : Root;
        DatabasePath = Path.Combine(DataDirectory, LegacyGameSyncHubCompatibility.DatabaseFileName);
        AuditDirectory = IsExplicitDataRoot ? Path.Combine(Root, "Logs", "Audit") : Path.Combine(Root, "Audit");
        AuditPath = Path.Combine(AuditDirectory, "audit-trail.jsonl");
        LogsDirectory = Path.Combine(Root, "Logs");
        PreMigrationBackupDirectory = IsExplicitDataRoot ? Path.Combine(OperationsDirectory, "PreMigrationBackups") : Path.Combine(Root, "Backups", "PreMigration");
        LibraryAssetsDirectory = IsExplicitDataRoot ? Path.Combine(MediaDirectory, "LibraryAssets") : Path.Combine(Root, "LibraryAssets");
        MetadataCacheDirectory = IsExplicitDataRoot ? Path.Combine(CacheDirectory, "Metadata") : Path.Combine(Root, "MetadataCache");
        JunctionJournalDirectory = IsExplicitDataRoot ? Path.Combine(OperationsDirectory, "Junctions") : Path.Combine(Root, "JunctionOperations");
        SnapshotDirectory = IsExplicitDataRoot ? Path.Combine(CacheDirectory, "Snapshots") : Path.Combine(Root, "Snapshots");
        JunctionLockDirectory = IsExplicitDataRoot ? Path.Combine(OperationsDirectory, "Locks", "Junctions") : Path.Combine(Root, "Locks", "Junctions");
        SaveCacheDirectory = IsExplicitDataRoot ? Path.Combine(CacheDirectory, "Saves") : Path.Combine(Root, "SaveCache");
        SyncMetadataDirectory = IsExplicitDataRoot ? Path.Combine(ConfigDirectory, "Sync") : Path.Combine(Root, "Sync");
        SyncJournalDirectory = IsExplicitDataRoot ? Path.Combine(OperationsDirectory, "Sync") : Path.Combine(Root, "SyncOperations");
        SyncLockDirectory = IsExplicitDataRoot ? Path.Combine(OperationsDirectory, "Locks", "Sync") : Path.Combine(Root, "Locks", "Sync");
        CloudGamesDirectory = IsExplicitDataRoot ? Path.Combine(CacheDirectory, "CloudGames") : Path.Combine(Root, "CloudGames");
        CloudJournalDirectory = IsExplicitDataRoot ? Path.Combine(OperationsDirectory, "CloudJournals") : Path.Combine(Root, "CloudJournals");
        CloudPackageDirectory = IsExplicitDataRoot ? Path.Combine(CacheDirectory, "CloudPackages") : Path.Combine(Root, "CloudPackages");
        CloudLockDirectory = IsExplicitDataRoot ? Path.Combine(OperationsDirectory, "Locks", "Cloud") : Path.Combine(Root, "Locks", "Cloud");
        RemoteLibraryDirectory = IsExplicitDataRoot ? Path.Combine(ConfigDirectory, "RemoteLibrary") : Path.Combine(Root, "RemoteLibrary");
        RecoveryDirectory = IsExplicitDataRoot ? Path.Combine(OperationsDirectory, "Recovery", "ConfigureThisDevice") : Path.Combine(Root, "Recovery", "ConfigureThisDevice");
        GoogleCredentialsDirectory = IsExplicitDataRoot
            ? Path.Combine(Root, "OAuth")
            : IsIsolatedTestMode
                ? ResolveTestGoogleCredentials(environmentReader)
                : Path.Combine(Root, "Credentials");
        CurrentDeviceId = deviceIdOverride ?? CreateDeviceId(IsExplicitDataRoot ? $"{Environment.MachineName}|{IdentityRoot}|{(demo ? "Demo" : "Normal")}" : demo ? "GameSyncHub-Demo-Device" : Environment.MachineName);
    }

    public bool IsDemo { get; }
    public bool IsExplicitDataRoot { get; }
    public bool IsIsolatedTestMode => IsExplicitDataRoot || isolatedTestRoot is not null;
    public string ProfileType => IsExplicitDataRoot ? "Perfil de validación aislado" : IsDemo ? "Perfil Demo aislado" : "Perfil normal";
    public string Root { get; private set; }
    public string? LegacyDataRoot => IsExplicitDataRoot||isolatedTestRoot is not null?null:Path.Combine(IsDemo?Directory.GetParent(Root)!.Parent!.FullName:Path.GetDirectoryName(Root)!,LegacyGameSyncHubCompatibility.DataDirectoryName,IsDemo?"Demo":"");
    public string IdentityRoot { get; }
    public string ConfigDirectory { get; }
    public string DataDirectory { get; }
    public string CacheDirectory { get; }
    public string OperationsDirectory { get; }
    public string TempDirectory { get; }
    public string MediaDirectory { get; }
    public string DatabasePath { get; }
    public string AuditDirectory { get; }
    public string AuditPath { get; }
    public string LogsDirectory { get; }
    public string PreMigrationBackupDirectory { get; }
    public string LibraryAssetsDirectory { get; }
    public string MetadataCacheDirectory { get; }
    public string JunctionJournalDirectory { get; }
    public string SnapshotDirectory { get; }
    public string JunctionLockDirectory { get; }
    public string SaveCacheDirectory { get; }
    public string SyncMetadataDirectory { get; }
    public string SyncJournalDirectory { get; }
    public string SyncLockDirectory { get; }
    public string CloudGamesDirectory { get; }
    public string CloudJournalDirectory { get; }
    public string CloudPackageDirectory { get; }
    public string CloudLockDirectory { get; }
    public string RemoteLibraryDirectory { get; }
    public string RecoveryDirectory { get; }
    public string GoogleCredentialsDirectory { get; }
    public Guid CurrentDeviceId { get; }

    public static AppPaths FromArguments(bool demo, IReadOnlyList<string> arguments, Func<string, string?>? environmentReader = null, Action<string>? explicitRootProbe = null)
        => new(demo, environmentReader: environmentReader, explicitDataRoot: GetExplicitDataRoot(arguments), explicitRootProbe: explicitRootProbe);

    public static string? GetExplicitDataRoot(IReadOnlyList<string> arguments)
    {
        string? value = null;
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            string? candidate = null;
            if (argument.Equals(DataRootArgument, StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 >= arguments.Count || arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
                    throw DataRootError("Falta la ruta después de --data-root.");
                candidate = arguments[++index];
            }
            else if (argument.StartsWith(DataRootArgument + "=", StringComparison.OrdinalIgnoreCase))
            {
                candidate = argument[(DataRootArgument.Length + 1)..];
            }
            if (candidate is null) continue;
            if (value is not null) throw DataRootError("--data-root solo puede indicarse una vez.");
            if (string.IsNullOrWhiteSpace(candidate)) throw DataRootError("La ruta está vacía.");
            value = candidate;
        }
        return value;
    }

    public static bool IsDemoLaunch(IEnumerable<string> arguments) => arguments.Any(value => value.Equals("--demo", StringComparison.OrdinalIgnoreCase));
    public static bool IsDemoResetRequested(IEnumerable<string> arguments) => arguments.Any(value => value.Equals("--reset-demo", StringComparison.OrdinalIgnoreCase));
    public static int? GetParentProcessToWaitFor(IReadOnlyList<string> arguments)
    {
        var index = Array.FindIndex(arguments.ToArray(), value => value.Equals("--wait-for-pid", StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < arguments.Count && int.TryParse(arguments[index + 1], out var processId) && processId > 0 ? processId : null;
    }

    public void EnsureDirectories()
    {
        foreach (var directory in new[]
        {
            Root, ConfigDirectory, DataDirectory, CacheDirectory, LogsDirectory, OperationsDirectory, TempDirectory, MediaDirectory,
            AuditDirectory, GoogleCredentialsDirectory, LibraryAssetsDirectory, MetadataCacheDirectory, JunctionJournalDirectory, SnapshotDirectory,
            JunctionLockDirectory, SaveCacheDirectory, SyncMetadataDirectory, SyncJournalDirectory, SyncLockDirectory,
            CloudGamesDirectory, CloudJournalDirectory, CloudPackageDirectory, CloudLockDirectory, RemoteLibraryDirectory, RecoveryDirectory
        }) Directory.CreateDirectory(directory);
    }

    // Keep the legacy tree intact: existing junctions and durable operations may still
    // contain absolute paths into it. New work uses only this instance's Root.
    public void MigrateLegacyDataRoot()
    {
        if(IsExplicitDataRoot||isolatedTestRoot is not null)return;
        var legacy=LegacyDataRoot!;
        if(!Directory.Exists(legacy))return;
        var marker=Path.Combine(Root,".legacy-data-copied");
        if(File.Exists(marker))return;
        var pendingMarker=Path.Combine(Root,".legacy-data-copying");
        if(File.Exists(DatabasePath)&&!File.Exists(pendingMarker))return; // An independent SynCore profile already exists.
        if((File.GetAttributes(legacy)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("La raíz antigua es un enlace; no se migrará automáticamente.");
        Directory.CreateDirectory(Root);
        if(!File.Exists(pendingMarker))File.WriteAllText(pendingMarker,"Copying legacy data; safe to resume");
        CopyLegacyDirectory(legacy,legacy,Root);
        var pending=marker+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(pending,"GameSyncHub -> SynCore; original preserved");File.Move(pending,marker,false);File.Delete(pendingMarker);}
        finally{if(File.Exists(pending))File.Delete(pending);}
    }

    private static void CopyLegacyDirectory(string source,string legacyRoot,string newRoot)
    {
        foreach(var entry in Directory.EnumerateFileSystemEntries(source))
        {
            if((File.GetAttributes(entry)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("La raíz antigua contiene un enlace; no se copiará automáticamente.");
            var relative=Path.GetRelativePath(legacyRoot,entry);
            // The new startup diagnostic may already exist before migration. Preserve
            // old logs separately without replacing the current session's log.
            var mapped=relative.Equals("Logs",StringComparison.OrdinalIgnoreCase)?"LegacyLogs":relative.StartsWith("Logs"+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)?Path.Combine("LegacyLogs",relative[5..]):relative;
            var target=Path.Combine(newRoot,mapped);
            if(Directory.Exists(entry)){Directory.CreateDirectory(target);CopyLegacyDirectory(entry,legacyRoot,newRoot);continue;}
            if(!File.Exists(entry))throw new IOException("Un elemento antiguo cambió durante la migración.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if(File.Exists(target))
            {
                if(new FileInfo(entry).Length!=new FileInfo(target).Length||!FileHash(entry).AsSpan().SequenceEqual(FileHash(target)))
                    throw new InvalidDataException("Hay datos distintos en la raíz nueva; no se sobrescribirán.");
                continue;
            }
            var temporary=target+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using(var input=File.OpenRead(entry))using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.WriteThrough)){input.CopyTo(output);output.Flush(true);}
                if(!FileHash(entry).AsSpan().SequenceEqual(FileHash(temporary)))throw new IOException("La copia antigua cambió durante la migración.");
                File.Move(temporary,target,false);
            }
            finally{if(File.Exists(temporary))File.Delete(temporary);}
        }
    }

    private static byte[] FileHash(string path){using var file=File.OpenRead(path);return System.Security.Cryptography.SHA256.HashData(file);}

    public void ResetDemoData()
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root));
        if (IsExplicitDataRoot)
        {
            if (!IsDemo) throw new InvalidOperationException("Solo se puede restablecer un perfil explícito en modo Demo.");
            if (Directory.Exists(root)) Directory.Delete(root, true);
            return;
        }
        var directory = new DirectoryInfo(root);
        var expectedParent = isolatedTestRoot is null ? "SynCore" : new DirectoryInfo(isolatedTestRoot).Name;
        if (!IsDemo || !directory.Name.Equals("Demo", StringComparison.OrdinalIgnoreCase) || directory.Parent is null || !directory.Parent.Name.Equals(expectedParent, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Solo se puede restablecer la raíz controlada de Demo.");
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    private static string PrepareExplicitRoot(string configured, Action<string>? probe)
    {
        try
        {
            if (!Path.IsPathFullyQualified(configured)) throw new InvalidDataException("La ruta debe ser absoluta.");
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
            if (string.Equals(root, Path.TrimEndingDirectorySeparator(Path.GetPathRoot(root) ?? ""), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("No se permite usar la raíz completa de una unidad.");
            if (File.Exists(root)) throw new InvalidDataException("La ruta indicada es un archivo.");
            Directory.CreateDirectory(root);
            (probe ?? VerifyReadWrite)(root);
            return root;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            throw DataRootError(ex.Message, ex);
        }
    }

    private static void VerifyReadWrite(string root)
    {
        var probe = Path.Combine(root, $".syncore-profile-probe-{Guid.NewGuid():N}.tmp");
        var expected = Guid.NewGuid().ToByteArray();
        try
        {
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(expected);
                stream.Flush(true);
                stream.Position = 0;
                var actual = new byte[expected.Length];
                stream.ReadExactly(actual);
                if (!actual.AsSpan().SequenceEqual(expected)) throw new IOException("La comprobación de lectura no coincide.");
            }
        }
        finally
        {
            if (File.Exists(probe)) File.Delete(probe);
        }
    }

    private static InvalidOperationException DataRootError(string detail, Exception? inner = null)
        => new($"No se puede utilizar el perfil de datos indicado. SYNCORE no continuará para evitar mezclar configuraciones. {detail}", inner);

    private static string? ResolveIsolatedTestRoot(Func<string, string?> readEnvironment)
    {
        if (!string.Equals(readEnvironment(TestModeVariable), "1", StringComparison.Ordinal)) return null;
        var configured = readEnvironment(TestRootVariable);
        if (string.IsNullOrWhiteSpace(configured) || !Path.IsPathFullyQualified(configured)) throw new InvalidOperationException($"{TestRootVariable} debe ser una ruta absoluta en modo de pruebas.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
        var allowed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(@"C:\GameSyncHub_Test"));
        if (!root.Equals(allowed, StringComparison.OrdinalIgnoreCase) && !root.StartsWith(allowed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{TestRootVariable} debe permanecer dentro de {allowed}.");
        return root;
    }

    private static string ResolveTestGoogleCredentials(Func<string, string?> readEnvironment)
    {
        var configured = readEnvironment(TestGoogleCredentialsVariable); if (string.IsNullOrWhiteSpace(configured)) return @"C:\GameSyncHub_Test\GoogleDrive\Credentials";
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured)); var allowed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(@"C:\GameSyncHub_Test"));
        if (!full.StartsWith(allowed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"{TestGoogleCredentialsVariable} debe permanecer dentro de {allowed}.");
        return full;
    }

    private static Guid CreateDeviceId(string value)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value));
        return new Guid(bytes.AsSpan(0, 16));
    }
}
