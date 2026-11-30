using System.Net.Http;
using System.Text.Json;
using SynCore.Core;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public sealed record GameMultimediaRefreshResult(
    bool AssetsChanged,
    bool CandidatesChanged,
    int CandidateCount,
    IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> Rankings)
{
    public string Message=>AssetsChanged
        ? "Multimedia actualizada y alternativas renovadas."
        : CandidatesChanged
            ? "Nuevas alternativas multimedia disponibles."
            : CandidateCount==0
                ? "No se encontraron imágenes. Prueba con otro nombre en «Buscar como»."
                : "La multimedia ya está actualizada.";
}

public interface IGameMultimediaRefreshService
{
    /// <summary>Games whose title is, or resembles, the typed text. The player decides which one it is.</summary>
    Task<IReadOnlyList<GameCandidate>> SearchSimilarAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([]);
    Task<GameMultimediaRefreshResult> RefreshAsync(Game game,GameMetadata? steamMetadata=null,string? executableIcon=null,CancellationToken ct=default);
}

public sealed class GameMultimediaRefreshService(
    IEnumerable<IGameMetadataProvider> metadataProviders,
    ISteamGridDbVisualProvider steamGridDb,
    ITheGamesDbVisualProvider theGamesDb,
    IUnifiedVisualAssetSelector selector,
    ILogger<GameMultimediaRefreshService>? logger=null):IGameMultimediaRefreshService
{
    private readonly IReadOnlyList<IGameMetadataProvider> providers=metadataProviders.ToArray();

    public async Task<GameMultimediaRefreshResult> RefreshAsync(Game game,GameMetadata? steamMetadata=null,string? executableIcon=null,CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(game);ct.ThrowIfCancellationRequested();
        var beforeAssets=AssetFingerprint(game);var beforeRanking=RankingFingerprint(selector.GetRankings(game.Id));
        var steamTask=steamMetadata is null?TryLoadSteamAsync(game,ct):Task.FromResult<GameMetadata?>(steamMetadata);var steamGridDbTask=TryConfiguredAsync(steamGridDb.IsConfiguredAsync,token=>steamGridDb.DiscoverAsync(SteamId(game),game.Name,token),ct);var theGamesDbTask=TryConfiguredAsync(theGamesDb.IsConfiguredAsync,token=>theGamesDb.DiscoverAsync(game.Name,token),ct);
        await Task.WhenAll(steamTask,steamGridDbTask,theGamesDbTask);
        var steam=await steamTask;
        if(steamMetadata is null)RememberStoreIdentity(game,steam);
        var grid=await steamGridDbTask;var gamesDb=await theGamesDbTask;LogBackgroundDiagnostics(steam,grid,gamesDb);
        if(steam is null&&grid is null&&gamesDb is null)
        {
            var existing=selector.GetRankings(game.Id);return new(false,false,Count(existing),existing);
        }
        var result=await selector.SelectAndApplyAsync(game,steam,grid,gamesDb,executableIcon,ct);var afterRanking=RankingFingerprint(result.Rankings);
        return new(beforeAssets!=AssetFingerprint(game),beforeRanking!=afterRanking,Count(result.Rankings),result.Rankings);
    }

    public async Task<IReadOnlyList<GameCandidate>> SearchSimilarAsync(string query,CancellationToken ct=default)
    {
        var provider=providers.FirstOrDefault(value=>value.ProviderId.Equals("steam-public",StringComparison.OrdinalIgnoreCase));
        if(provider is null||string.IsNullOrWhiteSpace(query))return [];
        var name=query.Trim();
        var found=await SimilarTitleSearch.CompleteAsync(provider,name,await provider.SearchAsync(name,ct),ct);
        var same=SimilarTitleSearch.FindSameTitle(found,name);
        return found.Where(value=>!string.IsNullOrWhiteSpace(value.ExternalId)).OrderByDescending(value=>ReferenceEquals(value,same)).Take(8).ToArray();
    }

    private async Task<GameMetadata?> TryLoadSteamAsync(Game game,CancellationToken ct)
    {
        var provider=providers.FirstOrDefault(value=>value.ProviderId.Equals(game.MetadataProviderId,StringComparison.OrdinalIgnoreCase))??providers.FirstOrDefault(value=>value.ProviderId.Equals("steam-public",StringComparison.OrdinalIgnoreCase));
        if(provider is null)return null;
        try
        {
            var externalId=game.MetadataExternalId;
            if(string.IsNullOrWhiteSpace(externalId))
            {
                var candidates=await SimilarTitleSearch.CompleteAsync(provider,game.Name,await provider.SearchAsync(game.Name,ct),ct);externalId=SimilarTitleSearch.FindSameTitle(candidates,game.Name)?.ExternalId;
                if(string.IsNullOrWhiteSpace(externalId))return null;
            }
            return provider is IRefreshableGameMetadataProvider refreshable
                ?await refreshable.RefreshDetailsAsync(externalId,null,ct)
                :await provider.GetDetailsAsync(externalId,ct);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception ex) when(IsRecoverableProviderFailure(ex)){return null;}
    }

    // A game found by its exact title keeps that identity, so another PC or a later install recognises it.
    private static void RememberStoreIdentity(Game game,GameMetadata? found)
    {
        if(!string.IsNullOrWhiteSpace(game.MetadataExternalId)||string.IsNullOrWhiteSpace(found?.ProviderId)||string.IsNullOrWhiteSpace(found.ExternalId))return;
        game.MetadataProviderId=found.ProviderId;game.MetadataExternalId=found.ExternalId;
    }

    private static async Task<T?> TryOptionalAsync<T>(Func<CancellationToken,Task<T?>> action,CancellationToken ct) where T:class
    {
        try{return await action(ct);}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception ex) when(IsRecoverableProviderFailure(ex)){return null;}
    }
    private static async Task<T?> TryConfiguredAsync<T>(Func<CancellationToken,Task<bool>> configured,Func<CancellationToken,Task<T?>> action,CancellationToken ct) where T:class
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try{if(!await configured(timeout.Token))return null;return await TryOptionalAsync(action,timeout.Token);}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(OperationCanceledException){return null;}
        catch(Exception ex) when(IsRecoverableProviderFailure(ex)){return null;}
    }

    private static bool IsRecoverableProviderFailure(Exception ex)=>ex is MetadataProviderException or HttpRequestException or JsonException or IOException or UnauthorizedAccessException;
    private static string? SteamId(Game game)=>game.MetadataProviderId?.Equals("steam-public",StringComparison.OrdinalIgnoreCase)==true?game.MetadataExternalId:null;
    private static int Count(IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> values)=>values.Where(value=>value.Key is VisualAssetLogicalType.Cover or VisualAssetLogicalType.FullscreenBackground or VisualAssetLogicalType.Logo or VisualAssetLogicalType.Icon).Sum(value=>value.Value.Count);
    private static string AssetFingerprint(Game game)=>string.Join('|',game.CoverPath,game.BackgroundPath,game.FullscreenBackgroundPath,game.LogoPath,game.IconPath);
    private static string RankingFingerprint(IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> values)=>string.Join('|',values.OrderBy(value=>value.Key).SelectMany(value=>value.Value.Select(candidate=>$"{value.Key}:{candidate.Candidate.Provider}:{candidate.Candidate.ProviderAssetId}:{candidate.Candidate.OriginalUrl}:{candidate.InternalScore}")));
    private void LogBackgroundDiagnostics(GameMetadata? steam,SteamGridDbCandidateSet? grid,TheGamesDbCandidateSet? gamesDb)
    {
        var steamCount=!string.IsNullOrWhiteSpace(steam?.BackgroundPath)&&File.Exists(steam.BackgroundPath)?1:0;var heroCount=grid?.Assets.Count(value=>value.Type==SteamGridDbAssetType.Hero)??0;var fanartCount=gamesDb?.Assets.Count(value=>value.Type==TheGamesDbAssetType.FullscreenBackground&&value.SourceType.Equals("fanart",StringComparison.OrdinalIgnoreCase))??0;var gamesDbReason=fanartCount>0?"disponibles":gamesDb is null?"sin resultado: no configurado, identidad no resuelta o error API":"respuesta válida sin Fanart para la identidad resuelta";logger?.LogInformation("Diagnóstico fondos tras re-scrape — Steam: {SteamCount} fondos; SteamGridDB: {HeroCount} Heroes; TheGamesDB: {FanartCount} Fanarts ({TheGamesDbReason}).",steamCount,heroCount,fanartCount,gamesDbReason);
    }
}
