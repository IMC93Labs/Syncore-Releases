using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SteamSuggestionMarkupTests
{
    private sealed class Html(string body):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(body)});
    }

    // Markup copied from Steam's current answer: the class attribute carries a trailing space.
    [Theory] [InlineData("match_name ")] [InlineData("match_name")]
    public async Task SuggestionsAreReadWithTheCurrentAndThePreviousMarkup(string css)
    {
        var body=$"""<a class="match match_app"  data-ds-appid="436780" href="https://store.steampowered.com/app/436780/"><div class="{css}">Tavern Keeper 🍻</div><div class="match_img"><img src="https://example.test/capsule.jpg"></div></a>""";
        var root=Path.Combine(Path.GetTempPath(),"syncore-suggest-"+Guid.NewGuid().ToString("N"));
        try
        {
            using var http=new HttpClient(new Html(body));
            var game=Assert.Single(await new SteamPublicMetadataProvider(http,new AppPaths(true,root)).SearchFallbackAsync("Tavern Keper"));
            Assert.Equal("436780",game.ExternalId);Assert.Equal("Tavern Keeper 🍻",game.SuggestedName);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
