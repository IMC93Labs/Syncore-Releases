using System.Net;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveStableMediaTypeTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-drive-media-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("application/octet-stream")]
    [InlineData("application/json")]
    [InlineData("image/png")]
    public async Task ResumableUploadDeclaresRequestedMimeAndAcceptsDrivesObservedZipClassification(string mime)
    {
        Directory.CreateDirectory(root);var bytes=new byte[]{0x50,0x4b,3,4,0,1,2};var file=Path.Combine(root,"synthetic.gshpack");await File.WriteAllBytesAsync(file,bytes);
        string? declared=null;var puts=0;
        using var http=new HttpClient(new Handler(async(request,ct)=>
        {
            if(request.Method==HttpMethod.Post)
            {
                using var json=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));declared=json.RootElement.TryGetProperty("mimeType",out var value)?value.GetString():null;
                Assert.Equal(mime,request.Headers.GetValues("X-Upload-Content-Type").Single());
                var response=new HttpResponseMessage(HttpStatusCode.OK);response.Headers.Location=new Uri("http://127.0.0.1:43871/session/upload");return response;
            }
            Assert.Equal(HttpMethod.Put,request.Method);Assert.Equal(mime,request.Content!.Headers.ContentType?.MediaType);Assert.Equal(bytes,await request.Content.ReadAsByteArrayAsync(ct));puts++;
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{id="owned-file",name="synthetic.gshpack",mimeType=mime=="application/octet-stream"?"application/x-zip":declared??"application/x-zip",parents=new[]{"parent"},appProperties=new{},size=bytes.Length}),Encoding.UTF8,"application/json")};
        }));
        var uploaded=await Client(http).UploadAsync(new(Guid.NewGuid(),"parent","synthetic.gshpack",file,mime,new Dictionary<string,string>()));
        Assert.Equal(1,puts);Assert.Equal(mime,declared);Assert.Equal(mime=="application/octet-stream"?"application/x-zip":mime,uploaded.MimeType);
    }

    [Theory]
    [InlineData("package","application/octet-stream")]
    [InlineData("orphan-package","application/octet-stream")]
    [InlineData("cloud-state","application/json")]
    [InlineData("commit","application/json")]
    public async Task ConditionalRepairDeclaresTheSameMimeInMetadataAndMedia(string type,string mime)
    {
        var bytes=new byte[]{0x50,0x4b,3,4,0,1};string? declared=null;
        using var http=new HttpClient(new Handler(async(request,ct)=>
        {
            Assert.Equal("\"strong\"",request.Headers.GetValues("If-Match").Single());var parts=Assert.IsAssignableFrom<MultipartContent>(request.Content).ToArray();
            using var json=JsonDocument.Parse(await parts[0].ReadAsByteArrayAsync(ct));declared=json.RootElement.TryGetProperty("mimeType",out var value)?value.GetString():null;
            Assert.Equal(mime,parts[1].Headers.ContentType!.MediaType);Assert.Equal(bytes,await parts[1].ReadAsByteArrayAsync(ct));return new(HttpStatusCode.OK);
        }));
        await Client(http).WriteConditionalAsync("owned-file",bytes,new Dictionary<string,string>{{"gshType",type}},"\"strong\"",CancellationToken.None);
        Assert.Equal(mime,declared);
    }

    private GoogleDriveApiClient Client(HttpClient http)
    {
        var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();var endpoints=GoogleApiEndpoints.ForTest(new Uri("http://127.0.0.1:43871/"),paths);
        var token=new GoogleAccessTokenProvider(new MemoryCredentialStore(),new GoogleOAuthService(http,new NoCallbackBrowser(),endpoints));token.SetTransient("synthetic-token",DateTimeOffset.UtcNow.AddHours(1));
        return new(http,token,endpoints,new GoogleUploadSessionStore(paths));
    }
    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Assert.True(request.RequestUri!.IsLoopback);return send(request,ct);}
    }
}
