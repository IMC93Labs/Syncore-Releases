using System.Reflection;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LibraryRefreshRc11Tests
{
    [Theory]
    [InlineData("search")]
    [InlineData("filter")]
    [InlineData("sort")]
    [InlineData("category")]
    public async Task NewerQueryWinsWhenOlderResultArrivesLast(string kind)
    {
        var f=new Fixture();Change(f.Vm,kind,false);var a=f.Vm.LibraryRefreshCompletion;var first=Assert.Single(f.Games.Requests);
        Change(f.Vm,kind,true);var b=f.Vm.LibraryRefreshCompletion;var second=f.Games.Requests[1];
        switch(kind)
        {
            case "search":Assert.Equal("B",second.Query.Search);break;
            case "filter":Assert.True(second.Query.Favorites);break;
            case "sort":Assert.Equal("Modified",second.Query.SortBy);break;
            default:Assert.Equal("B",second.Query.Category);break;
        }
        f.Games.All=[f.B];second.Result.SetResult([f.B]);await b;
        Assert.Equal(f.B.Id,Assert.Single(f.Vm.LibraryGames).Game.Id);
        first.Result.SetResult([f.A]);await a;
        Assert.Equal(f.B.Id,Assert.Single(f.Vm.LibraryGames).Game.Id);
        Assert.Equal(f.B.Id,Assert.Single(f.Vm.FavoriteGames).Game.Id);
        Assert.Equal(f.B.Id,Assert.Single(f.Vm.RecentGames).Game.Id);
    }

    [Fact]
    public async Task RapidSearchABCOnlyCPublishesEvenWhenBAndAFinishLater()
    {
        var f=new Fixture();f.Vm.SearchText="A";var a=f.Vm.LibraryRefreshCompletion;
        f.Vm.SearchText="B";var b=f.Vm.LibraryRefreshCompletion;f.Vm.SearchText="C";var c=f.Vm.LibraryRefreshCompletion;
        var game=new Game{Name="C"};f.Games.All=[game];f.Games.Requests[2].Result.SetResult([game]);await c;
        f.Games.Requests[1].Result.SetResult([f.B]);await b;f.Games.Requests[0].Result.SetResult([f.A]);await a;
        Assert.Equal("C",Assert.Single(f.Vm.LibraryGames).Game.Name);
    }

    [Fact]
    public async Task LateQueryFailureDoesNotOverwriteNewerResultOrStatus()
    {
        var f=new Fixture();f.Vm.SearchText="A";var a=f.Vm.LibraryRefreshCompletion;
        f.Vm.SearchText="B";var b=f.Vm.LibraryRefreshCompletion;f.Games.All=[f.B];f.Games.Requests[1].Result.SetResult([f.B]);await b;
        var status=f.Vm.Status;f.Games.Requests[0].Result.SetException(new IOException("stale error"));await a;
        Assert.Equal(status,f.Vm.Status);Assert.Equal(f.B.Id,Assert.Single(f.Vm.LibraryGames).Game.Id);
    }

    [Fact]
    public async Task SessionRefreshStartedBeforeSearchCannotStartANewGenerationWhenItFinishes()
    {
        var f=new Fixture();var oldRead=new TaskCompletionSource<IReadOnlyList<Game>>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Games.NextAll=oldRead.Task;var old=f.Vm.RefreshAsync();
        f.Vm.SearchText="B";var newer=f.Vm.LibraryRefreshCompletion;f.Games.All=[f.B];Assert.Single(f.Games.Requests).Result.SetResult([f.B]);await newer;
        oldRead.SetResult([f.A]);await old;
        Assert.Single(f.Games.Requests);Assert.Equal(f.B.Id,Assert.Single(f.Vm.LibraryGames).Game.Id);Assert.Equal(f.B.Id,Assert.Single(f.Vm.Games).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateHealthResponseCannotInsertGameExcludedByCurrentSearch(bool manual)
    {
        var f=new Fixture();var health=new TaskCompletionSource<SaveHealthResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Set("saveHealth",Stub<ISaveHealthCheckService>((_,_)=>health.Task));
        var old=manual?(Task)typeof(MainViewModel).GetMethod("CheckSaveHealthAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(f.Vm,null)!:f.Vm.RefreshGameHealthAsync(f.A.Id);
        f.Vm.SearchText="B";var newer=f.Vm.LibraryRefreshCompletion;f.Games.All=[f.B];Assert.Single(f.Games.Requests).Result.SetResult([f.B]);await newer;
        health.SetResult(new(f.A.Id,default,"fake health",null,null,null,false,"local"));await old;
        var cache=(Dictionary<Guid,SaveHealthResult>)typeof(MainViewModel).GetField("saveHealthResults",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.Vm)!;
        Assert.False(cache.ContainsKey(f.A.Id));
        Assert.Single(f.Games.Requests);Assert.Equal(f.B.Id,Assert.Single(f.Vm.LibraryGames).Game.Id);Assert.Equal(f.B.Id,Assert.Single(f.Vm.Games).Id);
    }

    [Fact]
    public async Task CurrentHealthRefreshStillProjectsHealthWithoutIgnoringFilter()
    {
        var f=new Fixture();f.Set("saveHealth",Stub<ISaveHealthCheckService>((_,_)=>Task.FromResult(new SaveHealthResult(f.A.Id,default,"fresh health",null,null,null,false,"local"))));
        f.Games.All=[f.A,f.B];var unchanged=new LibraryGameItem(f.B,null);
        f.Vm.LibraryGames.Add(new(f.A,null));f.Vm.LibraryGames.Add(unchanged);
        var events=new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        f.Vm.LibraryGames.CollectionChanged+=(_,e)=>events.Add(e.Action);
        var refresh=f.Vm.RefreshGameHealthAsync(f.A.Id);f.Games.Requests[0].Result.SetResult([f.A,f.B]);await refresh;
        Assert.Equal([System.Collections.Specialized.NotifyCollectionChangedAction.Replace],events);
        Assert.Same(unchanged,f.Vm.LibraryGames[1]);
        Assert.Equal("fresh health",f.Vm.LibraryGames[0].SaveHealthDetails);
    }

    private static void Change(MainViewModel vm,string kind,bool newer)
    {
        switch(kind)
        {
            case "search":vm.SearchText=newer?"B":"A";break;
            case "filter":vm.LibraryFilter=newer?"Favoritos":"Todos";break;
            case "sort":vm.LibrarySort=newer?"Modificados":"Nombre";break;
            default:vm.SelectedCategory=new GameCategory{Name=newer?"B":"A"};break;
        }
    }

    private sealed class Fixture
    {
        internal MainViewModel Vm{get;}=new(true);
        internal GatedGames Games{get;}=new();
        internal Game A{get;}=new(){Name="A"};
        internal Game B{get;}=new(){Name="B",IsFavorite=true,LastPlayedUtc=DateTimeOffset.UtcNow};
        internal Fixture()
        {
            Games.All=[A];Set("games",Games);
            var installs=Stub<IGameInstallationRepository>();var profiles=Stub<ISaveProfileRepository>();var cloud=Stub<ICloudStateRepository>();
            Set("installations",installs);Set("profiles",profiles);Set("cloudState",cloud);Set("sessions",Stub<IGameSessionRepository>());
            Set("library",Stub<ILibraryService>());Set("remoteLibrary",Stub<IRemoteLibraryService>());
            Set("audit",Stub<IAuditTrailService>());Set("launcher",Stub<IGameLauncherService>());Set("categoryRepository",Stub<ICategoryRepository>());
            Set("googleDrive",Stub<IGoogleDriveAccountService>((method,_)=>method.Name=="GetStatusAsync"?Task.FromResult(new GoogleDriveAccountStatus(GoogleDriveConnectionState.NotConfigured,"fake")):null));
            var paths=new AppPaths(false,Path.Combine(Path.GetTempPath(),"GSH-RC11-UI",Guid.NewGuid().ToString("N")));
            Set("paths",paths);Set("cloudStatus",new GameCloudStatusService(Games,installs,profiles,cloud,paths));
        }
        internal void Set(string name,object value)=>typeof(MainViewModel).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(Vm,value);
    }

    private sealed class GatedGames:IGameRepository
    {
        internal IReadOnlyList<Game> All=[];
        internal Task<IReadOnlyList<Game>>? NextAll;
        internal List<Request> Requests{get;}=[];
        public Task<IReadOnlyList<Game>> QueryAsync(GameQuery query,CancellationToken ct=default){var request=new Request(query);Requests.Add(request);return request.Result.Task;}
        public Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken ct=default){var result=NextAll;NextAll=null;return result??Task.FromResult(All);}
        public Task<Game?> GetAsync(Guid id,CancellationToken ct=default)=>Task.FromResult(All.FirstOrDefault(g=>g.Id==id));
        public Task UpsertAsync(Game game,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task DeleteRecordAsync(Guid id,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<int> CountAsync(CancellationToken ct=default)=>Task.FromResult(All.Count);
    }
    private sealed record Request(GameQuery Query)
    { internal TaskCompletionSource<IReadOnlyList<Game>> Result{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously); }

    private static T Stub<T>(Func<MethodInfo,object?[]?,object?>? invoke=null) where T:class
    {
        var result=DispatchProxy.Create<T,EmptyProxy>();((EmptyProxy)(object)result).Handler=invoke;return result;
    }
    public class EmptyProxy:DispatchProxy
    {
        internal Func<MethodInfo,object?[]?,object?>? Handler;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            var supplied=Handler?.Invoke(method!,args);if(supplied is not null)return supplied;
            var type=method!.ReturnType;if(type==typeof(void))return null;if(type==typeof(Task))return Task.CompletedTask;
            if(type.IsGenericType&&type.GetGenericTypeDefinition()==typeof(Task<>))
            {
                var valueType=type.GenericTypeArguments[0];object? value=valueType.IsValueType?Activator.CreateInstance(valueType):null;
                if(valueType.IsGenericType&&valueType.GetGenericTypeDefinition()==typeof(IReadOnlyList<>))value=Array.CreateInstance(valueType.GenericTypeArguments[0],0);
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(valueType).Invoke(null,[value]);
            }
            return type.IsValueType?Activator.CreateInstance(type):null;
        }
    }
}
