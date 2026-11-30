using SynCore.Core;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SynCore.Infrastructure;

public sealed record SteamAssetMetadata(string LogicalType,string Provider,string? SourceUrl,string AssetPath,int Width,int Height,string MimeType,string Format,bool HasAlpha,string Sha256,double Score);

/// <summary>Metadatos de la tienda pública de Steam. No requiere cuenta ni API key.</summary>
public sealed partial class SteamPublicMetadataProvider:IProgressiveGameMetadataProvider,IRefreshableGameMetadataProvider,IFallbackGameMetadataSearchProvider
{
    private readonly HttpClient http;
    private readonly TimeSpan timeout;
    private readonly TimeSpan retryDelay;
    private readonly int maxAttempts;
    private readonly Func<TimeSpan,CancellationToken,Task> delay;
    private readonly string responseCache;
    private readonly string assetsDirectory;
    public string ProviderId=>"steam-public";

    public SteamPublicMetadataProvider(HttpClient http,AppPaths paths,TimeSpan? requestTimeout=null,TimeSpan? retryDelay=null,int maxAttempts=3,Func<TimeSpan,CancellationToken,Task>? delay=null)
    {
        this.http=http;timeout=requestTimeout??TimeSpan.FromSeconds(8);this.retryDelay=retryDelay??TimeSpan.FromMilliseconds(250);this.maxAttempts=Math.Clamp(maxAttempts,1,5);this.delay=delay??Task.Delay;
        responseCache=Path.Combine(paths.MetadataCacheDirectory,"Steam");assetsDirectory=Path.Combine(paths.LibraryAssetsDirectory,"Steam");
        if(!http.DefaultRequestHeaders.UserAgent.Any())http.DefaultRequestHeaders.UserAgent.ParseAdd("GameSyncHub/0.5.1b");
        if(!http.DefaultRequestHeaders.AcceptLanguage.Any())http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("es-ES"));
    }

    public async Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);var url=$"https://store.steampowered.com/api/storesearch/?term={Uri.EscapeDataString(query.Trim())}&l=spanish&cc=ES";
        var json=await GetJsonAsync(url,$"search-{Hash(query.Trim().ToLowerInvariant())}.json",root=>root.TryGetProperty("items",out var items)&&items.ValueKind==JsonValueKind.Array,null,ct);
        using var document=JsonDocument.Parse(json);if(!document.RootElement.TryGetProperty("items",out var items)||items.ValueKind!=JsonValueKind.Array)return [];
        var result=new List<GameCandidate>();var index=0;
        foreach(var item in items.EnumerateArray().Take(8))
        {
            if(!item.TryGetProperty("id",out var id)||!item.TryGetProperty("name",out var nameElement))continue;var name=nameElement.GetString();if(string.IsNullOrWhiteSpace(name))continue;var score=Score(query,name,index++);
            result.Add(new GameCandidate{SuggestedName=name,ProviderId=ProviderId,ExternalId=id.GetInt32().ToString(CultureInfo.InvariantCulture),DetectionSource="Steam público",Confidence=score>=.8?CandidateConfidence.High:CandidateConfidence.Medium,MatchScore=score,ThumbnailPath=GetString(item,"tiny_image"),Platforms=ReadPlatforms(item).ToList()});
        }
        return result;
    }

    public async Task<IReadOnlyList<GameCandidate>> SearchFallbackAsync(string query,CancellationToken ct=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);var url=$"https://store.steampowered.com/search/suggest?term={Uri.EscapeDataString(query.Trim())}&f=games&cc=ES&l=spanish&use_store_query=1&use_search_spellcheck=1";
        var html=await GetTextAsync(url,$"suggest-{Hash(query.Trim().ToLowerInvariant())}.html",ct);var result=new List<GameCandidate>();var index=0;
        foreach(Match match in Suggestion().Matches(html))
        {
            var body=match.Groups["body"].Value;var nameMatch=SuggestionName().Match(body);var imageMatch=SuggestionImage().Match(body);var name=CleanDescription(nameMatch.Groups["name"].Value);if(string.IsNullOrWhiteSpace(name))continue;var appId=match.Groups["id"].Value;if(result.Any(value=>value.ExternalId==appId))continue;var score=Score(query,name,index++);
            result.Add(new GameCandidate{SuggestedName=name,ProviderId=ProviderId,ExternalId=appId,DetectionSource="Steam público",Confidence=score>=.8?CandidateConfidence.High:CandidateConfidence.Medium,MatchScore=score,ThumbnailPath=WebUtility.HtmlDecode(imageMatch.Groups["image"].Value)});if(result.Count==8)break;
        }
        return result;
    }

    public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>GetDetailsAsync(externalId,null,ct);
    public Task<GameMetadata?> GetDetailsAsync(string externalId,IProgress<MetadataLookupProgress>? progress,CancellationToken ct=default)=>GetDetailsCoreAsync(externalId,progress,false,ct);
    public Task<GameMetadata?> RefreshDetailsAsync(string externalId,IProgress<MetadataLookupProgress>? progress=null,CancellationToken ct=default)=>GetDetailsCoreAsync(externalId,progress,true,ct);
    private async Task<GameMetadata?> GetDetailsCoreAsync(string externalId,IProgress<MetadataLookupProgress>? progress,bool refreshAssets,CancellationToken ct)
    {
        if(!int.TryParse(externalId,NumberStyles.None,CultureInfo.InvariantCulture,out var appId)||appId<=0)return null;
        progress?.Report(new(MetadataLookupStage.Searching));var detailsUrl=$"https://store.steampowered.com/api/appdetails?appids={appId}&l=spanish&cc=ES";JsonDocument? document=null;JsonElement? data=null;MetadataProviderException? detailsFailure=null;
        try
        {
            var json=await GetJsonAsync(detailsUrl,$"details-{appId}.json",root=>HasSuccessfulDetails(root,externalId),progress,ct);document=JsonDocument.Parse(json);if(document.RootElement.TryGetProperty(externalId,out var envelope)&&envelope.TryGetProperty("success",out var success)&&success.ValueKind==JsonValueKind.True&&envelope.TryGetProperty("data",out var details))data=details;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){document?.Dispose();throw;}
        catch(MetadataProviderException ex){detailsFailure=ex;document?.Dispose();document=null;}
        catch(JsonException ex){detailsFailure=new MetadataProviderException(MetadataFailureKind.InvalidResponse,"Steam AppDetails devolvió JSON no válido.",ex);document?.Dispose();document=null;}

        var store=data is null?await TryGetStorePageAsync(appId,ct):null;string? Data(string property)=>data is { } value?GetString(value,property):null;var title=Data("name")??store?.Title;

        var coverCandidates=new[]{
            $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_600x900.jpg",
            Data("capsule_imagev5"),store?.ImageUrl,Data("header_image"),$"https://shared.fastly.steamstatic.com/steam/apps/{appId}/header.jpg"};
        var officialBackgrounds=new[]{
            $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_hero_2x.jpg",
            $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_hero.jpg",
            Data("background_raw"),Data("background")};
        var screenshots=data is { } dataValue&&dataValue.TryGetProperty("screenshots",out var screenshotValues)&&screenshotValues.ValueKind==JsonValueKind.Array?screenshotValues.EnumerateArray().Select(value=>GetString(value,"path_full")).Take(6).ToArray():[];
        var coverTask=DownloadBestCoverAsync(appId,coverCandidates,refreshAssets,progress,ct);var backgroundTask=DownloadBestBackgroundAsync(appId,officialBackgrounds,screenshots,Data("header_image")??store?.ImageUrl,refreshAssets,progress,ct);var logoTask=DownloadBestLogoAsync(appId,[$"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_logo_2x.png",$"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/library_logo.png"],refreshAssets,progress,ct);
        await Task.WhenAll(coverTask,backgroundTask,logoTask);var cover=await coverTask;var background=await backgroundTask;var logo=await logoTask;var apiDescription=CleanDescription(Data("short_description"));var useStoreDescription=DetectLanguage(apiDescription)!="es"&&!string.IsNullOrWhiteSpace(store?.Description);var description=useStoreDescription?store!.Description:apiDescription;var language=DetectLanguage(description);var storeUrl=StorePageUrl(appId);var descriptionSource=useStoreDescription?storeUrl:detailsUrl;
        if(language!="es")
        {
            var wikipedia=await TryGetSpanishWikipediaSummaryAsync(title,ct);if(wikipedia is not null){description=wikipedia;language="es";descriptionSource=WikipediaUrl(title!);}
        }

        if(string.IsNullOrWhiteSpace(title)&&string.IsNullOrWhiteSpace(description)&&cover.Path is null&&background.Path is null&&logo.Path is null){document?.Dispose();if(detailsFailure is not null)throw detailsFailure;return null;}var metadata=new GameMetadata
        {
            OfficialTitle=title,ProviderId=ProviderId,ExternalId=externalId,IsAdditionalContent=data is { } kindData&&kindData.TryGetProperty("type",out var kind)&&string.Equals(kind.GetString(),"dlc",StringComparison.OrdinalIgnoreCase),Description=description,TitleSourceUrl=data is null?storeUrl:detailsUrl,
            DescriptionSourceUrl=descriptionSource,DescriptionLanguage=language,Developer=data is { } developerData?FirstString(developerData,"developers"):store?.Developer,Publisher=data is { } publisherData?FirstString(publisherData,"publishers"):store?.Publisher,
            Genres=data is { } genreData?ReadNames(genreData,"genres"):[],Platforms=data is { } platformData?ReadPlatforms(platformData):[],ReleaseDate=data is { } releaseData?ReadReleaseDate(releaseData):store?.ReleaseDate,CoverPath=cover.Path,CoverSourceUrl=cover.SourceUrl,
            BackgroundPath=background.Path,BackgroundSourceUrl=background.SourceUrl,LogoPath=logo.Path,UpdatedUtc=DateTimeOffset.UtcNow
        };document?.Dispose();return metadata;
    }

    private async Task<StorePageData?> TryGetStorePageAsync(int appId,CancellationToken ct)
    {
        var url=StorePageUrl(appId);var cachePath=Path.Combine(responseCache,$"store-page-{appId}.html");try
        {
            if(File.Exists(cachePath)&&DateTime.UtcNow-File.GetLastWriteTimeUtc(cachePath)<TimeSpan.FromDays(2)){var cached=await File.ReadAllTextAsync(cachePath,ct);if(ParseStorePage(cached) is { } parsed)return parsed;}
            using var response=await SendWithRetryAsync(url,null,ct);if(!response.IsSuccessStatusCode||response.Content.Headers.ContentType?.MediaType?.Contains("html",StringComparison.OrdinalIgnoreCase)!=true)return null;var html=await response.Content.ReadAsStringAsync(ct);var result=ParseStorePage(html);if(result is null)return null;Directory.CreateDirectory(responseCache);await WriteAtomicAsync(cachePath,Encoding.UTF8.GetBytes(html),ct);return result;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{return null;}
    }
    private static StorePageData? ParseStorePage(string html)
    {
        if(string.IsNullOrWhiteSpace(html))return null;string? MatchValue(Regex regex)=>regex.Match(html) is {Success:true} match?CleanDescription(match.Groups["value"].Value):null;var title=MatchValue(StoreTitle())??MatchValue(StoreOgTitle());if(title?.EndsWith(" on Steam",StringComparison.OrdinalIgnoreCase)==true)title=title[..^9].Trim();var description=MatchValue(StoreDescription());var developer=MatchValue(StoreDeveloper());var publisher=MatchValue(StorePublisher());var image=WebUtility.HtmlDecode(StoreImage().Match(html).Groups["value"].Value);var dateText=MatchValue(StoreReleaseDate());DateTimeOffset? releaseDate=DateTimeOffset.TryParse(dateText,CultureInfo.GetCultureInfo("es-ES"),DateTimeStyles.AssumeUniversal,out var parsed)?parsed:null;return string.IsNullOrWhiteSpace(title)&&string.IsNullOrWhiteSpace(description)&&string.IsNullOrWhiteSpace(image)?null:new(title,developer,publisher,description,releaseDate,string.IsNullOrWhiteSpace(image)?null:image);
    }
    private static string StorePageUrl(int appId)=>$"https://store.steampowered.com/app/{appId}/?l=spanish&cc=ES&agecheckage=1-January-1990";

    private async Task<string> GetTextAsync(string url,string cacheName,CancellationToken ct)
    {
        Directory.CreateDirectory(responseCache);var cachePath=Path.Combine(responseCache,cacheName);if(File.Exists(cachePath)&&DateTime.UtcNow-File.GetLastWriteTimeUtc(cachePath)<TimeSpan.FromDays(7))return await File.ReadAllTextAsync(cachePath,ct);
        using var response=await SendWithRetryAsync(url,null,ct);if(!response.IsSuccessStatusCode)throw FailureFor(response.StatusCode,$"Steam respondió {(int)response.StatusCode}.");var text=await response.Content.ReadAsStringAsync(ct);await WriteAtomicAsync(cachePath,Encoding.UTF8.GetBytes(text),ct);return text;
    }

    private async Task<string?> TryGetSpanishWikipediaSummaryAsync(string? title,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(title))return null;try
        {
            var json=await GetJsonAsync(WikipediaUrl(title),$"wikipedia-es-{Hash(title.ToLowerInvariant())}.json",root=>root.TryGetProperty("query",out _),null,ct);using var document=JsonDocument.Parse(json);
            if(!document.RootElement.TryGetProperty("query",out var query)||!query.TryGetProperty("pages",out var pages))return null;foreach(var page in pages.EnumerateObject())if(page.Value.TryGetProperty("extract",out var extract)){var value=extract.GetString();if(!string.IsNullOrWhiteSpace(value)&&DetectLanguage(value)=="es")return value.Trim();}return null;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{return null;}
    }
    private static string WikipediaUrl(string title)=>$"https://es.wikipedia.org/w/api.php?action=query&prop=extracts&exintro=1&explaintext=1&redirects=1&format=json&titles={Uri.EscapeDataString(title)}";

    private async Task<string> GetJsonAsync(string url,string cacheName,Func<JsonElement,bool> validator,IProgress<MetadataLookupProgress>? progress,CancellationToken ct)
    {
        Directory.CreateDirectory(responseCache);var cachePath=Path.Combine(responseCache,cacheName);
        var fresh=await ReadValidCacheAsync(cachePath,validator,true,ct);if(fresh is not null)return fresh;
        try
        {
            for(var payloadAttempt=1;payloadAttempt<=2;payloadAttempt++)
            {
                using var response=await SendWithRetryAsync(url,progress,ct);
                if(!response.IsSuccessStatusCode)throw FailureFor(response.StatusCode,$"Steam respondió {(int)response.StatusCode}.");
                var json=await response.Content.ReadAsStringAsync(ct);
                try
                {
                    using var document=JsonDocument.Parse(json);var valid=validator(document.RootElement);
                    if(valid){await WriteAtomicAsync(cachePath,Encoding.UTF8.GetBytes(json),ct);return json;}
                    if(payloadAttempt==2){var stale=await ReadValidCacheAsync(cachePath,validator,false,ct);return stale??json;}
                }
                catch(JsonException ex){if(payloadAttempt==2)throw new MetadataProviderException(MetadataFailureKind.InvalidResponse,"Steam devolvió JSON no válido.",ex);}
                progress?.Report(new(MetadataLookupStage.Retrying,payloadAttempt+1));await delay(retryDelay,ct);
            }
        }
        catch(MetadataProviderException){var stale=await ReadValidCacheAsync(cachePath,validator,false,ct);if(stale is not null)return stale;throw;}
        throw new MetadataProviderException(MetadataFailureKind.InvalidResponse,"Steam no devolvió una respuesta utilizable.");
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(string url,IProgress<MetadataLookupProgress>? progress,CancellationToken ct)
    {
        for(var attempt=1;attempt<=maxAttempts;attempt++)
        {
            try
            {
                using var timeoutCancellation=CancellationTokenSource.CreateLinkedTokenSource(ct);timeoutCancellation.CancelAfter(timeout);
                var response=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,timeoutCancellation.Token);
                if(!IsTransient(response.StatusCode)||attempt==maxAttempts)return response;
                var wait=RetryAfter(response.Headers.RetryAfter)??TimeSpan.FromMilliseconds(retryDelay.TotalMilliseconds*attempt);response.Dispose();progress?.Report(new(MetadataLookupStage.Retrying,attempt+1));await delay(wait,ct);
            }
            catch(OperationCanceledException ex) when(!ct.IsCancellationRequested)
            {
                if(attempt==maxAttempts)throw new MetadataProviderException(MetadataFailureKind.Timeout,"Steam agotó el tiempo de espera.",ex);progress?.Report(new(MetadataLookupStage.Retrying,attempt+1));await delay(TimeSpan.FromMilliseconds(retryDelay.TotalMilliseconds*attempt),ct);
            }
            catch(HttpRequestException ex)
            {
                if(attempt==maxAttempts)throw new MetadataProviderException(MetadataFailureKind.Network,"No se pudo conectar con Steam.",ex);progress?.Report(new(MetadataLookupStage.Retrying,attempt+1));await delay(TimeSpan.FromMilliseconds(retryDelay.TotalMilliseconds*attempt),ct);
            }
        }
        throw new MetadataProviderException(MetadataFailureKind.Network,"No se pudo conectar con Steam.");
    }

    private async Task<ImageDownloadResult> DownloadBestCoverAsync(int appId,IEnumerable<string?> candidates,bool refresh,IProgress<MetadataLookupProgress>? progress,CancellationToken ct)
    {
        var cached=await TryReadCachedAssetAsync(appId,"cover",SteamArtworkQuality.IsValidCover,ct);if(!refresh&&cached is not null)return cached;
        var priority=0;
        foreach(var url in ValidUrls(candidates))
        {
            var sourcePriority=priority++;var downloaded=await DownloadCandidateAsync(url,sourcePriority,progress,ct);if(downloaded is not { } candidate||!SteamArtworkQuality.IsValidCover(candidate.Info))continue;candidate=candidate with{Score=SteamArtworkQuality.BasicScore(candidate.Info,sourcePriority,2d/3d)};
            if(cached is not null&&candidate.Score<cached.Score)return cached;return await SaveAssetAsync(appId,"cover","Cover",candidate,ct);
        }
        return cached??new(null,null);
    }

    private async Task<ImageDownloadResult> DownloadBestLogoAsync(int appId,IEnumerable<string?> candidates,bool refresh,IProgress<MetadataLookupProgress>? progress,CancellationToken ct)
    {
        var cached=await TryReadCachedAssetAsync(appId,"logo",SteamArtworkQuality.IsValidLogo,ct);if(!refresh&&cached is not null)return cached;
        var priority=0;
        foreach(var url in ValidUrls(candidates))
        {
            var sourcePriority=priority++;var downloaded=await DownloadCandidateAsync(url,sourcePriority,progress,ct);if(downloaded is not { } candidate||!SteamArtworkQuality.IsValidLogo(candidate.Info))continue;
            if(cached is not null&&candidate.Score<cached.Score)return cached;return await SaveAssetAsync(appId,"logo","Logo",candidate,ct);
        }
        return cached??new(null,null);
    }

    private async Task<ImageDownloadResult> DownloadBestBackgroundAsync(int appId,IEnumerable<string?> official,IEnumerable<string?> screenshots,string? header,bool refresh,IProgress<MetadataLookupProgress>? progress,CancellationToken ct)
    {
        var cached=await TryReadCachedAssetAsync(appId,"background",info=>SteamArtworkQuality.IsValidHero(info),ct);if(!refresh&&cached is not null)return cached;
        var priority=0;
        foreach(var url in ValidUrls(official))
        {
            var downloaded=await DownloadCandidateAsync(url,priority++,progress,ct);if(downloaded is not { } candidate||!SteamArtworkQuality.TryMeasure(candidate.Bytes,out _))continue;
            if(cached is not null&&!IsPreferredBackground(candidate,cached))return cached;return await SaveAssetAsync(appId,"background","Hero",candidate,ct);
        }
        ImageCandidate? best=null;
        foreach(var url in ValidUrls(screenshots))
        {
            var downloaded=await DownloadCandidateAsync(url,priority++,progress,ct);if(downloaded is not { } candidate||!SteamArtworkQuality.TryMeasure(candidate.Bytes,out var visualScore))continue;candidate=candidate with{Score=candidate.Score+visualScore};if(best is null||candidate.Score>best.Score)best=candidate;
        }
        if(best is { } bestCandidate){if(cached is not null&&!IsPreferredBackground(bestCandidate,cached))return cached;return await SaveAssetAsync(appId,"background","Hero",bestCandidate,ct);}
        if(Uri.TryCreate(header,UriKind.Absolute,out _))
        {
            var downloaded=await DownloadCandidateAsync(header!,9,progress,ct);if(downloaded is { } candidate&&SteamArtworkQuality.IsValidHero(candidate.Info,460,180)){if(cached is not null&&!IsPreferredBackground(candidate,cached))return cached;return await SaveAssetAsync(appId,"background","Hero",candidate,ct);}
        }
        return cached??new(null,null);
    }

    private async Task<ImageCandidate?> DownloadCandidateAsync(string url,int priority,IProgress<MetadataLookupProgress>? progress,CancellationToken ct)
    {
        try
        {
            using var response=await SendWithRetryAsync(url,progress,ct);if(!response.IsSuccessStatusCode||response.Content.Headers.ContentType?.MediaType?.StartsWith("image/",StringComparison.OrdinalIgnoreCase)!=true||response.Content.Headers.ContentLength is >20_000_000)return null;
            var bytes=await response.Content.ReadAsByteArrayAsync(ct);if(bytes.Length<128||!SteamArtworkQuality.TryInspect(bytes,out var info))return null;return new(url,bytes,info,SteamArtworkQuality.BasicScore(info,priority,16d/9d));
        }
        catch(MetadataProviderException){return null;}
    }

    private async Task<ImageDownloadResult?> TryReadCachedAssetAsync(int appId,string kind,Func<SteamImageInfo,bool> validator,CancellationToken ct)
    {
        Directory.CreateDirectory(assetsDirectory);var metadataPath=AssetMetadataPath(appId,kind);
        if(File.Exists(metadataPath))try
        {
            var metadata=JsonSerializer.Deserialize<SteamAssetMetadata>(await File.ReadAllTextAsync(metadataPath,ct));if(metadata is not null&&File.Exists(metadata.AssetPath)){var bytes=await File.ReadAllBytesAsync(metadata.AssetPath,ct);if(SteamArtworkQuality.TryInspect(bytes,out var info)&&validator(info))return new(metadata.AssetPath,metadata.SourceUrl,metadata.Score);}
        }
        catch(JsonException){ }
        foreach(var path in LegacyAssetPaths(appId,kind).Where(File.Exists))try
        {
            var bytes=await File.ReadAllBytesAsync(path,ct);if(!SteamArtworkQuality.TryInspect(bytes,out var info)||!validator(info))continue;var sourceFile=path+".source";var source=File.Exists(sourceFile)?await File.ReadAllTextAsync(sourceFile,ct):null;var score=SteamArtworkQuality.BasicScore(info,SourcePriority(kind,source),kind=="cover"?2d/3d:16d/9d);await WriteAssetMetadataAsync(appId,kind,kind=="background"?"Hero":char.ToUpperInvariant(kind[0])+kind[1..],path,source,info,score,ct);return new(path,source,score);
        }
        catch(IOException){ }
        return null;
    }

    private async Task<ImageDownloadResult> SaveAssetAsync(int appId,string kind,string logicalType,ImageCandidate candidate,CancellationToken ct)
    {
        Directory.CreateDirectory(assetsDirectory);var target=Path.Combine(assetsDirectory,$"steam-{appId}-{kind}-{candidate.Info.Sha256[..16]}{candidate.Info.Extension}");if(!File.Exists(target))await WriteAtomicAsync(target,candidate.Bytes,ct);await WriteAtomicAsync(target+".source",Encoding.UTF8.GetBytes(candidate.Url),ct);await WriteAssetMetadataAsync(appId,kind,logicalType,target,candidate.Url,candidate.Info,candidate.Score,ct);return new(target,candidate.Url,candidate.Score);
    }

    private async Task WriteAssetMetadataAsync(int appId,string kind,string logicalType,string path,string? source,SteamImageInfo info,double score,CancellationToken ct)
    {
        var metadata=new SteamAssetMetadata(logicalType,ProviderId,source,path,info.Width,info.Height,info.MimeType,info.Format,info.HasAlpha,info.Sha256,score);var json=JsonSerializer.SerializeToUtf8Bytes(metadata,new JsonSerializerOptions{WriteIndented=true});await WriteAtomicAsync(AssetMetadataPath(appId,kind),json,ct);
    }

    private string AssetMetadataPath(int appId,string kind)=>Path.Combine(assetsDirectory,$"steam-{appId}-{kind}.asset.json");
    private IEnumerable<string> LegacyAssetPaths(int appId,string kind)
    {
        var prefix=$"steam-{appId}-{kind}";return Directory.Exists(assetsDirectory)?Directory.EnumerateFiles(assetsDirectory,prefix+".*").Where(path=>!path.EndsWith(".source",StringComparison.OrdinalIgnoreCase)&&!path.EndsWith(".json",StringComparison.OrdinalIgnoreCase)).Concat(Directory.EnumerateFiles(assetsDirectory,prefix+"-*.*").Where(path=>!path.EndsWith(".source",StringComparison.OrdinalIgnoreCase)&&!path.EndsWith(".json",StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase):[];
    }
    private static IEnumerable<string> ValidUrls(IEnumerable<string?> values)=>values.Where(value=>Uri.TryCreate(value,UriKind.Absolute,out _)).Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase);
    private static int SourcePriority(string kind,string? url)
    {
        if(string.IsNullOrWhiteSpace(url))return 9;if(kind=="cover"&&url.Contains("library_600x900",StringComparison.OrdinalIgnoreCase))return 0;if(kind=="background"&&url.Contains("library_hero_2x",StringComparison.OrdinalIgnoreCase))return 0;if(kind=="background"&&url.Contains("library_hero",StringComparison.OrdinalIgnoreCase))return 1;if(kind=="background"&&(url.Contains("page_bg",StringComparison.OrdinalIgnoreCase)||url.Contains("background",StringComparison.OrdinalIgnoreCase)))return 3;if(kind=="background"&&(url.Contains("/ss_",StringComparison.OrdinalIgnoreCase)||url.Contains("screenshot",StringComparison.OrdinalIgnoreCase)))return 6;if(kind=="background"&&url.Contains("header",StringComparison.OrdinalIgnoreCase))return 8;if(kind=="logo"&&url.Contains("library_logo_2x",StringComparison.OrdinalIgnoreCase))return 0;if(kind=="logo"&&url.Contains("library_logo",StringComparison.OrdinalIgnoreCase))return 1;return 5;
    }
    private static bool IsPreferredBackground(ImageCandidate candidate,ImageDownloadResult cached)
    {
        var candidatePriority=SourcePriority("background",candidate.Url);var cachedPriority=SourcePriority("background",cached.SourceUrl);
        return candidatePriority<cachedPriority||candidatePriority==cachedPriority&&candidate.Score>=cached.Score;
    }

    private static async Task<string?> ReadValidCacheAsync(string path,Func<JsonElement,bool> validator,bool requireFresh,CancellationToken ct)
    {
        if(!File.Exists(path)||requireFresh&&DateTime.UtcNow-File.GetLastWriteTimeUtc(path)>=TimeSpan.FromDays(7))return null;
        try{var json=await File.ReadAllTextAsync(path,ct);using var document=JsonDocument.Parse(json);return validator(document.RootElement)?json:null;}catch(JsonException){return null;}
    }
    private static bool HasSuccessfulDetails(JsonElement root,string externalId)=>root.TryGetProperty(externalId,out var envelope)&&envelope.TryGetProperty("success",out var success)&&success.ValueKind==JsonValueKind.True&&envelope.TryGetProperty("data",out _);
    private static bool IsTransient(HttpStatusCode status)=>status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests||(int)status>=500;
    private static MetadataProviderException FailureFor(HttpStatusCode status,string message)=>new(status==HttpStatusCode.TooManyRequests?MetadataFailureKind.RateLimited:(int)status>=500?MetadataFailureKind.Server:MetadataFailureKind.InvalidResponse,message);
    private static TimeSpan? RetryAfter(RetryConditionHeaderValue? value)
    {
        var wait=value?.Delta??(value?.Date-DateTimeOffset.UtcNow);return wait.HasValue?TimeSpan.FromMilliseconds(Math.Clamp(wait.Value.TotalMilliseconds,0,2000)):null;
    }
    private static async Task WriteAtomicAsync(string target,byte[] bytes,CancellationToken ct){var temporary=target+"."+Guid.NewGuid().ToString("N")+".tmp";try{await File.WriteAllBytesAsync(temporary,bytes,ct);File.Move(temporary,target,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}}
    private static string? GetString(JsonElement element,string property)=>element.TryGetProperty(property,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
    private static string? FirstString(JsonElement data,string property)=>data.TryGetProperty(property,out var values)&&values.ValueKind==JsonValueKind.Array?values.EnumerateArray().Select(value=>value.GetString()).FirstOrDefault(value=>!string.IsNullOrWhiteSpace(value)):null;
    private static IReadOnlyList<string> ReadNames(JsonElement data,string property)=>data.TryGetProperty(property,out var values)&&values.ValueKind==JsonValueKind.Array?values.EnumerateArray().Select(value=>GetString(value,"description")).Where(value=>!string.IsNullOrWhiteSpace(value)).Cast<string>().ToArray():[];
    private static IReadOnlyList<string> ReadPlatforms(JsonElement data)=>data.TryGetProperty("platforms",out var platforms)&&platforms.ValueKind==JsonValueKind.Object?platforms.EnumerateObject().Where(value=>value.Value.ValueKind==JsonValueKind.True).Select(value=>value.Name switch{"windows"=>"Windows","mac"=>"macOS","linux"=>"Linux",_=>value.Name}).ToArray():[];
    private static DateTimeOffset? ReadReleaseDate(JsonElement data)=>data.TryGetProperty("release_date",out var release)&&release.TryGetProperty("date",out var date)&&DateTimeOffset.TryParse(date.GetString(),CultureInfo.GetCultureInfo("es-ES"),DateTimeStyles.AssumeUniversal,out var parsed)?parsed:null;
    private static string? CleanDescription(string? value)=>string.IsNullOrWhiteSpace(value)?null:WebUtility.HtmlDecode(Tags().Replace(value," ")).Trim();
    private static string? DetectLanguage(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;var words=Words().Matches(value.ToLowerInvariant()).Select(match=>match.Value).ToArray();var spanish=words.Count(word=>SpanishWords.Contains(word))+(value.IndexOfAny(['á','é','í','ó','ú','ñ','¿','¡'])>=0?2:0);var english=words.Count(word=>EnglishWords.Contains(word));return spanish>=2&&spanish>=english?"es":english>=2?"en":"und";
    }
    private static double Score(string query,string result,int index){var left=GameNameNormalizer.Normalize(query);var right=GameNameNormalizer.Normalize(result);if(left.Equals(right,StringComparison.OrdinalIgnoreCase))return .99;if(left.Contains(right,StringComparison.OrdinalIgnoreCase)||right.Contains(left,StringComparison.OrdinalIgnoreCase))return .88;return Math.Max(.5,.76-index*.025);}
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];
    private static readonly HashSet<string> SpanishWords=new(["el","la","los","las","un","una","de","del","en","con","para","por","que","tu","sus","juego"],StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> EnglishWords=new(["the","a","an","of","in","with","for","your","and","game"],StringComparer.OrdinalIgnoreCase);
    private sealed record ImageDownloadResult(string? Path,string? SourceUrl,double Score=0);
    private sealed record ImageCandidate(string Url,byte[] Bytes,SteamImageInfo Info,double Score);
    private sealed record StorePageData(string? Title,string? Developer,string? Publisher,string? Description,DateTimeOffset? ReleaseDate,string? ImageUrl);
    [GeneratedRegex("<a[^>]*data-ds-appid=\"(?<id>\\d+)\"[^>]*>(?<body>[\\s\\S]*?)</a>",RegexOptions.IgnoreCase)]private static partial Regex Suggestion();
    // Steam currently sends class="match_name " (trailing space), so further classes or spaces must be accepted.
    [GeneratedRegex("class=\"match_name(?:\\s[^\"]*)?\"[^>]*>(?<name>[\\s\\S]*?)</div>",RegexOptions.IgnoreCase)]private static partial Regex SuggestionName();
    [GeneratedRegex("<img[^>]*src=\"(?<image>[^\"]*)\"",RegexOptions.IgnoreCase)]private static partial Regex SuggestionImage();
    [GeneratedRegex("<[^>]+>")]private static partial Regex Tags();
    [GeneratedRegex("[\\p{L}]+",RegexOptions.CultureInvariant)]private static partial Regex Words();
    [GeneratedRegex("class=\"apphub_AppName\"[^>]*>(?<value>[\\s\\S]*?)</div>",RegexOptions.IgnoreCase)]private static partial Regex StoreTitle();
    [GeneratedRegex("<meta[^>]+property=\"og:title\"[^>]+content=\"(?<value>[^\"]+)\"",RegexOptions.IgnoreCase)]private static partial Regex StoreOgTitle();
    [GeneratedRegex("class=\"game_description_snippet\"[^>]*>(?<value>[\\s\\S]*?)</div>",RegexOptions.IgnoreCase)]private static partial Regex StoreDescription();
    [GeneratedRegex("(?:Developer|Desarrollador):?</b>\\s*(?:<[^>]+>)*\\s*(?<value>[^<]+)",RegexOptions.IgnoreCase)]private static partial Regex StoreDeveloper();
    [GeneratedRegex("(?:Publisher|Editor):?</b>\\s*(?:<[^>]+>)*\\s*(?<value>[^<]+)",RegexOptions.IgnoreCase)]private static partial Regex StorePublisher();
    [GeneratedRegex("<meta[^>]+property=\"og:image\"[^>]+content=\"(?<value>[^\"]+)\"",RegexOptions.IgnoreCase)]private static partial Regex StoreImage();
    [GeneratedRegex("class=\"date\"[^>]*>(?<value>[^<]+)</div>",RegexOptions.IgnoreCase)]private static partial Regex StoreReleaseDate();
}
