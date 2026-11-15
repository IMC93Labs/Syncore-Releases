using SynCore.Core;
using System.Runtime.InteropServices;
using System.Text;

namespace SynCore.Infrastructure;

public sealed class GameDiscoveryService(
    IExecutableInspectionService executables,
    IShortcutInspectionService shortcuts,
    IGameRepository games,
    IGameInstallationRepository installations,
    IAuditTrailService audit,
    AppPaths paths,
    IReadOnlyList<DiscoveryLocation>? defaultLocationsOverride = null,
    ILaunchTargetResolver? launchTargets = null) : IGameDiscoveryService
{
    private static readonly string[] IgnoredTokens = ["uninstall", "unins", "setup", "installer", "crashreporter", "crashhandler", "updater", "update", "helper", "support", "redistributable", "redist", "vc_redist", "dxsetup", "ue4prereq", "unitycrashhandler", "shadercompileworker", "unrealpak", "configurator", "configuration tool", "diagnostic tool"];
    private static readonly string[] UtilityTokens = ["appdata", "arduino", "fusion", "visual studio", "vscode", "powershell", "terminal", "command prompt", "developer", "development", "compiler", "sdk", "python", "node.js"];
    private static readonly string[] GameTokens = ["game", "play", "adventure", "racer", "odyssey", "steam", "gog", "epic"];

    public IReadOnlyList<DiscoveryLocation> GetDefaultLocations()
    {
        if (defaultLocationsOverride is not null) return defaultLocationsOverride;
        var values = new[]
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Escritorio del usuario"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Escritorio público"),
            (Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Menú Inicio del usuario"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Menú Inicio común")
        };
        return values.Where(value => !string.IsNullOrWhiteSpace(value.Item1) && Directory.Exists(value.Item1))
            .Select(value => new DiscoveryLocation(value.Item1, value.Item2, true, true))
            .DistinctBy(value => Path.GetFullPath(value.Path), StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<GameCandidate> InspectManualAsync(string pathOrUri, CancellationToken ct = default)
    {
        if (Uri.TryCreate(pathOrUri, UriKind.Absolute, out var uri) && !uri.IsFile)
            return await CompleteDuplicateAsync(new GameCandidate { SuggestedName = uri.Scheme, SourcePath = pathOrUri, ResolvedTarget = pathOrUri, Kind = LaunchTargetKind.Uri, DetectionSource = "Manual URI", Confidence = CandidateConfidence.Medium, ConfidenceReasons = ["URI introducida manualmente."] }, ct);
        var path = Path.GetFullPath(pathOrUri);
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return await FromExecutableAsync(path, "Manual EXE", ct);
        if(new[]{".lnk",".bat",".cmd"}.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase))return await FromLauncherAsync(path,"Manual launcher",ct);
        return new GameCandidate { SuggestedName = Path.GetFileNameWithoutExtension(path), SourcePath = path, Kind = LaunchTargetKind.Manual, DetectionSource = "Manual", Confidence = CandidateConfidence.Low, Warnings = ["No se reconoce como EXE, LNK, BAT, CMD o URI."] };
    }

    public async Task<DiscoveryResult> AnalyzeAsync(DiscoveryRequest request, IProgress<DiscoveryProgress>? progress = null, CancellationToken ct = default)
    {
        var candidates = new List<GameCandidate>();
        var warnings = new List<string>();
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var locations = request.IncludeDefaultLocations ? GetDefaultLocations().Concat(request.Locations) : request.Locations;
        var unique = locations.GroupBy(value => Path.GetFullPath(value.Path), StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToArray();
        var state = new DiscoveryProgress(0, 0, 0, 0, 0, "");
        var mode = request.IncludeDefaultLocations ? "Ubicaciones habituales" : "Carpeta seleccionada";
        if (ct.IsCancellationRequested)
        {
            await audit.AppendAsync(new AuditEntry { EventType = "GameAnalysisCancelled", Operation = "AnalyzeAuthorizedLocations", Result = "Cancelled", Message = "Análisis cancelado antes de leer ubicaciones." }, CancellationToken.None);
            return new(candidates, warnings, state, true);
        }
        await audit.AppendAsync(new AuditEntry { EventType = "GameAnalysisStarted", Operation = "AnalyzeAuthorizedLocations", Result = "Started", Message = $"Modo={mode}; ubicaciones={unique.Length}; recursivo={unique.Any(value => value.Recursive)}." }, ct);
        try
        {
            foreach (var location in unique)
            {
                ct.ThrowIfCancellationRequested();
                if (!IsAuthorized(location, out var reason))
                {
                    warnings.Add($"{location.Source}: {reason}");
                    state = state with { Errors = state.Errors + 1, CurrentLocation = location.Source };
                    progress?.Report(state);
                    continue;
                }
                await audit.AppendAsync(new AuditEntry { EventType = "DiscoveryLocationAuthorized", Operation = "ReadOnlyScan", Result = "Allowed", Message = $"Ubicación autorizada: {location.Source}." }, ct);
                foreach (var file in EnumerateFiles(location, request.MaxDepth, request.MaxFiles, warnings, ct))
                {
                    ct.ThrowIfCancellationRequested();
                    state = state with { FilesFound = state.FilesFound + 1, CurrentLocation = location.Source };
                    var extension = Path.GetExtension(file);
                    if (!new[]{".exe",".lnk",".bat",".cmd"}.Contains(extension,StringComparer.OrdinalIgnoreCase))
                    {
                        state = state with { TypesDiscarded = state.TypesDiscarded + 1, CandidatesDiscarded = state.CandidatesDiscarded + 1 };
                        progress?.Report(state);
                        continue;
                    }
                    try
                    {
                        var candidate=extension.Equals(".exe",StringComparison.OrdinalIgnoreCase)?await FromExecutableAsync(file,location.Source,ct):await FromLauncherAsync(file,location.Source,ct);
                        if (candidate.Confidence == CandidateConfidence.Ignored)
                            state = state with { CandidatesDiscarded = state.CandidatesDiscarded + 1 };
                        else if (!identities.Add(CandidateIdentity(candidate)))
                            state = state with { CandidatesDiscarded = state.CandidatesDiscarded + 1, DuplicatesDiscarded = state.DuplicatesDiscarded + 1 };
                        else
                        {
                            candidates.Add(candidate);
                            state = state with { CandidatesAccepted = state.CandidatesAccepted + 1 };
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
                    {
                        warnings.Add($"{location.Source}: {ex.Message}");
                        state = state with { Errors = state.Errors + 1 };
                    }
                    progress?.Report(state);
                }
                state = state with { LocationsReviewed = state.LocationsReviewed + 1, CurrentLocation = location.Source };
                progress?.Report(state);
            }
            var ordered = candidates.OrderByDescending(candidate => candidate.Confidence).ThenByDescending(MainExecutableRank).ThenBy(candidate => candidate.SuggestedName, StringComparer.CurrentCultureIgnoreCase).ToArray();
            await audit.AppendAsync(new AuditEntry { EventType = "GameCandidatesFound", Operation = "AnalyzeAuthorizedLocations", Result = "Completed", Message = $"Modo={mode}; archivos={state.FilesFound}; tiposDescartados={state.TypesDiscarded}; duplicadosDescartados={state.DuplicatesDiscarded}; candidatos={ordered.Length}; errores={state.Errors}." }, ct);
            return new(ordered, warnings, state, false);
        }
        catch (OperationCanceledException)
        {
            await audit.AppendAsync(new AuditEntry { EventType = "GameAnalysisCancelled", Operation = "AnalyzeAuthorizedLocations", Result = "Cancelled", Message = $"Análisis cancelado tras revisar {state.LocationsReviewed} ubicaciones." }, CancellationToken.None);
            return new(candidates, warnings, state, true);
        }
    }

    private async Task<GameCandidate> FromExecutableAsync(string path, string source, CancellationToken ct)
    {
        var info = await executables.InspectAsync(path, null, ct);
        var candidate = new GameCandidate { SuggestedName = GameNameNormalizer.Normalize(info.SuggestedName), SourcePath = path, ResolvedTarget = path,LaunchPath=path,ResolvedExecutablePath=path, Kind = LaunchTargetKind.Executable, WorkingDirectory = info.WorkingDirectory, IconPath = info.IconPath, DetectionSource = source, MainProcessName = info.MainProcessName, ProductName=info.ProductName, FileDescription=info.FileDescription, CompanyName=info.CompanyName, ProductVersion=info.ProductVersion, Warnings = info.Warnings.ToList() };
        Classify(candidate, info.Success, info.ProductName, info.FileDescription, info.IsSuspicious || info.IsBlocked);
        if (info.IsBlocked) { candidate.Confidence = CandidateConfidence.Ignored; candidate.IsIgnored = true; candidate.IsSelected = false; }
        if (candidate.Confidence != CandidateConfidence.Ignored && info.Success)
            candidate.IconPath = (await executables.InspectAsync(path, candidate.Id, ct)).IconPath;
        return await CompleteDuplicateAsync(candidate, ct);
    }

    private async Task<GameCandidate> FromLauncherAsync(string path,string source,CancellationToken ct)
    {
        if(Path.GetExtension(path).Equals(".lnk",StringComparison.OrdinalIgnoreCase)){var shortcut=await shortcuts.InspectAsync(path,ct);if(shortcut.TargetKind==LaunchTargetKind.Uri)return await FromShortcutAsync(path,source,ct);}
        var resolution=await (launchTargets??new LaunchTargetResolver(shortcuts)).ResolveAsync(path,ct);var resolved=ValidResolvedExecutable(resolution.ResolvedExecutablePath);var shortcutIcon=NormalizeIconLocation(resolution.IconLocation);ExecutableInspectionResult? target=null;if(resolved is not null)target=await executables.InspectAsync(resolved,null,ct);var candidate=new GameCandidate{SuggestedName=GameNameNormalizer.Normalize(target?.SuggestedName??Path.GetFileNameWithoutExtension(path)),SourcePath=path,ResolvedTarget=resolved??path,LaunchPath=path,ResolvedExecutablePath=resolved,Kind=Path.GetExtension(path).Equals(".lnk",StringComparison.OrdinalIgnoreCase)?LaunchTargetKind.Shortcut:LaunchTargetKind.Script,Arguments=resolution.Arguments,WorkingDirectory=resolution.WorkingDirectory,IconPath=shortcutIcon,DetectionSource=source,MainProcessName=target?.MainProcessName,ProductName=target?.ProductName,FileDescription=target?.FileDescription,CompanyName=target?.CompanyName,ProductVersion=target?.ProductVersion,Warnings=resolution.Warnings.Concat(target?.Warnings??[]).Distinct().ToList()};
        Classify(candidate,resolved is not null&&target?.Success==true,target?.ProductName,target?.FileDescription,resolution.IsComplex||target?.IsSuspicious==true||target?.IsBlocked==true);if(resolved is null){candidate.Confidence=CandidateConfidence.Low;candidate.IsIgnored=false;candidate.Warnings.Add("Se conservará el launcher y podrás configurar la ficha manualmente.");}if(target?.Success==true&&resolved is not null){var preferred=await ExtractShortcutIconAsync(shortcutIcon,candidate.Id,ct);candidate.IconPath=preferred??(await executables.InspectAsync(resolved,candidate.Id,ct)).IconPath??candidate.IconPath;}return await CompleteDuplicateAsync(candidate,ct);
    }

    private static string? ValidResolvedExecutable(string? path)=>!string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path)&&Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(path)?Path.GetFullPath(path):null;
    private async Task<string?> ExtractShortcutIconAsync(string? path,Guid gameId,CancellationToken ct){if(string.IsNullOrWhiteSpace(path))return null;if(!Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase))return path;return (await executables.InspectAsync(path,gameId,ct)).IconPath;}

    private async Task<GameCandidate> FromShortcutAsync(string path, string source, CancellationToken ct)
    {
        var info = await shortcuts.InspectAsync(path, ct);
        var name = Path.GetFileNameWithoutExtension(path);
        var resolved = info.TargetKind == LaunchTargetKind.Uri ? ResolveUri(info.TargetPath, info.Arguments) : info.TargetPath;
        var candidate = new GameCandidate { SuggestedName = name, SourcePath = path, ResolvedTarget = resolved, Kind = info.TargetKind == LaunchTargetKind.Uri ? LaunchTargetKind.Uri : LaunchTargetKind.Shortcut, Arguments = info.TargetKind == LaunchTargetKind.Uri && resolved == info.Arguments ? null : info.Arguments, WorkingDirectory = info.WorkingDirectory, IconPath = NormalizeIconLocation(info.IconLocation), DetectionSource = source, MainProcessName = info.TargetPath?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true ? Path.GetFileNameWithoutExtension(info.TargetPath) : null, Warnings = info.Warnings.ToList() };
        if (resolved?.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) == true || resolved?.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) == true)
        {
            candidate.Confidence = CandidateConfidence.Ignored; candidate.IsIgnored = true; candidate.Warnings.Add("El acceso directo apunta a un script BAT/CMD, excluido de la detección segura."); return candidate;
        }
        ExecutableInspectionResult? target = null;
        if (info.Success && resolved?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true && File.Exists(resolved))
        {
            target = await executables.InspectAsync(resolved, null, ct); candidate.Warnings.AddRange(target.Warnings);
        }
        if (candidate.Kind == LaunchTargetKind.Uri)
        {
            candidate.Confidence = info.Success ? CandidateConfidence.Medium : CandidateConfidence.Low;
            candidate.ConfidenceReasons.Add("Protocolo localizado en un acceso directo autorizado; requiere revisión.");
        }
        else Classify(candidate, info.Success && (target?.Success ?? true), target?.ProductName, target?.FileDescription ?? info.Description, info.IsBroken || (target?.IsSuspicious ?? false) || (target?.IsBlocked ?? false));
        if (candidate.Confidence != CandidateConfidence.Ignored && target?.Success == true && resolved is not null)
            candidate.IconPath = (await executables.InspectAsync(resolved, candidate.Id, ct)).IconPath ?? candidate.IconPath;
        return await CompleteDuplicateAsync(candidate, ct);
    }

    private static string? ResolveUri(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value) && Uri.TryCreate(value.Trim(' ', '"'), UriKind.Absolute, out var uri) && !uri.IsFile)?.Trim(' ', '"');

    private static string? NormalizeIconLocation(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
        var separator = path.LastIndexOf(',');
        if (separator > 1 && int.TryParse(path[(separator + 1)..].Trim(), out _)) path = path[..separator].Trim().Trim('"');
        return File.Exists(path) ? path : null;
    }

    private static void Classify(GameCandidate candidate, bool valid, string? productName, string? description, bool suspicious)
    {
        var combined = string.Join(' ', candidate.SuggestedName, Path.GetFileName(candidate.ResolvedTarget), productName, description);
        if (IgnoredTokens.Any(token => combined.Contains(token, StringComparison.OrdinalIgnoreCase)))
        {
            candidate.Confidence = CandidateConfidence.Ignored; candidate.ConfidenceReasons.Add("Nombre o metadatos asociados a instalador, updater, helper o desinstalador."); candidate.IsIgnored = true; return;
        }
        if (UtilityTokens.Any(token => combined.Contains(token, StringComparison.OrdinalIgnoreCase)))
        {
            candidate.Confidence = CandidateConfidence.Low; candidate.ConfidenceReasons.Add("Aplicación no identificada, herramienta o utilidad probable."); candidate.Warnings.Add("Posible utilidad o herramienta general; no se seleccionará automáticamente como juego."); return;
        }
        if (!valid || suspicious)
        {
            candidate.Confidence = CandidateConfidence.Low; candidate.ConfidenceReasons.Add("Destino roto o con advertencias relevantes."); return;
        }
        var score = 0;
        var gameSignal = GameTokens.Any(token => combined.Contains(token, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(productName)) { score += 2; candidate.ConfidenceReasons.Add("Metadatos de producto disponibles."); }
        if (!string.IsNullOrWhiteSpace(description)) score++;
        if (candidate.Kind == LaunchTargetKind.Shortcut) { score++; candidate.ConfidenceReasons.Add("Acceso directo localizado en una fuente autorizada."); }
        if (!string.IsNullOrWhiteSpace(candidate.IconPath)) score++;
        if (!string.IsNullOrWhiteSpace(candidate.ResolvedTarget) && File.Exists(candidate.ResolvedTarget)) { score++; candidate.ConfidenceReasons.Add("Destino existente."); }
        if (gameSignal) { score += 2; candidate.ConfidenceReasons.Add("Nombre o metadatos contienen señales coherentes de juego."); }
        candidate.Confidence = score >= 5 && gameSignal ? CandidateConfidence.High : score >= 2 ? CandidateConfidence.Medium : CandidateConfidence.Low;
        candidate.IsSelected = candidate.Confidence == CandidateConfidence.High;
    }

    private static int MainExecutableRank(GameCandidate candidate)
    {
        var target = candidate.ResolvedTarget ?? candidate.SourcePath;
        var executable = NormalizeName(Path.GetFileNameWithoutExtension(target));
        var folder = NormalizeName(Path.GetFileName(Path.GetDirectoryName(target) ?? ""));
        if (executable.Length > 0 && executable == folder) return 3;
        if (folder.Length > 2 && (executable.Contains(folder, StringComparison.Ordinal) || folder.Contains(executable, StringComparison.Ordinal))) return 2;
        return GameTokens.Any(token => executable.Contains(NormalizeName(token), StringComparison.Ordinal)) ? 1 : 0;
    }

    private async Task<GameCandidate> CompleteDuplicateAsync(GameCandidate candidate, CancellationToken ct)
    {
        var allGames = (await games.GetAllAsync(ct)).Where(value=>value.RemoteContentDeletedUtc is null).ToArray(); var allInstallations = await installations.GetAllAsync(ct); string? normalizedTarget = Normalize(candidate.ResolvedTarget); string? normalizedSource = Normalize(candidate.SourcePath);
        bool SameExecutable(Guid gameId)=>normalizedTarget is not null&&(allGames.Any(game=>game.Id==gameId&&(Normalize(game.ExecutablePath)==normalizedTarget||game.KnownExecutables.Any(value=>Normalize(value)==normalizedTarget)))||allInstallations.Any(value=>value.GameId==gameId&&Normalize(value.ExecutablePath)==normalizedTarget));
        bool SameExternalIdentity(Game game)=>!string.IsNullOrWhiteSpace(candidate.ProviderId)&&!string.IsNullOrWhiteSpace(candidate.ExternalId)&&game.MetadataProviderId?.Equals(candidate.ProviderId,StringComparison.OrdinalIgnoreCase)==true&&game.MetadataExternalId?.Equals(candidate.ExternalId,StringComparison.OrdinalIgnoreCase)==true;
        bool SameMetadataIdentity(Game game)=>new[]{candidate.ProductName,candidate.FileDescription}.Where(value=>!string.IsNullOrWhiteSpace(value)).Select(value=>NormalizeName(value!)).Any(value=>value==NormalizeName(game.Name)||value==NormalizeName(game.LocalProductName??"")||value==NormalizeName(game.LocalFileDescription??""));
        bool SameLocalPath(Game game)=>(normalizedTarget is not null&&(Normalize(game.ExecutablePath)==normalizedTarget||Normalize(game.ShortcutPath)==normalizedTarget||game.KnownExecutables.Any(value=>Normalize(value)==normalizedTarget)))||(normalizedSource is not null&&Normalize(game.ShortcutPath)==normalizedSource)||allInstallations.Any(value=>value.GameId==game.Id&&(Normalize(value.ExecutablePath)==normalizedTarget||Normalize(value.ShortcutPath)==normalizedSource||SameLaunch(value,candidate)));
        Game? duplicate=null;if(candidate.DuplicateGameId.HasValue)duplicate=allGames.FirstOrDefault(game=>game.Id==candidate.DuplicateGameId.Value);duplicate??=allGames.FirstOrDefault(SameExternalIdentity);duplicate??=allGames.FirstOrDefault(SameMetadataIdentity);duplicate??=allGames.FirstOrDefault(SameLocalPath);duplicate??=allGames.FirstOrDefault(game=>!string.IsNullOrWhiteSpace(game.LaunchUri)&&string.Equals(game.LaunchUri,candidate.ResolvedTarget,StringComparison.OrdinalIgnoreCase));candidate.HasStableDuplicateIdentity=duplicate is not null;if(duplicate is null)duplicate=allGames.FirstOrDefault(game=>NormalizeName(game.Name)==NormalizeName(candidate.SuggestedName));
        if (duplicate is not null)
        {
            candidate.DuplicateGameId = duplicate.Id; candidate.IsAlreadyRegistered = true;candidate.IsExecutableDuplicate=SameExecutable(duplicate.Id); candidate.DuplicateResolution = DuplicateResolution.Review; candidate.Warnings.Add($"Posible duplicado de '{duplicate.Name}'. Revisa si deseas usar el registro existente o añadir otra edición."); candidate.IsInstalledOnDevice = allInstallations.Any(value => value.GameId == duplicate.Id && value.DeviceId == paths.CurrentDeviceId && value.IsInstalled);
        }
        return candidate;
    }

    private static bool SameLaunch(GameInstallation value, GameCandidate candidate) => !string.IsNullOrWhiteSpace(value.LaunchUri) && string.Equals(value.LaunchUri, candidate.ResolvedTarget, StringComparison.OrdinalIgnoreCase) && string.Equals(value.Arguments ?? "", candidate.Arguments ?? "", StringComparison.OrdinalIgnoreCase);
    private static string CandidateIdentity(GameCandidate candidate) { var arguments = (candidate.Arguments ?? "").Trim().ToUpperInvariant(); if (candidate.Kind == LaunchTargetKind.Uri) return "URI|" + (candidate.ResolvedTarget ?? candidate.SourcePath).Trim().ToUpperInvariant() + "|" + arguments; return "FILE|" + (Normalize(candidate.ResolvedTarget) ?? Normalize(candidate.SourcePath) ?? candidate.SourcePath.ToUpperInvariant()) + "|" + arguments; }
    private static string NormalizeName(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    private static string? Normalize(string? path) { if (string.IsNullOrWhiteSpace(path)) return null; try { var full=Path.GetFullPath(path);if(OperatingSystem.IsWindows()&&File.Exists(full)){using var handle=File.OpenHandle(full,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);var buffer=new StringBuilder(32768);if(GetFinalPathNameByHandle(handle,buffer,buffer.Capacity,0)>0)full=buffer.ToString();if(full.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))full=@"\\"+full[8..];else if(full.StartsWith(@"\\?\",StringComparison.OrdinalIgnoreCase))full=full[4..];}return full.TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant(); } catch { return path.Trim().ToUpperInvariant(); } }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern uint GetFinalPathNameByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,StringBuilder path,int bufferLength,uint flags);

    private static IEnumerable<string> EnumerateFiles(DiscoveryLocation location, int maxDepth, int maxFiles, List<string> warnings, CancellationToken ct)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location.Path)); var queue = new Queue<(string Path, int Depth)>(); queue.Enqueue((root, 0)); var found = 0;
        while (queue.Count > 0 && found < maxFiles)
        {
            ct.ThrowIfCancellationRequested(); var current = queue.Dequeue(); IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(current.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warnings.Add($"{location.Source}: no se pudo leer una carpeta ({ex.Message})."); continue; }
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested(); var full = Path.GetFullPath(file); if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue; yield return full; if (++found >= maxFiles) yield break;
            }
            if (!location.Recursive || current.Depth >= maxDepth) continue;
            try
            {
                foreach (var directory in Directory.EnumerateDirectories(current.Path))
                {
                    var info = new DirectoryInfo(directory); var full = Path.GetFullPath(directory);
                    if (!info.Attributes.HasFlag(FileAttributes.ReparsePoint) && full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) queue.Enqueue((full, current.Depth + 1));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warnings.Add($"{location.Source}: no se pudieron enumerar subcarpetas ({ex.Message})."); }
        }
    }

    private static bool IsAuthorized(DiscoveryLocation location, out string reason)
    {
        reason = ""; if (!location.IsUserAuthorized) { reason = "La ubicación no fue autorizada expresamente."; return false; }
        string full; try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(location.Path)); } catch (Exception ex) { reason = "Ruta inválida: " + ex.Message; return false; }
        if (!Directory.Exists(full)) { reason = "La carpeta no existe."; return false; }
        if (full.StartsWith(@"\\", StringComparison.OrdinalIgnoreCase)) { reason = "Las rutas de red no se analizan en Fase 2."; return false; }
        var root = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full) ?? ""); if (full.Equals(root, StringComparison.OrdinalIgnoreCase)) { reason = "No se permite analizar una unidad completa."; return false; }
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows); if (!string.IsNullOrWhiteSpace(windows) && (full.Equals(Path.TrimEndingDirectorySeparator(windows), StringComparison.OrdinalIgnoreCase) || full.StartsWith(Path.TrimEndingDirectorySeparator(windows) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) { reason = "Windows está excluido."; return false; }
        try { var drive = new DriveInfo(Path.GetPathRoot(full)!); if (drive.DriveType is DriveType.Network or DriveType.Removable) { reason = "Unidades de red o extraíbles están excluidas."; return false; } }
        catch (IOException) { reason = "No se pudo validar la unidad."; return false; }
        return true;
    }
}

