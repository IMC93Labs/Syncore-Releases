using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.App.Services;

internal enum VisualPreviewVariant { Thumbnail,Preview }

internal sealed record VisualPreviewCacheRequest(Guid GameId,VisualAssetLogicalType Type,string Identity,string? PreviewSource,string? ThumbnailSource,int Priority=0)
{
    internal string Source(VisualPreviewVariant variant)=>variant==VisualPreviewVariant.Thumbnail?ThumbnailSource??PreviewSource??"":PreviewSource??ThumbnailSource??"";
}

internal static class VisualPreviewImageCache
{
    internal const int ThumbnailPixelWidth=320;
    internal const int DecodePixelWidth=1200;
    internal const int MaxMemoryEntries=48;
    internal const long MaxMemoryBytes=128L*1024*1024;
    internal const long MaxDiskBytes=768L*1024*1024;
    internal const int MaxDiskEntries=2048;
    private static readonly HttpClient Http=new(){Timeout=TimeSpan.FromSeconds(15)};
    private static readonly PersistentVisualPreviewStore Store=new(CacheRoot,(uri,ct)=>Http.GetByteArrayAsync(uri,ct));
    internal static string CacheRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),ProductIdentity.InternalProductKey,"Cache","Visuals");

    internal static VisualPreviewCacheRequest Request(Guid gameId,VisualAssetLogicalType type,RankedVisualCandidate ranked,string? appliedPath=null,int priority=0)
    {
        var candidate=ranked.Candidate;var preview=!string.IsNullOrWhiteSpace(appliedPath)?appliedPath:!string.IsNullOrWhiteSpace(candidate.OriginalUrl)?candidate.OriginalUrl:candidate.LocalPath??candidate.ThumbnailUrl;var thumbnail=!string.IsNullOrWhiteSpace(appliedPath)?appliedPath:!string.IsNullOrWhiteSpace(candidate.ThumbnailUrl)?candidate.ThumbnailUrl:candidate.LocalPath??candidate.OriginalUrl;
        var identity=string.Join('|',candidate.Provider,candidate.ProviderAssetId,candidate.SourceKind,candidate.OriginalUrl,candidate.ThumbnailUrl,LocalIdentity(candidate.LocalPath),candidate.Width,candidate.Height,candidate.MimeType);return new(gameId,type,identity,preview,thumbnail,priority);
    }

    internal static IReadOnlyList<VisualPreviewCacheRequest> Requests(Game game,IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> rankings,bool priority=false)
    {
        var result=new List<VisualPreviewCacheRequest>();
        foreach(var type in new[]{VisualAssetLogicalType.Cover,VisualAssetLogicalType.FullscreenBackground,VisualAssetLogicalType.Logo})
        {
            var current=type switch{VisualAssetLogicalType.Cover=>game.CoverPath,VisualAssetLogicalType.FullscreenBackground=>game.FullscreenBackgroundPath??game.BackgroundPath,_=>game.LogoPath};
            if(!string.IsNullOrWhiteSpace(current)){var value=new UnifiedVisualCandidate(type,"actual",null,"Selección actual",null,current,0,0,null,null,0,[],true);result.Add(Request(game.Id,type,new(value,0,"Asset actual"),current,priority?3:2));}
            if(rankings.TryGetValue(type,out var candidates))result.AddRange(candidates.Select(value=>Request(game.Id,type,value,null,priority?3:1)));
        }
        return result.GroupBy(CacheScopeKey,StringComparer.OrdinalIgnoreCase).Select(value=>value.First()).ToArray();
    }

    internal static ImageSource? TryGet(VisualPreviewCacheRequest request,VisualPreviewVariant variant=VisualPreviewVariant.Preview)=>Store.TryGet(request,variant);
    internal static Task<ImageSource?> LoadAsync(VisualPreviewCacheRequest request,VisualPreviewVariant variant=VisualPreviewVariant.Preview,CancellationToken ct=default)=>Store.LoadAsync(request,variant,ct);
    internal static Task PreloadAsync(IEnumerable<VisualPreviewCacheRequest> requests,CancellationToken ct=default)=>Store.PreloadAsync(requests,ct);
    internal static void QueueWarmup(Game game,IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> rankings,bool priority=false)=>Store.Queue(Requests(game,rankings,priority));
    internal static void QueueLibraryWarmup(IEnumerable<Game> games,IUnifiedVisualAssetSelector selector){var values=games.ToArray();if(values.Length==0)return;var requests=new List<VisualPreviewCacheRequest>();for(var index=0;index<values.Length;index++)requests.AddRange(Requests(values[index],selector.GetRankings(values[index].Id),index==0));Store.Queue(requests);}

    // Compatibilidad con llamadas RC14 y pruebas existentes.
    internal static ImageSource? TryGet(string? source)=>string.IsNullOrWhiteSpace(source)?null:TryGet(Legacy(source));
    internal static Task<ImageSource?> LoadAsync(string? source,CancellationToken ct=default)=>string.IsNullOrWhiteSpace(source)?Task.FromResult<ImageSource?>(null):LoadAsync(Legacy(source),VisualPreviewVariant.Preview,ct);
    internal static Task PreloadAsync(IEnumerable<string?> sources,CancellationToken ct=default)=>PreloadAsync(sources.Where(value=>!string.IsNullOrWhiteSpace(value)).Select(value=>Legacy(value!)),ct);
    private static VisualPreviewCacheRequest Legacy(string source)=>new(Guid.Empty,VisualAssetLogicalType.Cover,"legacy|"+LocalIdentity(source),source,source);
    private static string CacheScopeKey(VisualPreviewCacheRequest request)=>$"{request.GameId:N}|{request.Type}|{Store.Key(request)}";
    private static string LocalIdentity(string? source){if(string.IsNullOrWhiteSpace(source)||Uri.TryCreate(source,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https")return source??"";try{var path=Path.GetFullPath(source);var info=new FileInfo(path);return $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";}catch{return source;}}
}

