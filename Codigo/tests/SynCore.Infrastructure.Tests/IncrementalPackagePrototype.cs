using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.Infrastructure.Tests;

// Laboratory only: one content-addressed ZIP entry per file, plus its directory trailer.
// Reconstructs the EXACT sealed package, avoiding recompression/runtime compatibility assumptions.
public class IncrementalPackagePrototype:DispatchProxy
{
    public IImmutableCloudStore Inner=null!;public IGoogleDriveApi Api=null!;public string Folder="";public AppPaths Paths=null!;
    public Func<Task>? AfterObjects;
    public sealed record Part(string Id,string Hash,int Length);
    public sealed record Manifest(Guid GameId,Guid SaveSetId,string PackageId,string PackageHash,Part[] Parts);
    protected override object? Invoke(MethodInfo? method,object?[]? args)
    {
        if(method!.Name==nameof(IImmutableCloudStore.PutPackageAsync))return Put((SavePackageRecord)args![0]!, (CancellationToken)args[1]!);
        if(method.Name==nameof(IImmutableCloudStore.OpenPackageAsync))return Open((Guid)args![0]!, (string)args[1]!, (CancellationToken)args[2]!);
        // Retain all versions and referenced objects. No experimental or productive GC.
        if(method.Name==nameof(IImmutableCloudStore.CollectGarbageAsync))return Task.FromResult<IReadOnlyList<string>>([]);
        try{return method.Invoke(Inner,args);}catch(TargetInvocationException e)when(e.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}
    }
    private async Task Put(SavePackageRecord package,CancellationToken ct)
    {
        var codec=new SavePackageCodec();var valid=await codec.ValidateAsync(package.LocalPath,package.GameId,package.SaveSetId,ct);
        if(valid.PackageHash!=package.PackageHash)throw new InvalidDataException("Local package hash mismatch");
        var existing=await Api.ListAsync(Folder,Props("manifest",package.GameId,package.PackageId),ct);
        if(existing.Count>1)throw new InvalidDataException("Duplicate manifest identity");
        if(existing.Count==1){await using var verified=await Open(package.GameId,package.PackageId,ct);if(Convert.ToHexString(await SHA256.HashDataAsync(verified,ct))!=package.PackageHash)throw new InvalidDataException("Existing manifest does not match sealed package");return;}
        var content=await File.ReadAllBytesAsync(package.LocalPath,ct);var pieces=Split(content);
        var inventory=await Api.ListAsync(Folder,Props("object",package.GameId),ct);
        var known=inventory.GroupBy(i=>i.AppProperties["prototypeHash"]).ToDictionary(g=>g.Key,g=>g.Single());
        var hashes=pieces.Select(bytes=>Convert.ToHexString(SHA256.HashData(bytes))).ToArray();
        var objects=new System.Collections.Concurrent.ConcurrentDictionary<string,Part>();
        // This inventory is only a lookup. All bytes, including reused entries, are verified.
        await Parallel.ForEachAsync(Enumerable.Range(0,pieces.Length).GroupBy(i=>hashes[i]).Select(g=>g.First()),new ParallelOptions{MaxDegreeOfParallelism=Api is GoogleDriveApiClient?4:1,CancellationToken=ct},async(i,token)=>
        {
            var bytes=pieces[i];var hash=Convert.ToHexString(SHA256.HashData(bytes));GoogleDriveItem item;
            if(known.TryGetValue(hash,out var found))item=found;
            else
            {
                var path=Path.Combine(Paths.TempDirectory,hash+".part");await File.WriteAllBytesAsync(path,bytes,token);var props=Props("object",package.GameId);props["prototypeHash"]=hash;
                item=await Api.UploadAsync(new(package.OperationId,Folder,hash+".part",path,"application/octet-stream",props),token);
            }
            var downloaded=await Api.DownloadAsync(item.Id,token);
            if(downloaded.Length!=bytes.Length||Convert.ToHexString(SHA256.HashData(downloaded))!=hash)throw new InvalidDataException("Corrupt package object");
            objects[hash]=new(item.Id,hash,bytes.Length);
        });
        var parts=hashes.Select(hash=>objects[hash]).ToArray();
        if(AfterObjects is not null)await AfterObjects();
        var manifest=new Manifest(package.GameId,package.SaveSetId,package.PackageId,package.PackageHash,parts);var json=JsonSerializer.SerializeToUtf8Bytes(manifest);var local=Path.Combine(Paths.TempDirectory,package.PackageId+".index");await File.WriteAllBytesAsync(local,json,ct);
        var uploaded=await Api.UploadAsync(new(package.OperationId,Folder,package.PackageId+".index",local,"application/json",Props("manifest",package.GameId,package.PackageId)),ct);
        var confirmed=await Api.DownloadAsync(uploaded.Id,ct);if(!json.AsSpan().SequenceEqual(confirmed))throw new InvalidDataException("Manifest verification failed");
    }
    private async Task<Stream> Open(Guid game,string packageId,CancellationToken ct)
    {
        var items=await Api.ListAsync(Folder,Props("manifest",game,packageId),ct);
        if(items.Count==0)return await Inner.OpenPackageAsync(game,packageId,ct); // legacy checkpoint retained
        if(items.Count!=1)throw new InvalidDataException("Duplicate manifest identity");
        var manifest=JsonSerializer.Deserialize<Manifest>(await Api.DownloadAsync(items[0].Id,ct))??throw new InvalidDataException("Missing manifest");
        if(manifest.GameId!=game||manifest.PackageId!=packageId||manifest.Parts.Length==0||manifest.Parts.Length>100000||manifest.Parts.Any(p=>p.Length<0)||manifest.Parts.Sum(p=>(long)p.Length)>256L*1024*1024)throw new InvalidDataException("Invalid prototype manifest");
        var result=new MemoryStream();
        try
        {
            var pieces=new byte[manifest.Parts.Length][];
            await Parallel.ForEachAsync(Enumerable.Range(0,pieces.Length),new ParallelOptions{MaxDegreeOfParallelism=Api is GoogleDriveApiClient?4:1,CancellationToken=ct},async(i,token)=>{var part=manifest.Parts[i];var bytes=await Api.DownloadAsync(part.Id,token);if(bytes.Length!=part.Length||Convert.ToHexString(SHA256.HashData(bytes))!=part.Hash)throw new InvalidDataException("Corrupt referenced object");pieces[i]=bytes;});
            foreach(var bytes in pieces)await result.WriteAsync(bytes,ct);
            if(Convert.ToHexString(SHA256.HashData(result.GetBuffer().AsSpan(0,(int)result.Length)))!=manifest.PackageHash)throw new InvalidDataException("Reconstructed package hash mismatch");
            result.Position=0;return result;
        }
        catch{result.Dispose();throw;}
    }
    private static Dictionary<string,string> Props(string type,Guid game,string? package=null)
    {
        var result=new Dictionary<string,string>{{"prototype","entry-index-v1"},{"prototypeType",type},{"prototypeGame",game.ToString("N")}};if(package is not null)result["prototypePackage"]=package;return result;
    }
    internal static byte[][] Split(byte[] bytes)
    {
        // Conservative prototype limit; ZIP64 is rejected, never silently truncated.
        if(bytes.Length>256*1024*1024)throw new InvalidDataException("Prototype package size limit");
        var end=-1;for(var i=bytes.Length-22;i>=Math.Max(0,bytes.Length-65557);i--)if(U32(bytes,i)==0x06054b50&&i+22+U16(bytes,i+20)==bytes.Length){end=i;break;}
        if(end<0||U16(bytes,end+4)!=0||U16(bytes,end+6)!=0)throw new InvalidDataException("Unsupported ZIP layout");
        var count=U16(bytes,end+10);var directory=checked((int)U32(bytes,end+16));if(count==65535||directory<0||directory>=end)throw new InvalidDataException("ZIP64 unsupported in prototype");
        var offsets=new List<int>();var cursor=directory;
        for(var i=0;i<count;i++){if(cursor+46>bytes.Length||U32(bytes,cursor)!=0x02014b50)throw new InvalidDataException("Invalid ZIP directory");offsets.Add(checked((int)U32(bytes,cursor+42)));cursor+=46+U16(bytes,cursor+28)+U16(bytes,cursor+30)+U16(bytes,cursor+32);}
        offsets.Sort();if(offsets.Count==0||offsets[0]!=0||offsets.Distinct().Count()!=offsets.Count||offsets[^1]>=directory)throw new InvalidDataException("Invalid ZIP offsets");offsets.Add(directory);offsets.Add(bytes.Length);
        return Enumerable.Range(0,offsets.Count-1).Select(i=>bytes[offsets[i]..offsets[i+1]]).ToArray();
    }
    private static uint U32(byte[] b,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(offset,4));
    private static ushort U16(byte[] b,int offset)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(offset,2));
}
