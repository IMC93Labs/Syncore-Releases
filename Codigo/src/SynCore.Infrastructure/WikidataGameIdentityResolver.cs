using SynCore.Core;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SynCore.Infrastructure;

public sealed record WikidataGameIdentity(string EntityId,string AppId,string Title,IReadOnlyList<string> Aliases,string? Developer,string? Publisher,DateTimeOffset? ReleaseDate,IReadOnlyList<string> Platforms,string? Description,string? DescriptionSourceUrl,double Score)
{
    public string EntityUrl=>$"https://www.wikidata.org/wiki/{EntityId}";
}

public interface IWikidataGameIdentityResolver
{
    Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default);
    async Task<IReadOnlyList<WikidataGameIdentity>> ResolveAllAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default)=>(await ResolveAsync(queries,companyName,year,ct)) is { } identity?[identity]:[];
    Task<IReadOnlyList<WikidataGameIdentity>> ResolveDirectAsync(string canonicalTitle,string? companyName,int? year,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<WikidataGameIdentity>>([]);
}

public sealed class WikidataGameIdentityResolver:IWikidataGameIdentityResolver
{
    private const string Api="https://www.wikidata.org/w/api.php";
    private readonly HttpClient http;private readonly string cacheDirectory;private readonly TimeSpan timeout;private readonly TimeSpan directTimeout;private readonly TimeSpan retryDelay;private readonly int maxAttempts;private readonly Func<TimeSpan,CancellationToken,Task> delay;
    public WikidataGameIdentityResolver(HttpClient http,AppPaths paths,TimeSpan? timeout=null,TimeSpan? retryDelay=null,int maxAttempts=3,Func<TimeSpan,CancellationToken,Task>? delay=null)
    {
        this.http=http;cacheDirectory=Path.Combine(paths.MetadataCacheDirectory,"WikidataIdentity");this.timeout=timeout??TimeSpan.FromSeconds(8);directTimeout=TimeSpan.FromSeconds(Math.Clamp(this.timeout.TotalSeconds,1,4));this.retryDelay=retryDelay??TimeSpan.FromMilliseconds(250);this.maxAttempts=Math.Clamp(maxAttempts,1,4);this.delay=delay??Task.Delay;if(!http.DefaultRequestHeaders.UserAgent.Any())http.DefaultRequestHeaders.UserAgent.ParseAdd("GameSyncHub/0.5.6i");if(!http.DefaultRequestHeaders.AcceptLanguage.Any())http.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("es"));
    }

    public async Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default)
        =>(await ResolveAllAsync(queries,companyName,year,ct)).FirstOrDefault();

    public async Task<IReadOnlyList<WikidataGameIdentity>> ResolveDirectAsync(string canonicalTitle,string? companyName,int? year,CancellationToken ct=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalTitle);var hash=Hash("direct|"+Normalize(canonicalTitle)+"|"+Normalize(companyName)+"|"+year?.ToString(CultureInfo.InvariantCulture));var cachePath=Path.Combine(cacheDirectory,$"direct-{hash}.json");var cached=await ReadSetCacheAsync(cachePath,ct);if(cached.Count>0)return cached;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);budget.CancelAfter(directTimeout);
        try
        {
            foreach(var site in new[]{"enwiki","eswiki"})
            {
                var url=$"{Api}?action=wbgetentities&sites={site}&titles={Uri.EscapeDataString(canonicalTitle)}&redirects=yes&props=labels%7Caliases%7Cclaims%7Csitelinks&languages=es%7Cen%7Cmul&sitefilter=eswiki%7Cenwiki&format=json&origin=*";using var document=await GetJsonAsync(url,budget.Token);if(!document.RootElement.TryGetProperty("entities",out var entities))continue;var identities=await LoadCandidatesFromEntitiesAsync(entities,canonicalTitle,companyName,year,budget.Token,true,false);if(identities.Count==0)continue;var result=identities.OrderByDescending(value=>value.Score).Take(3).ToArray();await WriteSetCacheAsync(cachePath,result,ct);return result;
            }
            foreach(var language in new[]{"es","en"})
            {
                var ids=await SearchIdsAsync(canonicalTitle,language,budget.Token);if(ids.Count==0)continue;var identities=await LoadCandidatesAsync(ids,canonicalTitle,companyName,year,budget.Token,false);if(identities.Count==0)continue;var result=identities.OrderByDescending(value=>value.Score).Take(3).ToArray();await WriteSetCacheAsync(cachePath,result,ct);return result;
            }
            return [];
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return [];}
    }

    public async Task<IReadOnlyList<WikidataGameIdentity>> ResolveAllAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default)
    {
        foreach(var query in queries.Where(value=>!string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase).Take(6))
        {
            var hash=Hash(Normalize(query)+"|"+Normalize(companyName)+"|"+year?.ToString(CultureInfo.InvariantCulture));var cachePath=Path.Combine(cacheDirectory,$"resolution-set-{hash}.json");var cached=await ReadSetCacheAsync(cachePath,ct);if(cached.Count>0)return cached;var legacy=await ReadCacheAsync(Path.Combine(cacheDirectory,$"resolution-{hash}.json"),ct);var discovered=new Dictionary<string,WikidataGameIdentity>(StringComparer.OrdinalIgnoreCase);if(legacy is not null)discovered[legacy.AppId]=legacy;
            foreach(var language in new[]{"es","en"})
            {
                var ids=await SearchIdsAsync(query,language,ct);if(ids.Count==0)continue;var candidates=await LoadCandidatesAsync(ids,query,companyName,year,ct);var relatedIds=await LoadRelatedEditionIdsAsync(ids,ct);if(relatedIds.Count>0)candidates=candidates.Concat(await LoadCandidatesAsync(relatedIds,query,companyName,year,ct)).ToArray();foreach(var candidate in candidates.Where(IsPlayableEdition).OrderByDescending(value=>value.Score))if(!discovered.TryGetValue(candidate.AppId,out var previous)||candidate.Score>previous.Score)discovered[candidate.AppId]=candidate;
            }
            if(discovered.Count==0)continue;var result=new List<WikidataGameIdentity>();foreach(var candidate in discovered.Values.OrderByDescending(value=>value.Score).Take(6)){var enriched=candidate;if(!string.IsNullOrWhiteSpace(candidate.DescriptionSourceUrl)){var description=await ReadSpanishWikipediaAsync(candidate.DescriptionSourceUrl,ct);if(!string.IsNullOrWhiteSpace(description))enriched=candidate with{Description=description};}result.Add(enriched);}await WriteSetCacheAsync(cachePath,result,ct);return result;
        }
        return [];
    }

    private async Task<IReadOnlyList<string>> LoadRelatedEditionIdsAsync(IReadOnlyList<string> ids,CancellationToken ct)
    {
        using var document=await GetEntitiesAsync(ids,ct);if(!document.RootElement.TryGetProperty("entities",out var entities))return [];var result=new HashSet<string>(StringComparer.Ordinal);foreach(var property in entities.EnumerateObject())foreach(var relation in EditionRelations)foreach(var id in ClaimEntityIds(property.Value,relation))result.Add(id);return result.Take(24).ToArray();
    }

    private async Task<IReadOnlyList<string>> SearchIdsAsync(string query,string language,CancellationToken ct)
    {
        var url=$"{Api}?action=wbsearchentities&search={Uri.EscapeDataString(query)}&language={language}&uselang={language}&type=item&limit=8&format=json&origin=*";using var document=await GetJsonAsync(url,ct);return document.RootElement.TryGetProperty("search",out var search)&&search.ValueKind==JsonValueKind.Array?search.EnumerateArray().Select(value=>String(value,"id")).Where(value=>value is not null).Cast<string>().Distinct().ToArray():[];
    }
    private async Task<IReadOnlyList<WikidataGameIdentity>> LoadCandidatesAsync(IReadOnlyList<string> ids,string query,string? companyName,int? year,CancellationToken ct,bool loadRelatedLabels=true)
    {
        using var document=await GetEntitiesAsync(ids,ct);if(!document.RootElement.TryGetProperty("entities",out var entities))return [];return await LoadCandidatesFromEntitiesAsync(entities,query,companyName,year,ct,false,loadRelatedLabels);
    }
    private async Task<IReadOnlyList<WikidataGameIdentity>> LoadCandidatesFromEntitiesAsync(JsonElement entities,string query,string? companyName,int? year,CancellationToken ct,bool allowCanonicalTitleFallback=false,bool loadRelatedLabels=true)
    {
        var raw=new List<RawEntity>();var related=new HashSet<string>();
        foreach(var property in entities.EnumerateObject())
        {
            var entity=property.Value;if(!ClaimEntityIds(entity,"P31").Contains("Q7889",StringComparer.Ordinal))continue;var appId=ClaimStrings(entity,"P1733").Select(SteamInstallationIdentityResolver.ValidAppId).FirstOrDefault(value=>value is not null);if(appId is null)continue;var title=LocalizedValue(entity,"labels");if(string.IsNullOrWhiteSpace(title)&&allowCanonicalTitleFallback)title=query;if(string.IsNullOrWhiteSpace(title)||IsAccessoryTitle(title))continue;var aliases=LocalizedArray(entity,"aliases");var developers=ClaimEntityIds(entity,"P178");var publishers=ClaimEntityIds(entity,"P123");var platforms=ClaimEntityIds(entity,"P400");foreach(var id in developers.Concat(publishers).Concat(platforms))related.Add(id);raw.Add(new(property.Name,appId,title,aliases,developers,publishers,platforms,ClaimDate(entity,"P577"),SpanishSitelink(entity)));
        }
        var labels=!loadRelatedLabels||related.Count==0?new Dictionary<string,string>():await LoadLabelsAsync(related.ToArray(),ct);var result=new List<WikidataGameIdentity>();
        foreach(var entity in raw)
        {
            var developer=entity.Developers.Select(id=>labels.GetValueOrDefault(id)).FirstOrDefault(value=>value is not null);var publisher=entity.Publishers.Select(id=>labels.GetValueOrDefault(id)).FirstOrDefault(value=>value is not null);var platforms=entity.Platforms.Select(id=>labels.GetValueOrDefault(id)).Where(value=>value is not null).Cast<string>().ToArray();var titleScore=entity.Aliases.Append(entity.Title).Max(value=>TitleScore(query,value));if(titleScore<.62)continue;var score=titleScore*100;if(CompanyMatches(companyName,developer,publisher))score+=18;if(year.HasValue&&entity.ReleaseDate?.Year==year)score+=5;if(platforms.Any(value=>value.Contains("Windows",StringComparison.OrdinalIgnoreCase)||value.Contains("PC",StringComparison.OrdinalIgnoreCase)))score+=2;var wiki=entity.WikipediaTitle is null?null:$"https://es.wikipedia.org/wiki/{Uri.EscapeDataString(entity.WikipediaTitle.Replace(' ','_'))}";result.Add(new(entity.Id,entity.AppId,entity.Title,entity.Aliases,developer,publisher,entity.ReleaseDate,platforms,null,wiki,score));
        }
        return result;
    }
    private async Task<Dictionary<string,string>> LoadLabelsAsync(IReadOnlyList<string> ids,CancellationToken ct)
    {
        using var document=await GetEntitiesAsync(ids,ct);var result=new Dictionary<string,string>();if(!document.RootElement.TryGetProperty("entities",out var entities))return result;foreach(var property in entities.EnumerateObject())if(LocalizedValue(property.Value,"labels") is { } label)result[property.Name]=label;return result;
    }
    private Task<JsonDocument> GetEntitiesAsync(IReadOnlyList<string> ids,CancellationToken ct)=>GetJsonAsync($"{Api}?action=wbgetentities&ids={Uri.EscapeDataString(string.Join('|',ids))}&props=labels%7Caliases%7Cclaims%7Csitelinks&languages=es%7Cen%7Cmul&sitefilter=eswiki&format=json&origin=*",ct);
    private async Task<string?> ReadSpanishWikipediaAsync(string pageUrl,CancellationToken ct)
    {
        var title=Uri.UnescapeDataString(new Uri(pageUrl).AbsolutePath.TrimStart('/')).Replace('_',' ');var url=$"https://es.wikipedia.org/w/api.php?action=query&prop=extracts&exintro=1&explaintext=1&redirects=1&format=json&titles={Uri.EscapeDataString(title)}";using var document=await GetJsonAsync(url,ct);if(!document.RootElement.TryGetProperty("query",out var query)||!query.TryGetProperty("pages",out var pages))return null;foreach(var page in pages.EnumerateObject())if(page.Value.TryGetProperty("extract",out var extract)&&extract.ValueKind==JsonValueKind.String)return extract.GetString();return null;
    }
    private async Task<JsonDocument> GetJsonAsync(string url,CancellationToken ct)
    {
        for(var attempt=1;attempt<=maxAttempts;attempt++)try
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct);linked.CancelAfter(timeout);using var response=await http.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,linked.Token);if(response.IsSuccessStatusCode){var stream=await response.Content.ReadAsStreamAsync(ct);return await JsonDocument.ParseAsync(stream,cancellationToken:ct);}if(!Transient(response.StatusCode)||attempt==maxAttempts)throw Failure(response.StatusCode);var wait=response.Headers.RetryAfter?.Delta??TimeSpan.FromMilliseconds(retryDelay.TotalMilliseconds*attempt);await delay(TimeSpan.FromMilliseconds(Math.Min(2000,wait.TotalMilliseconds)),ct);
        }
        catch(OperationCanceledException ex) when(!ct.IsCancellationRequested){if(attempt==maxAttempts)throw new MetadataProviderException(MetadataFailureKind.Timeout,"Wikidata agotó el tiempo de espera.",ex);await delay(TimeSpan.FromMilliseconds(retryDelay.TotalMilliseconds*attempt),ct);}
        catch(HttpRequestException ex){if(attempt==maxAttempts)throw new MetadataProviderException(MetadataFailureKind.Network,"No se pudo conectar con Wikidata.",ex);await delay(TimeSpan.FromMilliseconds(retryDelay.TotalMilliseconds*attempt),ct);}
        catch(JsonException ex){if(attempt==maxAttempts)throw new MetadataProviderException(MetadataFailureKind.InvalidResponse,"Wikidata devolvió JSON no válido.",ex);await delay(TimeSpan.FromMilliseconds(retryDelay.TotalMilliseconds*attempt),ct);}
        throw new MetadataProviderException(MetadataFailureKind.Network,"No se pudo conectar con Wikidata.");
    }
    private async Task<WikidataGameIdentity?> ReadCacheAsync(string path,CancellationToken ct){if(!File.Exists(path))return null;try{var value=JsonSerializer.Deserialize<WikidataGameIdentity>(await File.ReadAllTextAsync(path,ct));return value is not null&&SteamInstallationIdentityResolver.ValidAppId(value.AppId) is not null?value:null;}catch(JsonException){return null;}}
    private static async Task WriteCacheAsync(string path,WikidataGameIdentity value,CancellationToken ct){Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";try{await File.WriteAllTextAsync(temporary,JsonSerializer.Serialize(value),ct);File.Move(temporary,path,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}}
    private static async Task<IReadOnlyList<WikidataGameIdentity>> ReadSetCacheAsync(string path,CancellationToken ct){if(!File.Exists(path))return [];try{return (JsonSerializer.Deserialize<WikidataGameIdentity[]>(await File.ReadAllTextAsync(path,ct))??[]).Where(value=>SteamInstallationIdentityResolver.ValidAppId(value.AppId) is not null).GroupBy(value=>value.AppId,StringComparer.OrdinalIgnoreCase).Select(value=>value.OrderByDescending(item=>item.Score).First()).ToArray();}catch(JsonException){return [];}}
    private static async Task WriteSetCacheAsync(string path,IReadOnlyList<WikidataGameIdentity> values,CancellationToken ct){Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";try{await File.WriteAllTextAsync(temporary,JsonSerializer.Serialize(values),ct);File.Move(temporary,path,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}}
    private static IReadOnlyList<string> ClaimEntityIds(JsonElement entity,string property)=>Claims(entity,property).Select(value=>value.ValueKind==JsonValueKind.Object&&value.TryGetProperty("id",out var id)?id.GetString():null).Where(value=>value is not null).Cast<string>().ToArray();
    private static IReadOnlyList<string> ClaimStrings(JsonElement entity,string property)=>Claims(entity,property).Select(value=>value.ValueKind==JsonValueKind.String?value.GetString():null).Where(value=>value is not null).Cast<string>().ToArray();
    private static IEnumerable<JsonElement> Claims(JsonElement entity,string property){if(!entity.TryGetProperty("claims",out var claims)||!claims.TryGetProperty(property,out var values)||values.ValueKind!=JsonValueKind.Array)yield break;foreach(var claim in values.EnumerateArray())if(claim.TryGetProperty("mainsnak",out var snak)&&snak.TryGetProperty("datavalue",out var data)&&data.TryGetProperty("value",out var value))yield return value;}
    private static string? LocalizedValue(JsonElement entity,string property){if(!entity.TryGetProperty(property,out var values))return null;foreach(var language in new[]{"es","en","mul"})if(values.TryGetProperty(language,out var item)&&item.TryGetProperty("value",out var value))return value.GetString();return null;}
    private static IReadOnlyList<string> LocalizedArray(JsonElement entity,string property){if(!entity.TryGetProperty(property,out var values))return [];var result=new List<string>();foreach(var language in new[]{"es","en","mul"})if(values.TryGetProperty(language,out var items)&&items.ValueKind==JsonValueKind.Array)result.AddRange(items.EnumerateArray().Select(value=>String(value,"value")).Where(value=>value is not null).Cast<string>());return result.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();}
    private static DateTimeOffset? ClaimDate(JsonElement entity,string property){var value=Claims(entity,property).Select(item=>item.ValueKind==JsonValueKind.Object&&item.TryGetProperty("time",out var time)?time.GetString():null).FirstOrDefault(item=>item is not null);return value is not null&&DateTimeOffset.TryParse(value.TrimStart('+'),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var date)?date:null;}
    private static string? SpanishSitelink(JsonElement entity)=>entity.TryGetProperty("sitelinks",out var links)&&links.TryGetProperty("eswiki",out var wiki)?String(wiki,"title"):null;
    private static string? String(JsonElement value,string property)=>value.TryGetProperty(property,out var item)&&item.ValueKind==JsonValueKind.String?item.GetString():null;
    private static double TitleScore(string expected,string actual){var left=Normalize(expected);var right=Normalize(actual);if(left==right)return 1;if(left.Contains(right,StringComparison.Ordinal)||right.Contains(left,StringComparison.Ordinal))return .86;var a=left.Split(' ',StringSplitOptions.RemoveEmptyEntries).ToHashSet();var b=right.Split(' ',StringSplitOptions.RemoveEmptyEntries).ToHashSet();return a.Count==0||b.Count==0?0:(double)a.Intersect(b).Count()/a.Union(b).Count();}
    private static bool IsPlayableEdition(WikidataGameIdentity identity)=>!IsAccessoryTitle(identity.Title)&&identity.Aliases.Append(identity.Title).Any(value=>!IsAccessoryTitle(value));
    private static bool IsAccessoryTitle(string value){var words=Normalize(value).Split(' ',StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);return AccessoryTokens.Any(words.Contains);}
    private static bool CompanyMatches(string? company,params string?[] values){if(string.IsNullOrWhiteSpace(company))return false;var expected=Normalize(company).Split(' ').Where(value=>value.Length>2&&!CompanyNoise.Contains(value)).ToHashSet();return values.Where(value=>!string.IsNullOrWhiteSpace(value)).Any(value=>Normalize(value).Split(' ').Any(expected.Contains));}
    private static string Normalize(string? value)=>GameMetadataAssistant.NormalizeSearchText(value).Replace("\u0394","DELTA",StringComparison.OrdinalIgnoreCase).Replace("\u2206","DELTA",StringComparison.OrdinalIgnoreCase).ToUpperInvariant();
    private static bool Transient(HttpStatusCode status)=>status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests||(int)status>=500;
    private static MetadataProviderException Failure(HttpStatusCode status)=>new(status==HttpStatusCode.TooManyRequests?MetadataFailureKind.RateLimited:(int)status>=500?MetadataFailureKind.Server:MetadataFailureKind.InvalidResponse,$"Wikidata respondió {(int)status}.");
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..20];
    private static readonly HashSet<string> CompanyNoise=new(["INC","LTD","LLC","CORP","ENTERTAINMENT","STUDIOS","STUDIO"],StringComparer.OrdinalIgnoreCase);
    private static readonly string[] EditionRelations=["P155","P156","P629","P747","P1365","P1366"];
    private static readonly HashSet<string> AccessoryTokens=new(["DLC","SOUNDTRACK","DEMO","TRIAL","PACK","EXPANSION","ARTBOOK","ADDON","BUNDLE"],StringComparer.OrdinalIgnoreCase);
    private sealed record RawEntity(string Id,string AppId,string Title,IReadOnlyList<string> Aliases,IReadOnlyList<string> Developers,IReadOnlyList<string> Publishers,IReadOnlyList<string> Platforms,DateTimeOffset? ReleaseDate,string? WikipediaTitle);
}