internal sealed class PersistentVisualPreviewStore
{
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
    private readonly string root;private readonly Func<Uri,CancellationToken,Task<byte[]>> remoteReader;private readonly Action<string> touchFile;private readonly TimeSpan touchInterval;private readonly object gate=new();private readonly Dictionary<string,CachedPreview> memory=new(StringComparer.OrdinalIgnoreCase);private readonly Dictionary<string,DateTime> touched=new(StringComparer.OrdinalIgnoreCase);private readonly ConcurrentDictionary<string,Task<bool>> inFlight=new(StringComparer.OrdinalIgnoreCase);private readonly ConcurrentDictionary<string,Task<byte[]>> sourceInFlight=new(StringComparer.OrdinalIgnoreCase);private readonly SemaphoreSlim indexGate=new(1,1);private long accessSequence,memoryBytes;
    private sealed record CachedPreview(ImageSource Image,long Bytes,long Access);
    private sealed record CacheIndex(int SchemaVersion,List<CacheIndexEntry> Entries);
    private sealed record CacheIndexEntry(string Key,string Type,string Variant,string IdentityHash,string ContentSha256,string FileName,int Width,int Height,bool HasAlpha,DateTimeOffset UpdatedUtc);

    internal PersistentVisualPreviewStore(string root,Func<Uri,CancellationToken,Task<byte[]>> remoteReader,Action<string>? touchFile=null,TimeSpan? touchInterval=null){this.root=Path.GetFullPath(root);this.remoteReader=remoteReader;this.touchFile=touchFile??Touch;this.touchInterval=touchInterval??TimeSpan.FromMinutes(5);}
    internal string Key(VisualPreviewCacheRequest request)=>Hash(request.Identity);
    internal string Root=>root;
    internal int MemoryEntryCount{get{lock(gate)return memory.Count;}}
    internal long MemoryByteCount{get{lock(gate)return memoryBytes;}}

    internal ImageSource? TryGet(VisualPreviewCacheRequest request,VisualPreviewVariant variant)
    {
        var path=CachedPath(request,variant);if(path is null)return null;var memoryKey=MemoryKey(path);
        ImageSource? memoryImage=null;lock(gate)if(memory.TryGetValue(memoryKey,out var cached)){memory[memoryKey]=cached with{Access=++accessSequence};memoryImage=cached.Image;}if(memoryImage is not null){TouchIfDue(path);return memoryImage;}
        try{var image=DecodeFile(path,variant==VisualPreviewVariant.Thumbnail?VisualPreviewImageCache.ThumbnailPixelWidth:VisualPreviewImageCache.DecodePixelWidth);Remember(memoryKey,image);TouchIfDue(path);return image;}catch{TryDelete(path);return null;}
    }

    internal async Task<ImageSource?> LoadAsync(VisualPreviewCacheRequest request,VisualPreviewVariant variant,CancellationToken ct=default)
    {
        if(TryGet(request,variant) is{} cached)return cached;var source=request.PreviewSource??request.ThumbnailSource;if(string.IsNullOrWhiteSpace(source))return null;var flightKey=$"{request.GameId:N}|{request.Type}|{Key(request)}";var task=inFlight.GetOrAdd(flightKey,_=>CreateAllAsync(request,source));
        try{if(!await task.WaitAsync(ct).ConfigureAwait(false))return null;return TryGet(request,variant);}catch(OperationCanceledException){throw;}catch{return null;}finally{if(task.IsCompleted)inFlight.TryRemove(new(flightKey,task));}
    }

