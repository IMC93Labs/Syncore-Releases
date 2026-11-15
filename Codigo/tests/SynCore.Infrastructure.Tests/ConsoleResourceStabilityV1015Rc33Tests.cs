using SynCore.App.Services;
using SynCore.Infrastructure;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleResourceStabilityV1015Rc33Tests
{
    [Fact]
    public async Task OneHundredRamCacheHitsDoNotWriteOneHundredAccessTimestamps()
    {
        var root=TemporaryRoot();var source=SourceImage();var touches=0;var request=new VisualPreviewCacheRequest(Guid.NewGuid(),VisualAssetLogicalType.Cover,"touch-stress",source,source);
        try
        {
            var store=new PersistentVisualPreviewStore(root,(uri,ct)=>throw new InvalidOperationException(),_=>touches++,TimeSpan.FromMinutes(5));Assert.NotNull(await store.LoadAsync(request,VisualPreviewVariant.Preview));
            for(var index=0;index<100;index++)Assert.NotNull(store.TryGet(request,VisualPreviewVariant.Preview));
            Assert.Equal(1,touches);
        }
        finally{Delete(root);}
    }

    [Fact]
    public async Task PreviewRamCacheRemainsInsideBothLimitsUnderCandidateStress()
    {
        var root=TemporaryRoot();var source=SourceImage();var requests=Enumerable.Range(0,30).Select(index=>new VisualPreviewCacheRequest(Guid.NewGuid(),VisualAssetLogicalType.Cover,"stress-"+index,source,source)).ToArray();
        try
        {
            var store=new PersistentVisualPreviewStore(root,(uri,ct)=>throw new InvalidOperationException());await store.PreloadAsync(requests);
            Assert.InRange(store.MemoryEntryCount,1,VisualPreviewImageCache.MaxMemoryEntries);Assert.InRange(store.MemoryByteCount,1,VisualPreviewImageCache.MaxMemoryBytes);
        }
        finally{Delete(root);}
    }

    [Fact]
    public void SelectorsCancelPreviewWarmupAndOriginalPreparationWhenClosed()
    {
        var desktop=AppFile("VisualCandidatePickerWindow.xaml.cs");var console=AppFile("ConsoleGameEditorOverlay.xaml.cs");
        foreach(var source in new[]{desktop,console}){Assert.Contains("previewLoadCancellation",source);Assert.Contains("warmupCancellation",source);Assert.Contains("searchCancellation",source);Assert.Contains("CancelDispose",source);Assert.Contains("LoadAsync(choice.CacheRequest,VisualPreviewVariant.Preview,token)",source);Assert.Contains("PreloadAsync(choices.Select(value=>value.CacheRequest),token)",source);Assert.Contains("RefreshAsync(",source);Assert.Contains("ct:token",source);}
        Assert.Contains("OnClosed(EventArgs e){CancelDispose(ref previewCancellation)",desktop);Assert.Contains("CancelDispose(ref searchCancellation);CancelPreviewLoads()",desktop);Assert.Contains("ReleaseResources()",console);
    }

    [Fact]
    public void ShellDisposesDelaysEditorResourcesAndDispatcherTimerHandlers()
    {
        var model=AppFile("ConsoleShellViewModel.cs");var window=AppFile("ConsoleShellWindow.xaml.cs");
        Assert.Contains("CompleteDelay(ref selectionDelay,owner)",model);Assert.Contains("CompleteDelay(ref inputNoticeDelay,owner)",model);Assert.Contains("CompleteDelay(ref notificationDelay,owner)",model);Assert.Contains("CancelDelay(ref selectionDelay)",model);
        Assert.Contains("clockTimer.Tick+=ClockTimer_Tick",window);Assert.Contains("clockTimer.Tick-=ClockTimer_Tick",window);Assert.Contains("ConsoleEditor.ReleaseResources()",window);
    }

    [Fact]
    public void ExistingAnimationAndNativeMediaCleanupRemainBounded()
    {
        var view=AppFile("ConsoleShellView.xaml.cs");var shell=AppFile("ConsoleShellWindow.xaml.cs");var intro=AppFile("ConsoleStartupIntroWindow.xaml.cs");
        Assert.Contains("StopBackgroundMotion();if(!IsLoaded",view);Assert.Contains("HandoffBehavior.SnapshotAndReplace",view);Assert.Contains("CompositionTarget.Rendering-=handler",shell);Assert.Contains("currentPlayer.EndReached-=Player_EndReached",intro);Assert.Contains("currentPlayer.Hwnd=IntPtr.Zero",intro);Assert.Contains("DisposePlaybackAsync(currentPlayer,currentMedia)",intro);
    }

    [Fact]
    public void FiftyOverlayCyclesAndRapidTabChangesLeaveNoIntermediateAnimationState()
    {
        Exception? failure=null;var thread=new Thread(()=>{try{var overlay=new Border{Visibility=Visibility.Collapsed};var panel=new Border{RenderTransform=new ScaleTransform(1,1)};var content=new Grid{RenderTransform=new TranslateTransform()};for(var index=0;index<50;index++){ConsoleUiMotion.Show(overlay,panel,false);ConsoleUiMotion.Hide(overlay,panel,false);ConsoleUiMotion.Show(overlay,panel,false);}for(var index=0;index<100;index++)ConsoleUiMotion.Crossfade(content,false,index%2==0?1:-1);ConsoleUiMotion.Complete(overlay,panel);ConsoleUiMotion.Complete(content);Assert.Equal(Visibility.Visible,overlay.Visibility);Assert.True(overlay.IsHitTestVisible);Assert.Equal(1,overlay.Opacity);Assert.False(overlay.HasAnimatedProperties);Assert.False(content.HasAnimatedProperties);Assert.Equal(0,Assert.IsType<TranslateTransform>(content.RenderTransform).X);Assert.Equal(1,Assert.IsType<ScaleTransform>(panel.RenderTransform).ScaleX);}catch(Exception ex){failure=ex;}});thread.SetApartmentState(ApartmentState.STA);thread.Start();Assert.True(thread.Join(TimeSpan.FromSeconds(10)));if(failure is not null)ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string SourceImage()=>Path.Combine(FindCodigo(),"Assets","Branding","console-brand-lockup-v0416.png");
    private static string TemporaryRoot()=>Path.Combine(Path.GetTempPath(),"GameSyncHub-Rc33-"+Guid.NewGuid().ToString("N"));
    private static void Delete(string path){try{if(Directory.Exists(path))Directory.Delete(path,true);}catch{}}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