public sealed class DemoGameDiscoveryService(IAuditTrailService audit) : IGameDiscoveryService
{
    public IReadOnlyList<DiscoveryLocation> GetDefaultLocations() => [new("DEMO", "Fuente ficticia aislada", true, false)];
    public Task<GameCandidate> InspectManualAsync(string pathOrUri, CancellationToken ct = default) => Task.FromResult(new GameCandidate { SuggestedName = "Juego Demo manual", SourcePath = "DEMO://manual", ResolvedTarget = "DEMO://manual", Kind = LaunchTargetKind.Uri, DetectionSource = "Demo", Confidence = CandidateConfidence.High, ConfidenceReasons = ["Candidato ficticio aislado."], IsSelected = true });
    public async Task<DiscoveryResult> AnalyzeAsync(DiscoveryRequest request, IProgress<DiscoveryProgress>? progress = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); var state = new DiscoveryProgress(1, 2, 2, 0, 0, "Fuente ficticia aislada"); progress?.Report(state);
        var candidates = new[] { new GameCandidate { SuggestedName = "Nebula Racers Demo", SourcePath = "DEMO://nebula", ResolvedTarget = "DEMO://nebula", Kind = LaunchTargetKind.Uri, DetectionSource = "Demo", Confidence = CandidateConfidence.High, ConfidenceReasons = ["Datos ficticios."], IsSelected = true }, new GameCandidate { SuggestedName = "Pixel Odyssey Demo", SourcePath = "DEMO://pixel", ResolvedTarget = "DEMO://pixel", Kind = LaunchTargetKind.Uri, DetectionSource = "Demo", Confidence = CandidateConfidence.Medium, ConfidenceReasons = ["Datos ficticios."] } };
        await audit.AppendAsync(new AuditEntry { EventType = "GameCandidatesFound", Operation = "DemoAnalysis", Result = "Completed", Message = "Se generaron 2 candidatos ficticios sin leer rutas reales." }, ct); return new(candidates, [], state, false);
    }
}
