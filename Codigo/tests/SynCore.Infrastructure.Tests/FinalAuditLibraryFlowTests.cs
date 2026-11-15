using System.Reflection;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class FinalAuditLibraryFlowTests
{
    [Fact]
    public async Task SearchDuringInitialRefreshCanFinishWithAVisibleEmptyState()
    {
        var fixture=new Fixture();var read=new TaskCompletionSource<IReadOnlyList<Game>>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Games.NextAll=read.Task;var refresh=fixture.Model.RefreshAsync();
        fixture.Model.SearchText="Sin coincidencias";var search=fixture.Model.LibraryRefreshCompletion;
        fixture.Games.Requests[0].SetResult([]);await search;
        read.SetResult([fixture.Game]);await refresh;
        Assert.Empty(fixture.Model.LibraryGames);Assert.False(fixture.Model.IsLibraryLoading);
        Assert.False(fixture.Model.IsLibraryLoadingEmpty);Assert.True(fixture.Model.IsLibraryEmpty);
    }

    [Fact]
    public async Task AFailedCurrentSearchShowsItsErrorInsteadOfAnEndlessLoadingState()
    {
        var fixture=new Fixture();fixture.Model.SearchText="Consulta inicial";var search=fixture.Model.LibraryRefreshCompletion;
        fixture.Games.Requests[0].SetException(new IOException("Lectura sintética interrumpida"));await search;
        Assert.False(fixture.Model.IsLibraryLoading);Assert.True(fixture.Model.IsLibraryErrorEmpty);
        Assert.Contains("Lectura sintética interrumpida",fixture.Model.LibraryLoadError);
    }

    [Fact]
    public async Task ANewSuccessfulSearchClearsThePreviousLibraryError()
    {
        var fixture=new Fixture();typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(fixture.Model,false);
        fixture.Model.SearchText="Error";var failed=fixture.Model.LibraryRefreshCompletion;
        fixture.Games.Requests[0].SetException(new IOException("Fallo temporal"));await failed;
        Assert.True(fixture.Model.IsLibraryErrorEmpty);
        fixture.Model.SearchText="Juego";var retry=fixture.Model.LibraryRefreshCompletion;
        fixture.Games.Requests[1].SetResult([fixture.Game]);await retry;
        Assert.Equal(fixture.Game.Id,Assert.Single(fixture.Model.LibraryGames).Game.Id);
        Assert.Null(fixture.Model.LibraryLoadError);Assert.False(fixture.Model.IsLibraryLoadFailed);
    }

    private sealed class Fixture
    {
        public MainViewModel Model{get;}=new(true);
        public GatedGames Games{get;}=new();
        public Game Game{get;}=new(){Name="Juego de auditoría"};
        public Fixture()
        {
            Games.All=[Game];Set("games",Games);
            var installations=Stub<IGameInstallationRepository>();var profiles=Stub<ISaveProfileRepository>();var cloud=Stub<ICloudStateRepository>();
            Set("installations",installations);Set("profiles",profiles);Set("cloudState",cloud);Set("sessions",Stub<IGameSessionRepository>());
            Set("library",Stub<ILibraryService>());Set("remoteLibrary",Stub<IRemoteLibraryService>());
            Set("audit",Stub<IAuditTrailService>());Set("launcher",Stub<IGameLauncherService>());Set("categoryRepository",Stub<ICategoryRepository>());
            Set("googleDrive",Stub<IGoogleDriveAccountService>((method,_)=>method.Name=="GetStatusAsync"?Task.FromResult(new GoogleDriveAccountStatus(GoogleDriveConnectionState.NotConfigured,"Sintético")):null));
            var paths=new AppPaths(false,Path.Combine(Path.GetTempPath(),"SynCore-FinalAudit-Library-"+Guid.NewGuid().ToString("N")));
            Set("paths",paths);Set("cloudStatus",new GameCloudStatusService(Games,installations,profiles,cloud,paths));
        }
        private void Set(string name,object value)=>typeof(MainViewModel).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(Model,value);
    }

    private sealed class GatedGames:IGameRepository
    {
        public IReadOnlyList<Game> All=[];
        public Task<IReadOnlyList<Game>>? NextAll;
        public List<TaskCompletionSource<IReadOnlyList<Game>>> Requests{get;}=[];
        public Task<IReadOnlyList<Game>> QueryAsync(GameQuery query,CancellationToken ct=default)
        {
            var request=new TaskCompletionSource<IReadOnlyList<Game>>(TaskCreationOptions.RunContinuationsAsynchronously);
            Requests.Add(request);return request.Task;
        }
        public Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken ct=default){var pending=NextAll;NextAll=null;return pending??Task.FromResult(All);}
        public Task<Game?> GetAsync(Guid id,CancellationToken ct=default)=>Task.FromResult(All.FirstOrDefault(value=>value.Id==id));
        public Task UpsertAsync(Game game,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task DeleteRecordAsync(Guid id,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<int> CountAsync(CancellationToken ct=default)=>Task.FromResult(All.Count);
    }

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