    internal async Task PreloadAsync(IEnumerable<VisualPreviewCacheRequest> requests,CancellationToken ct=default)
    {
        var values=requests.Where(value=>!string.IsNullOrWhiteSpace(value.PreviewSource)||!string.IsNullOrWhiteSpace(value.ThumbnailSource)).GroupBy(value=>$"{value.GameId:N}|{value.Type}|{Key(value)}",StringComparer.OrdinalIgnoreCase).Select(value=>value.OrderByDescending(item=>item.Priority).First()).OrderByDescending(value=>value.Priority).ToArray();if(values.Length==0){Directory.CreateDirectory(root);return;}
        await Parallel.ForEachAsync(values,new ParallelOptions{CancellationToken=ct,MaxDegreeOfParallelism=4},async(value,token)=>{_=await LoadAsync(value,VisualPreviewVariant.Thumbnail,token).ConfigureAwait(false);}).ConfigureAwait(false);
        await Parallel.ForEachAsync(values,new ParallelOptions{CancellationToken=ct,MaxDegreeOfParallelism=3},async(value,token)=>{_=await LoadAsync(value,VisualPreviewVariant.Preview,token).ConfigureAwait(false);}).ConfigureAwait(false);Prune();
    }

    internal void Queue(IEnumerable<VisualPreviewCacheRequest> requests){var values=requests.ToArray();_=Task.Run(async()=>{try{await PreloadAsync(values).ConfigureAwait(false);}catch{}});}

    private async Task<bool> CreateAllAsync(VisualPreviewCacheRequest request,string source)
    {
        var bytes=await ReadSourceAsync(source).ConfigureAwait(false);if(bytes.Length==0)return false;var inspected=SteamArtworkQuality.TryInspect(bytes,out var info);var alpha=inspected&&info.HasAlpha;var contentHash=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();foreach(var variant in new[]{VisualPreviewVariant.Thumbnail,VisualPreviewVariant.Preview})await CreateVariantAsync(request,variant,bytes,alpha,contentHash).ConfigureAwait(false);return true;
    }

    private async Task CreateVariantAsync(VisualPreviewCacheRequest request,VisualPreviewVariant variant,byte[] bytes,bool alpha,string contentHash)
    {
        if(TryGet(request,variant) is not null)return;var width=variant==VisualPreviewVariant.Thumbnail?VisualPreviewImageCache.ThumbnailPixelWidth:VisualPreviewImageCache.DecodePixelWidth;var image=Decode(bytes,width);var extension=alpha?"png":"jpg";var directory=DirectoryFor(request);Directory.CreateDirectory(directory);var path=Path.Combine(directory,$"{Key(request)}.{VariantName(variant)}.{extension}");var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";try{Encode((BitmapSource)image,temporary,alpha);File.Move(temporary,path,true);Remember(MemoryKey(path),image);await UpdateIndexAsync(request,variant,path,(BitmapSource)image,alpha,contentHash).ConfigureAwait(false);}finally{TryDelete(temporary);}
    }

    private async Task<byte[]> ReadSourceAsync(string source)
    {
        if(Uri.TryCreate(source,UriKind.Absolute,out var uri)&&uri.Scheme is "http" or "https"){var task=sourceInFlight.GetOrAdd(uri.AbsoluteUri,_=>remoteReader(uri,CancellationToken.None));try{return await task.ConfigureAwait(false);}finally{if(task.IsCompleted)sourceInFlight.TryRemove(new(uri.AbsoluteUri,task));}}
        return await File.ReadAllBytesAsync(Path.GetFullPath(source)).ConfigureAwait(false);
    }

    private async Task UpdateIndexAsync(VisualPreviewCacheRequest request,VisualPreviewVariant variant,string path,BitmapSource image,bool alpha,string contentHash)
    {
        await indexGate.WaitAsync().ConfigureAwait(false);try{var directory=DirectoryFor(request);var indexPath=Path.Combine(directory,"index.json");CacheIndex index;try{index=File.Exists(indexPath)?JsonSerializer.Deserialize<CacheIndex>(await File.ReadAllBytesAsync(indexPath).ConfigureAwait(false))??new(1,[]):new(1,[]);}catch{index=new(1,[]);}var key=Key(request);index.Entries.RemoveAll(value=>value.Key==key&&value.Variant==VariantName(variant));index.Entries.Add(new(key,request.Type.ToString(),VariantName(variant),Hash(request.Identity),contentHash,Path.GetFileName(path),image.PixelWidth,image.PixelHeight,alpha,DateTimeOffset.UtcNow));var temporary=indexPath+".tmp";await File.WriteAllBytesAsync(temporary,JsonSerializer.SerializeToUtf8Bytes(index,JsonOptions)).ConfigureAwait(false);File.Move(temporary,indexPath,true);}finally{indexGate.Release();}
    }

