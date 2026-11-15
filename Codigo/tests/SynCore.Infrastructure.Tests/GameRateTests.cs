using System.Diagnostics;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GameRateTests
{
    [Fact]public void PackagedRecoveryIsResolvedBesideExecutableInsteadOfExtractedAssembly()
    {
        var distributed=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"SYNCORE-release");
        var extracted=System.IO.Path.Combine(System.IO.Path.GetTempPath(),".net","SynCore","extracted");
        Assert.Equal(System.IO.Path.Combine(distributed,"GameRateRecovery","SynCore.GameRateRecovery.exe"),GameRateService.RecoveryPath(System.IO.Path.Combine(distributed,"SynCore.exe"),extracted));
        Assert.Equal(System.IO.Path.Combine(extracted,"GameRateRecovery","SynCore.GameRateRecovery.exe"),GameRateService.RecoveryPath(null,extracted));
    }
    private sealed class Fake:IGameRateBackend
    {
        public bool Live=true,FailHz,FailFps;
        public int Fps=73,DisplayWrites,FpsWrites;
        public GameDisplayMode Mode=new("DISPLAY-FICTICIO",1920,1080,32,0,0,0,0,144);
        public bool Alive(RateTarget target)=>Live;
        public GameDisplayMode Display(RateTarget target)=>Mode;
        public int[] Frequencies(GameDisplayMode mode)=>[60,120,144];
        public GameDisplayMode Current(string device)=>Mode;
        public void SetDisplay(GameDisplayMode mode){DisplayWrites++;if(FailHz)throw new IOException("Fallo simulado");Mode=mode;}
        public int ReadFps(string executable)=>Fps;
        public void SetFps(string executable,int limit){FpsWrites++;if(FailFps)throw new IOException("Fallo simulado");Fps=limit;}
    }
    private static (string Path,GameRateLease Seed) Setup()
    {
        using var owner=Process.GetCurrentProcess();
        return (System.IO.Path.Combine(System.IO.Path.GetTempPath(),"SynCoreRateTests",Guid.NewGuid()+".json"),new(new(42,123,@"C:\Ficticio\Game.exe"),owner.Id,owner.StartTime.ToUniversalTime().Ticks));
    }
    [Fact]public void FpsAndHzRestoreAfterRestart()
    {
        var (path,seed)=Setup();var backend=new Fake();var original=backend.Mode;var tx=new GameRateTransaction(path,backend);
        try{tx.ApplyFps(seed,30);tx.ApplyFps(seed,60);tx.ApplyHz(seed,120);tx.ConfirmHz();Assert.Equal(60,backend.Fps);Assert.Equal(120,backend.Mode.Hz);new GameRateTransaction(path,backend).Restore();Assert.Equal(73,backend.Fps);Assert.Equal(original,backend.Mode);Assert.False(File.Exists(path));}finally{File.Delete(path);}
    }
    [Fact]public void UnconfirmedHzAutomaticallyRollsBack()
    {
        var (path,seed)=Setup();var backend=new Fake();var tx=new GameRateTransaction(path,backend);
        try{tx.ApplyHz(seed,60);Assert.False(tx.RecoverIfNeeded(DateTimeOffset.UtcNow.AddSeconds(16)));Assert.Equal(144,backend.Mode.Hz);Assert.Throws<InvalidOperationException>(tx.ConfirmHz);}finally{File.Delete(path);}
    }
    [Fact]public void ExplicitRevertPreservesFpsAndExternalDisplayChanges()
    {
        var (path,seed)=Setup();var backend=new Fake();var tx=new GameRateTransaction(path,backend);
        try{tx.ApplyFps(seed,60);tx.ApplyHz(seed,120);tx.RevertHz();Assert.Equal(144,backend.Mode.Hz);Assert.Equal(60,backend.Fps);Assert.Null(tx.Read()!.ConfirmBefore);tx.ApplyHz(seed,120);backend.Mode=backend.Mode with{Hz=60};tx.RevertHz();Assert.Equal(60,backend.Mode.Hz);tx.Restore();Assert.Equal(73,backend.Fps);}finally{File.Delete(path);}
    }
    [Fact]public void GameExitAndOwnerCrashRestore()
    {
        var (path,seed)=Setup();var backend=new Fake();var tx=new GameRateTransaction(path,backend);
        try{tx.ApplyHz(seed,120);backend.Live=false;Assert.False(tx.RecoverIfNeeded(DateTimeOffset.UtcNow));Assert.Equal(144,backend.Mode.Hz);backend.Live=true;tx.ApplyFps(seed with{OwnerPid=int.MaxValue},30);Assert.False(tx.RecoverIfNeeded(DateTimeOffset.UtcNow));Assert.Equal(73,backend.Fps);}finally{File.Delete(path);}
    }
    [Fact]public void ExternalSettingsAreNeverOverwritten()
    {
        var (path,seed)=Setup();var backend=new Fake();var tx=new GameRateTransaction(path,backend);
        try{tx.ApplyHz(seed,120);tx.ApplyFps(seed,30);backend.Mode=backend.Mode with{Hz=60};backend.Fps=90;tx.Restore();Assert.Equal(60,backend.Mode.Hz);Assert.Equal(90,backend.Fps);}finally{File.Delete(path);}
    }
    [Fact]public void UnsupportedModeAndChangedSessionCannotApply()
    {
        var (path,seed)=Setup();var backend=new Fake();var tx=new GameRateTransaction(path,backend);
        try{Assert.Throws<InvalidOperationException>(()=>tx.ApplyHz(seed,240));Assert.Equal(0,backend.DisplayWrites);tx.ApplyFps(seed,30);Assert.Throws<InvalidOperationException>(()=>tx.ApplyFps(seed with{Target=seed.Target with{Pid=43}},60));Assert.Equal(30,backend.Fps);}finally{tx.Restore();File.Delete(path);}
    }
    [Fact]public void FailedRestoreRetainsJournalAndCanRetry()
    {
        var (path,seed)=Setup();var backend=new Fake();var tx=new GameRateTransaction(path,backend);
        try{tx.ApplyFps(seed,30);backend.FailFps=true;Assert.Throws<IOException>(tx.Restore);Assert.True(File.Exists(path));backend.FailFps=false;tx.Restore();Assert.Equal(73,backend.Fps);Assert.False(File.Exists(path));}finally{File.Delete(path);}
    }
    [Fact]public void FailedApplyDoesNotAnnounceSuccess()
    {
        var (path,seed)=Setup();var backend=new Fake{FailHz=true};var tx=new GameRateTransaction(path,backend);
        try{Assert.Throws<IOException>(()=>tx.ApplyHz(seed,120));Assert.Equal(144,backend.Mode.Hz);Assert.False(File.Exists(path));}finally{File.Delete(path);}
    }
    [Fact]public void GeometryIncludesPositionResolutionAndOrientation()
    {
        var mode=new Fake().Mode;Assert.False(WindowsGameRateBackend.SameGeometry(mode,mode with{Width=2560}));Assert.False(WindowsGameRateBackend.SameGeometry(mode,mode with{Device="OTHER"}));Assert.False(WindowsGameRateBackend.SameGeometry(mode,mode with{Orientation=1}));Assert.False(WindowsGameRateBackend.SameGeometry(mode,mode with{X=1920}));Assert.True(WindowsGameRateBackend.SameGeometry(mode,mode with{Hz=60}));
    }
    [Fact]public void UnconfirmedHzDoesNotCancelAnIndependentFpsLease()
    {
        var(path,seed)=Setup();var backend=new Fake();var tx=new GameRateTransaction(path,backend);
        try{tx.ApplyFps(seed,30);tx.ApplyHz(seed,60);Assert.True(tx.RecoverIfNeeded(DateTimeOffset.UtcNow.AddSeconds(16)));Assert.Equal(30,backend.Fps);Assert.Equal(144,backend.Mode.Hz);tx.Restore();Assert.Equal(73,backend.Fps);}finally{File.Delete(path);}
    }
    [Fact]public void HzSelectorSendsFrequencyRatherThanIndexAndSupportsConfirmation()=>WpfTestHost.Run(async()=>
    {
        var commands=new List<ControlCenterQuickCommand>();var view=new ControlCenterView();var host=new Window{Content=view,Width=740,Height=1000,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();try{await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);view.Configure(command=>{commands.Add(command);return Task.CompletedTask;});
        var state=new ControlCenterQuickSnapshot(true,true,true,true,true,true,true,true,42,DateTimeOffset.UtcNow,"Ficticio","240 Hz",Rates:new(Frequencies:[60,240],Hz:240,HzStatus:"240 Hz"));view.SetQuickSnapshot(state);view.BeginNavigation();
        for(int i=0;i<30&&view.FocusedQuickKey!="section-2";i++)view.Navigate(ControlCenterNavigation.Down);view.Navigate(ControlCenterNavigation.Accept);
        for(int i=0;i<10&&view.FocusedQuickKey!="frequency";i++)view.Navigate(ControlCenterNavigation.Down);Assert.Equal("frequency",view.FocusedQuickKey);view.Navigate(ControlCenterNavigation.Accept);view.Navigate(ControlCenterNavigation.Up);Assert.Empty(commands);view.Navigate(ControlCenterNavigation.Accept);Assert.Equal(new("frequency","60",commands.Last().RequestId),commands.Last());
        view.SetQuickSnapshot(state with{Rates=state.Rates! with{Hz=60,ConfirmHz=true}});Assert.Equal("frequency-revert",view.FocusedQuickKey);view.Navigate(ControlCenterNavigation.Right);view.Navigate(ControlCenterNavigation.Accept);Assert.Equal(new("frequency-confirm","0",commands.Last().RequestId),commands.Last());
        var panel=(StackPanel)view.FindName("QuickRows");Assert.True(panel.Children.Count>0);}finally{host.Close();}
    });
    [Theory][InlineData(1d)][InlineData(2d)]public void PendingHzIsVisibleAndDoesNotResetMouseChoices(double scale)=>WpfTestHost.Run(async()=>
    {
        var view=new ControlCenterView();view.Configure(_=>Task.CompletedTask);var state=new ControlCenterQuickSnapshot(true,true,true,true,true,true,true,true,42,DateTimeOffset.UtcNow,"Ficticio","240 Hz",Rates:new(Frequencies:[60,240],Hz:60,HzStatus:"Pulsa A para confirmar · 15 s",ConfirmHz:true));view.SetQuickSnapshot(state);
        var host=new Window{Content=view,Width=1920*scale,Height=1080*scale,Left=-10000,ShowActivated=false,ShowInTaskbar=false};view.LayoutTransform=new ScaleTransform(scale,scale);view.MaxHeight=960;
        try
        {
            host.Show();view.BeginNavigation();Assert.Equal("frequency-revert",view.FocusedQuickKey);
            await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);view.UpdateLayout();var panel=(StackPanel)view.FindName("QuickRows");var section=panel.Children.OfType<StackPanel>().Single(x=>x.IsVisible);var row=section.Children.OfType<Border>().Single(x=>Equals(x.Tag,"frequency"));var scroll=(ScrollViewer)view.FindName("MainScroll");var rect=row.TransformToAncestor(scroll).TransformBounds(new Rect(row.RenderSize));Assert.True(rect.Top>=scroll.Padding.Top-1&&rect.Bottom<=scroll.ActualHeight-scroll.Padding.Bottom+1,$"rect={rect}; viewport={scroll.ViewportHeight}; actual={scroll.ActualHeight}; scale={scale}");
            var right=((Grid)row.Child).Children.OfType<StackPanel>().Last();var choice=Descendants<ComboBox>(right).Single();var source=choice.ItemsSource;view.SetQuickSnapshot(state);Assert.Same(source,choice.ItemsSource);Assert.Equal(2,Descendants<Button>(right).Count(x=>x.IsVisible));foreach(var button in Descendants<Button>(right).Where(x=>x.IsVisible)){var text=new FormattedText(button.Content.ToString()!,System.Globalization.CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface(button.FontFamily,button.FontStyle,button.FontWeight,button.FontStretch),button.FontSize,Brushes.White,VisualTreeHelper.GetDpi(button).PixelsPerDip);Assert.True(text.WidthIncludingTrailingWhitespace<=button.ActualWidth-16,$"{button.Content}: {text.WidthIncludingTrailingWhitespace} / {button.ActualWidth-16}");}
        }finally{host.Close();}
    });
    private static IEnumerable<T> Descendants<T>(DependencyObject root)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T value)yield return value;foreach(var next in Descendants<T>(child))yield return next;}}

}
