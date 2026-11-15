using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class FinalAuditVisualFlowTests
{
    [Fact]
    public void LateCandidateCannotReplaceRestoredAutomaticSelection()=>WpfTestHost.Run(async()=>
    {
        var selector=new GatedSelector();var window=Picker(selector);var pending=Confirm(window,0);
        Invoke(window,"RestoreAutomatic_Click",window,new RoutedEventArgs());
        Assert.True(selector.Requests[0].Token.IsCancellationRequested);
        selector.Complete(0);await pending;
        Assert.True(Assert.Single(window.Changes).RestoreAutomatic);
    });

    [Fact]
    public void OutOfOrderCandidateCompletionsKeepTheLatestChoice()=>WpfTestHost.Run(async()=>
    {
        var selector=new GatedSelector();var window=Picker(selector);var older=Confirm(window,0);var newer=Confirm(window,1);
        Assert.True(selector.Requests[0].Token.IsCancellationRequested);
        selector.Complete(1);await newer;selector.Complete(0);await older;
        Assert.Equal("candidate-2",Assert.Single(window.Changes).RemoteSelection!.ProviderAssetId);
    });

    [Fact]
    public void ClosingPickerDiscardsALatePreparedCandidate()=>WpfTestHost.Run(async()=>
    {
        var selector=new GatedSelector();var window=Picker(selector);var pending=Confirm(window,0);window.Close();
        Assert.True(selector.Requests[0].Token.IsCancellationRequested);
        selector.Complete(0);await pending;
        Assert.Empty(window.Changes);
    });

    [Fact]
    public void PreparationFailureKeepsPickerUsableWithoutEscapingTheClickHandler()=>WpfTestHost.Run(async()=>
    {
        var selector=new GatedSelector();var window=Picker(selector);var pending=Confirm(window,0);
        selector.Requests[0].Result.SetException(new IOException("Proveedor de prueba no disponible"));
        var failure=await Record.ExceptionAsync(()=>pending);
        Assert.Null(failure);Assert.Empty(window.Changes);
        Assert.Contains("No se pudo",((TextBlock)window.FindName("PreviewStatus")).Text);
        var retry=Confirm(window,1);selector.Complete(1);await retry;
        Assert.Equal("candidate-2",Assert.Single(window.Changes).RemoteSelection!.ProviderAssetId);
    });

    [Fact]
    public void GalleryWithoutCurrentArtworkCountsEveryAvailableAlternative()=>WpfTestHost.Run(()=>
    {
        var window=Picker(new GatedSelector());
        Assert.Equal(2,window.Candidates.Count);Assert.All(window.Candidates,value=>Assert.False(value.IsCurrent));
        Assert.StartsWith("2 alternativa",((TextBlock)window.FindName("CandidateCountText")).Text);
    });

    [Theory]
    [InlineData("window.main.placement")]
    [InlineData("library.desktop.presentation")]
    public void FailedClosePersistenceDoesNotMakeTheNextCaptionCloseDisposeTheWindow(string key)=>WpfTestHost.Run(async()=>
    {
        var root=Path.Combine(Path.GetTempPath(),"SynCore-FinalAudit-Close-"+Guid.NewGuid().ToString("N"));
        var paths=new AppPaths(true,root);var settings=new MemorySettings();
        var background=new BackgroundPreferencesService(settings,new FakeAutoStartManager(paths));
        await background.InitializeAsync(Environment.ProcessPath!);
        await background.SaveAsync(background.Current with{ShowTrayNotice=false});
        var factory=new WindowFactory(settings,()=>new MainWindow(new MainViewModel(true),true));
        using var instances=new ApplicationInstanceCoordinator(paths);var shell=new ShellSessionStateCoordinator();
        var coordinator=new MainWindowCoordinator(factory,instances,background,new WindowPlacementService(settings),shell);
        var original=Application.Current.MainWindow;
        try
        {
            await coordinator.ShowOrActivateAsync();var window=coordinator.Current!;
            settings.FailKey=key;
            Assert.IsType<IOException>(await Record.ExceptionAsync(coordinator.CloseUiAsync));
            Assert.Same(window,coordinator.Current);Assert.True(window.IsVisible);
            settings.FailKey=null;
            await coordinator.RequestUserCloseAsync();
            await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Assert.Same(window,coordinator.Current);Assert.False(window.IsVisible);
            Assert.Equal(ShellSessionState.ResidentHidden,shell.State);
        }
        finally
        {
            settings.FailKey=null;await coordinator.CloseUiAsync();Application.Current.MainWindow=original;
            if(Directory.Exists(root))Directory.Delete(root,true);
        }
    });

    private static VisualCandidatePickerWindow Picker(GatedSelector selector)
    {
        var window=new VisualCandidatePickerWindow(new Game{Name="Juego de auditoría"},VisualAssetLogicalType.Cover,
            selector.GetRankings(Guid.Empty),selector,null,new StubTheme());
        return window;
    }

    private static Task Confirm(VisualCandidatePickerWindow window,int index)
    {
        ((ListBox)window.FindName("CandidateList")).SelectedItem=window.Candidates[index];
        return (Task)Invoke(window,"ConfirmSelectedCandidateAsync")!;
    }

    private static object? Invoke(object target,string name,params object[] values)=>target.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(target,values);
    private sealed class StubTheme:IWindowThemeService{public void Attach(Window window){}}
    private sealed class WindowFactory(MemorySettings settings,Func<MainWindow> create):IServiceProvider
    {
        public object? GetService(Type type)=>type==typeof(ISettingsRepository)?settings:type==typeof(MainWindow)?create():null;
    }
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];
        public string? FailKey{get;set;}
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string? value,CancellationToken ct=default)
        {
            if(key==FailKey)throw new IOException("Fallo de persistencia sintético");
            values[key]=value;return Task.CompletedTask;
        }
    }

    private sealed class GatedSelector:IUnifiedVisualAssetSelector
    {
        private static readonly IReadOnlyList<RankedVisualCandidate> Candidates=Enumerable.Range(1,2).Select(index=>
            new RankedVisualCandidate(new(VisualAssetLogicalType.Cover,"synthetic","candidate-"+index,"Grid",null,
                @"C:\SynCore-Synthetic-Missing\candidate-"+index+".png",600,900,"image/png",false,1,[]),100-index,"Fixture")).ToArray();
        public List<Request> Requests{get;}=[];
        public Task<AutomaticVisualAssetSelection?> PrepareCandidateAsync(Guid gameId,VisualAssetLogicalType target,RankedVisualCandidate candidate,CancellationToken ct=default)
        {
            var result=new TaskCompletionSource<AutomaticVisualAssetSelection?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Requests.Add(new(candidate,ct,result));return result.Task;
        }
        public void Complete(int index)
        {
            var value=Requests[index].Candidate.Candidate;
            Requests[index].Result.SetResult(new("Cover","Cover",value.Provider,value.ProviderAssetId,null,value.LocalPath!,600,900,2d/3,"image/png","png","synthetic",1,100,"Fixture",DateTimeOffset.UtcNow));
        }
        public IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> GetRankings(Guid gameId)=>new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>{{VisualAssetLogicalType.Cover,Candidates}};
        public AutomaticVisualAssetSelection? GetAppliedSelection(Guid gameId,VisualAssetLogicalType type)=>null;
        public Task<UnifiedVisualSelectionResult> SelectAndApplyAsync(Game game,GameMetadata? steam,SteamGridDbCandidateSet? steamGridDb,TheGamesDbCandidateSet? theGamesDb,string? executableIcon,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task ApplyPreparedManualAsync(Game game,VisualAssetLogicalType target,AutomaticVisualAssetSelection selection,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<bool> RestoreAutomaticAsync(Game game,VisualAssetLogicalType target,CancellationToken ct=default)=>throw new NotSupportedException();
        public void CleanupUncommitted(Guid gameId){}
        public sealed record Request(RankedVisualCandidate Candidate,CancellationToken Token,TaskCompletionSource<AutomaticVisualAssetSelection?> Result);
    }
}
