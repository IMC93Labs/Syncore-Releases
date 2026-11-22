using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class Dlss5BackendRevisionTests
{
    private static string Bundled()
    {
        for(var dir=new DirectoryInfo(AppContext.BaseDirectory);dir is not null;dir=dir.Parent)
        {var candidate=Path.Combine(dir.FullName,"tools","Dlss5SwapperBackend");if(File.Exists(Path.Combine(candidate,"index.js")))return candidate;}
        throw new DirectoryNotFoundException();
    }
    [Dlss5BackendTheory][InlineData(4,false)][InlineData(5,false)][InlineData(6,false)][InlineData(7,true)]
    public async Task PreviousBackendOrMissingRevisionCannotOverrideCurrentBackend(int revision,bool missingRevision)
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-nr-revision-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            var candidate=Path.Combine(root,"old");Directory.CreateDirectory(candidate);
            var file=Path.Combine(candidate,"old.txt");await File.WriteAllTextAsync(file,"inert previous backend");
            var release=new Dlss5SwapperRelease("2.2.9",Dlss5SwapperClient.ReviewedCommit,1,new string('0',64),new Uri("https://example.invalid/old.zip"),AdapterRevision:revision);
            var node=JsonNode.Parse(JsonSerializer.Serialize(new{directory=candidate,release,files=new Dictionary<string,string>{{"old.txt",Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file)))}}}))!;
            if(missingRevision)node["release"]!.AsObject().Remove("AdapterRevision");
            var pointer=Path.Combine(root,"current.json");var before=node.ToJsonString();await File.WriteAllTextAsync(pointer,before);
            using var client=Dlss5SwapperBackendUpdater.CreateActiveClient(Bundled(),root);
            Assert.Equal(Dlss5SwapperClient.AdapterRevision,(await client.CallAsync("GetVersion")).GetProperty("adapterRevision").GetInt32());
            Assert.Equal(before,await File.ReadAllTextAsync(pointer));Assert.Equal("inert previous backend",await File.ReadAllTextAsync(file));
        }
        finally{Directory.Delete(root,true);}
    }
}