    private string DirectoryFor(VisualPreviewCacheRequest request)=>Path.Combine(root,request.GameId==Guid.Empty?"_shared":request.GameId.ToString("N"),request.Type.ToString());
    private string? CachedPath(VisualPreviewCacheRequest request,VisualPreviewVariant variant){var basePath=Path.Combine(DirectoryFor(request),$"{Key(request)}.{VariantName(variant)}");foreach(var extension in new[]{"png","jpg"}){var path=basePath+"."+extension;if(File.Exists(path))return path;}return null;}
    private static string VariantName(VisualPreviewVariant value)=>value==VisualPreviewVariant.Thumbnail?"thumbnail":"preview";
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static string MemoryKey(string path){var info=new FileInfo(path);return $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";}
    private void Remember(string key,ImageSource image){var bitmap=(BitmapSource)image;var bytes=Math.Max(1L,(long)bitmap.PixelWidth*bitmap.PixelHeight*4);lock(gate){if(memory.Remove(key,out var prior))memoryBytes-=prior.Bytes;memory[key]=new(image,bytes,++accessSequence);memoryBytes+=bytes;foreach(var remove in memory.OrderBy(value=>value.Value.Access).Select(value=>value.Key).ToArray()){if(memory.Count<=VisualPreviewImageCache.MaxMemoryEntries&&memoryBytes<=VisualPreviewImageCache.MaxMemoryBytes)break;if(memory.Remove(remove,out var old))memoryBytes-=old.Bytes;}}}
    private void TouchIfDue(string path){var now=DateTime.UtcNow;lock(gate){if(touched.TryGetValue(path,out var previous)&&now-previous<touchInterval)return;touched[path]=now;}touchFile(path);}
    private static ImageSource Decode(byte[] bytes,int width){using var stream=new MemoryStream(bytes,false);var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelWidth=width;image.StreamSource=stream;image.EndInit();image.Freeze();return image;}
    private static ImageSource DecodeFile(string path,int width){using var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelWidth=width;image.StreamSource=stream;image.EndInit();image.Freeze();return image;}
    private static void Encode(BitmapSource image,string path,bool alpha){BitmapEncoder encoder=alpha?new PngBitmapEncoder():new JpegBitmapEncoder{QualityLevel=88};encoder.Frames.Add(BitmapFrame.Create(image));using var stream=File.Create(path);encoder.Save(stream);}
    private void Prune(){try{if(!Directory.Exists(root))return;var files=new DirectoryInfo(root).EnumerateFiles("*.*",SearchOption.AllDirectories).Where(value=>value.Extension is ".png" or ".jpg").OrderByDescending(value=>value.LastAccessTimeUtc).ToArray();long bytes=0;for(var index=0;index<files.Length;index++){bytes+=files[index].Length;if(index<VisualPreviewImageCache.MaxDiskEntries&&bytes<=VisualPreviewImageCache.MaxDiskBytes&&files[index].LastAccessTimeUtc>DateTime.UtcNow.AddDays(-120))continue;TryDelete(files[index].FullName);}CleanIndexes();}catch(IOException){}catch(UnauthorizedAccessException){}}
    private void CleanIndexes(){foreach(var path in Directory.EnumerateFiles(root,"index.json",SearchOption.AllDirectories)){try{var index=JsonSerializer.Deserialize<CacheIndex>(File.ReadAllBytes(path));if(index is null)continue;index.Entries.RemoveAll(value=>!File.Exists(Path.Combine(Path.GetDirectoryName(path)!,value.FileName)));if(index.Entries.Count==0){File.Delete(path);continue;}var temporary=path+".tmp";File.WriteAllBytes(temporary,JsonSerializer.SerializeToUtf8Bytes(index,JsonOptions));File.Move(temporary,path,true);}catch{}}}
    private static void Touch(string path){try{File.SetLastAccessTimeUtc(path,DateTime.UtcNow);}catch{}}
    private static void TryDelete(string path){try{if(File.Exists(path))File.Delete(path);}catch{}}
}
