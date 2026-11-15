using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class MiniArcadeTests
{
    private static string Temp()=>Path.Combine(Path.GetTempPath(),"SYNCORE-MiniArcade-Tests",Guid.NewGuid().ToString("N"),"mini-arcade.json");
    [Theory][InlineData(25,false,.30f)][InlineData(25,true,.25f)][InlineData(0,false,0f)][InlineData(150,false,1.5f)]
    public void AmbientBoostPreservesMuteCustomTracksAndMaximum(int volume,bool custom,float expected)=>Assert.Equal(expected,ConsoleAudioService.AmbientLevel(volume,custom),3);
    [Fact] public async Task ExistingDisabledArcadeSoundsRemainDisabled()
    {
        var file=Temp();Directory.CreateDirectory(Path.GetDirectoryName(file)!);await File.WriteAllTextAsync(file,"{\"Sounds\":false}");
        var state=new MiniArcadeState(file);await state.Ready;Assert.False(state.Sounds);
    }
    [Theory][InlineData(4,0,-1,-32767)][InlineData(8,0,-1,32767)][InlineData(0,0,27000,-32767)][InlineData(0,0,9000,32767)][InlineData(0,0,0,0)][InlineData(0,4500,-1,0)][InlineData(0,-24000,-1,-24000)][InlineData(0,24000,-1,24000)]
    public void ExistingXboxAndBluetoothReadingsSupplyContinuousPaddleInput(int buttons,int x,int pov,int expected)=>Assert.Equal(expected,WindowsGamepadInputProvider.ReadArcadeHorizontal(new((ushort)buttons,(short)x,0,pov)));
    [Theory][InlineData(0)][InlineData(1)][InlineData(2)][InlineData(3)]
    public void EachGameStartsFreshAndRestartsWithoutCarryingState(int value)
    {
        var game=(MiniArcadeGame)value;
        var engine=new MiniArcadeEngine(4);engine.Reset(game);Assert.False(engine.Started);Assert.False(engine.IsOver);Assert.Equal(0,engine.Score);
        engine.Act(ConsoleAction.Accept);for(var i=0;i<1800&&!engine.IsOver;i++)engine.Step(1d/60);
        engine.Reset(game);Assert.Equal(0,engine.Score);Assert.False(engine.Started);Assert.False(engine.IsOver);Assert.Equal(4,engine.Snake.Count);Assert.Empty(engine.Obstacles);Assert.Equal(40,engine.Bricks.Count);
    }
    [Fact] public void SnakeScoresFoodAndRejectsReverseAndDoubleTurns()
    {
        var e=new MiniArcadeEngine(12);e.Act(ConsoleAction.Left);e.Act(ConsoleAction.Accept);
        for(var i=0;i<36;i++)e.Step(.05);
        Assert.Equal(10,e.Score);Assert.Equal(5,e.Snake.Count);Assert.DoesNotContain(e.Food,e.Snake);
        e.Reset(MiniArcadeGame.Snake);e.Act(ConsoleAction.Up);e.Act(ConsoleAction.Left);for(var i=0;i<3;i++)e.Step(.05);
        Assert.Equal(new ArcadePoint(7,8),e.Snake[0]);
    }
    [Fact] public void DinoUsesOnlyPlayingTimeAndJumpReturnsToGround()
    {
        var e=new MiniArcadeEngine(1);e.Reset(MiniArcadeGame.DinoRun);for(var i=0;i<300;i++)e.Step(.016);
        e.Act(ConsoleAction.Accept);e.Step(.05);Assert.InRange(e.Score,0,1);Assert.True(e.PlayerY<MiniArcadeEngine.Ground-43);
        for(var i=0;i<50;i++)e.Step(.016);Assert.InRange(e.PlayerY,MiniArcadeEngine.Ground-43-.1,MiniArcadeEngine.Ground-43);
        for(var i=0;i<600&&!e.IsOver;i++)e.Step(.016);Assert.True(e.IsOver);
    }
    [Fact] public void FlappyMovesOnPressAndDiesWithoutFakeContinuation()
    {
        var e=new MiniArcadeEngine();e.Reset(MiniArcadeGame.Flappy);var y=e.PlayerY;e.Act(ConsoleAction.Accept);e.Step(.05);Assert.True(e.PlayerY<y);
        for(var i=0;i<300&&!e.IsOver;i++)e.Step(.016);Assert.True(e.IsOver);var score=e.Score;e.Step(500);Assert.Equal(score,e.Score);
        e.Act(ConsoleAction.Accept);Assert.False(e.IsOver);Assert.False(e.Started);Assert.Equal(0,e.Score);
    }
    [Fact] public void BreakoutMovesSmoothlyWithinBoundsAndHitsRealBricks()
    {
        var e=new MiniArcadeEngine();e.Reset(MiniArcadeGame.Breakout);for(var i=0;i<300;i++)e.Step(.016,1);
        Assert.InRange(e.Paddle,668,669);Assert.Equal(e.Paddle,e.Ball.X);
        e.Reset(MiniArcadeGame.Breakout);e.Act(ConsoleAction.Accept);for(var i=0;i<1800&&!e.IsOver;i++)e.Step(.016);
        Assert.True(e.Score>0);Assert.True(e.Bricks.Count<40);
    }
    [Fact] public void LongDispatcherPauseHasNoUnboundedCatchup()
    {
        var e=new MiniArcadeEngine();e.Reset(MiniArcadeGame.Flappy);e.Act(ConsoleAction.Accept);var y=e.PlayerY;e.Step(600);
        Assert.InRange(Math.Abs(e.PlayerY-y),0,20);Assert.False(e.IsOver);
        var watch=Stopwatch.StartNew();for(var i=0;i<10000;i++){e.Step(.016);if(e.IsOver){e.Reset(MiniArcadeGame.Flappy);e.Act(ConsoleAction.Accept);}}
        Assert.True(watch.Elapsed<TimeSpan.FromSeconds(2),watch.Elapsed.ToString());
    }
    [Fact] public async Task PreferencesAndIndependentRecordsSurviveRestartAndNeverDowngrade()
    {
        var file=Temp();var state=new MiniArcadeState(file);await state.Ready;
        Assert.True(state.Enabled);Assert.True(state.Sounds);
        await state.SetEnabledAsync(false);await state.SetSoundsAsync(true);state.Select(MiniArcadeGame.Breakout);
        foreach(var g in Enum.GetValues<MiniArcadeGame>()){state.ProtectRecord(g,((int)g+1)*10);state.ProtectRecord(g,1);}await state.FlushAsync();
        var again=new MiniArcadeState(file);await again.Ready;Assert.False(again.Enabled);Assert.True(again.Sounds);Assert.Equal(MiniArcadeGame.Breakout,again.LastGame);
        foreach(var g in Enum.GetValues<MiniArcadeGame>())Assert.Equal(((int)g+1)*10,again.Record(g));Assert.False(File.Exists(file+".tmp"));
    }
    [Fact] public async Task ConcurrentUpdatesAreCoalescedWithoutLosingMaximum()
    {
        var file=Temp();var state=new MiniArcadeState(file);await state.Ready;
        await Task.WhenAll(Enumerable.Range(1,200).Select(i=>Task.Run(()=>state.ProtectRecord(MiniArcadeGame.Snake,i))));await state.FlushAsync();
        var again=new MiniArcadeState(file);await again.Ready;Assert.Equal(200,again.Record(MiniArcadeGame.Snake));Assert.InRange(Directory.GetFiles(Path.GetDirectoryName(file)!).Length,1,2);
    }
    [Fact] public async Task InterruptedTemporaryWriteDoesNotReplaceVerifiedRecord()
    {
        var file=Temp();var state=new MiniArcadeState(file);await state.Ready;state.ProtectRecord(MiniArcadeGame.DinoRun,70);await state.FlushAsync();File.WriteAllText(file+".tmp","{");
        var again=new MiniArcadeState(file);await again.Ready;Assert.Equal(70,again.Record(MiniArcadeGame.DinoRun));again.ProtectRecord(MiniArcadeGame.DinoRun,90);await again.FlushAsync();Assert.False(File.Exists(file+".tmp"));
    }
    [Fact] public async Task CorruptStateFallsBackWithoutOverwritingOnRead()
    {
        var file=Temp();Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,"corrupt");File.WriteAllText(file+".bak",JsonSerializer.Serialize(new MiniArcadeState.Data{LastGame=MiniArcadeGame.Flappy,Records=[10,20,30,40]}));
        var state=new MiniArcadeState(file);await state.Ready;Assert.Equal(30,state.Record(MiniArcadeGame.Flappy));Assert.Equal(MiniArcadeGame.Flappy,state.LastGame);Assert.Equal("corrupt",File.ReadAllText(file));
    }
    [Fact] public async Task UnwritableRecordCannotBreakLaunching()
    {
        var file=Temp();Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,"not a folder");var state=new MiniArcadeState(Path.Combine(file,"child.json"));await state.Ready;
        state.ProtectRecord(MiniArcadeGame.Snake,50);await state.FlushAsync();Assert.Equal(50,state.Record(MiniArcadeGame.Snake));Assert.NotNull(state.PersistenceError);
    }
    [Fact] public void PresentationStopsOnHideAndCanDisableArcadeWithoutLosingArtwork()=>WpfTestHost.Run(async()=>
    {
        var state=new MiniArcadeState(Temp());await state.Ready;var view=new LaunchExperienceView();var window=new Window{Width=1280,Height=800,Content=view,ShowInTaskbar=false,ShowActivated=false,Left=-10000,Top=-10000};window.Show();
        var image=new DrawingImage(new GeometryDrawing(Brushes.DarkCyan,null,new RectangleGeometry(new(0,0,200,300))));image.Freeze();
        view.Begin("Juego ficticio",image,state,null);Assert.True(view.IsRunning);Assert.NotNull(view.Engine);Assert.Equal("Juego ficticio",view.GameName);
        view.Status="Esperando la ventana del juego…";view.Visibility=Visibility.Collapsed;Assert.False(view.IsRunning);Assert.Null(view.Engine);
        await state.SetEnabledAsync(false);view.Visibility=Visibility.Visible;view.Begin("Otro juego",image,state,null);Assert.False(view.IsRunning);Assert.Null(view.Engine);Assert.Equal(image,((System.Windows.Controls.Image)view.FindName("Artwork")).Source);
        view.Stop();window.Close();
    });
    [Fact] public void ClosingBeforePreferencesLoadCannotResurrectArcade()=>WpfTestHost.Run(async()=>
    {
        var state=new MiniArcadeState(Temp());var view=new LaunchExperienceView();var window=new Window{Content=view,ShowInTaskbar=false,ShowActivated=false,Left=-10000,Top=-10000};window.Show();
        view.Begin("Ficticio",new DrawingImage(),state,null);view.Stop();await state.Ready;await Dispatcher.Yield(DispatcherPriority.Background);Assert.Null(view.Engine);Assert.False(view.IsRunning);window.Close();
    });
    [Fact] public void LastGameCreatesANewRoundAndBackgroundInputIsIgnored()=>WpfTestHost.Run(async()=>
    {
        var state=new MiniArcadeState(Temp());await state.Ready;state.Select(MiniArcadeGame.Flappy);state.ProtectRecord(MiniArcadeGame.Flappy,7);await state.FlushAsync();
        var view=new LaunchExperienceView();var window=new Window{Content=view,Width=1100,Height=720,ShowInTaskbar=false,ShowActivated=false,Left=-10000,Top=-10000};window.Show();
        view.Begin("Ficticio",new DrawingImage(),state,null);Assert.Equal(MiniArcadeGame.Flappy,view.Engine!.Game);Assert.Equal(0,view.Engine.Score);
        Assert.False(window.IsActive);Assert.False(view.HandleAction(ConsoleAction.Accept));Assert.False(view.HandleAction(ConsoleAction.NextPage));Assert.False(view.Engine.Started);Assert.Equal(MiniArcadeGame.Flappy,view.Engine.Game);
        view.Engine.Act(ConsoleAction.Accept);var previous=view.Engine;
        view.Begin("Ficticio",new DrawingImage(),state,null);Assert.NotSame(previous,view.Engine);Assert.False(view.Engine!.Started);Assert.Equal(0,view.Engine.Score);Assert.Equal(7,state.Record(MiniArcadeGame.Flappy));
        var close=window.Dispatcher.InvokeAsync(view.Stop,DispatcherPriority.Normal);await close;Assert.False(view.IsRunning);Assert.Null(view.Engine);window.Close();
    });
    [Theory][InlineData(800,600)][InlineData(1280,720)][InlineData(1920,1080)][InlineData(3840,2160)]
    public void ArtworkNameStatusAndArenaFitAtSupportedSizes(int width,int height)=>WpfTestHost.Run(async()=>
    {
        var state=new MiniArcadeState(Temp());await state.Ready;var view=new LaunchExperienceView();var window=new Window{Content=view,Width=width,Height=height,ShowInTaskbar=false,ShowActivated=false,Left=-10000,Top=-10000};window.Show();
        view.Begin("Un juego ficticio con un nombre suficientemente largo",new DrawingImage(),state,null);view.Status="Esperando la ventana real del juego…";view.UpdateLayout();
        var arena=(FrameworkElement)view.FindName("Arena");
        var arenaBounds=arena.TransformToAncestor(view).TransformBounds(new Rect(arena.RenderSize));
        Assert.True(arenaBounds.Width>view.ActualWidth*.8);Assert.True(arenaBounds.Height>view.ActualHeight*.6);
        var header=(FrameworkElement)view.FindName("GameInformation");Assert.InRange(header.ActualHeight,1,110);
        Assert.True(arenaBounds.Top>=header.ActualHeight);
        Assert.IsType<System.Windows.Media.Effects.BlurEffect>(((System.Windows.Controls.Image)view.FindName("Backdrop")).Effect);
        foreach(var name in new[]{"Artwork","GameTitle","LoadStatus","Arena","Scores","Controls"})
        {
            var element=(FrameworkElement)view.FindName(name);var bounds=element.TransformToAncestor(view).TransformBounds(new Rect(element.RenderSize));
            Assert.InRange(bounds.Left,-.1,view.ActualWidth);Assert.InRange(bounds.Top,-.1,view.ActualHeight);Assert.True(bounds.Right<=view.ActualWidth+.1,$"{name}: right={bounds.Right}, width={view.ActualWidth}");Assert.True(bounds.Bottom<=view.ActualHeight+.1,$"{name}: bottom={bounds.Bottom}, height={view.ActualHeight}");
        }
        view.Stop();window.Close();
    });
    [Fact] public void RenderAllFourGamesInIsolatedWpfHost()=>WpfTestHost.Run(async()=>
    {
        var state=new MiniArcadeState(Temp());await state.Ready;var view=new LaunchExperienceView();var window=new Window{Width=1280,Height=800,Content=view,ShowInTaskbar=false,ShowActivated=false,Left=-10000,Top=-10000};window.Show();
        var image=new DrawingImage(new GeometryDrawing(Brushes.Teal,null,new RectangleGeometry(new(0,0,200,300))));view.Begin("SYNCORE · Juego ficticio",image,state,null);
        foreach(var game in Enum.GetValues<MiniArcadeGame>())
        {
            view.Engine!.Reset(game);view.Engine.Act(ConsoleAction.Accept);for(var i=0;i<20;i++)view.Engine.Step(.016);
            view.RefreshGame();
            var surface=(MiniArcadeSurface)view.FindName("Arena");surface.Paused=false;surface.InvalidateVisual();view.UpdateLayout();
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(view);
            Assert.True(bitmap.PixelWidth>0);
            if(Environment.GetEnvironmentVariable("SYNCORE_ARCADE_PREVIEW_DIR") is{} folder){Directory.CreateDirectory(folder);using var stream=File.Create(Path.Combine(folder,game+".png"));var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));png.Save(stream);}
        }
        view.Stop();window.Close();
    });
    [Fact] public async Task ReadyNotificationIsOnceAfterConfirmedActivationAndVisualFailureDoesNotBlock()
    {
        var platform=new Platform();var activation=new GameWindowActivationService(platform,4,TimeSpan.Zero);var notifications=0;
        activation.StartupWindowReady+=()=>{notifications++;Assert.True(platform.IsForegroundWindow(1));throw new InvalidOperationException("Visual-only failure");};
        await activation.FollowStartupWindowsAsync(()=>55,()=>true);Assert.Equal(1,notifications);Assert.True(platform.Activations>0);
    }
    [Fact] public async Task RefusedActivationNeverRemovesLaunchPresentation()
    {
        var platform=new Platform{RejectActivation=true};var activation=new GameWindowActivationService(platform,3,TimeSpan.Zero);var hidden=0;
        activation.StartupWindowReady+=()=>hidden++;
        await activation.FollowStartupWindowsAsync(()=>55,()=>true);Assert.Equal(0,hidden);
        await activation.FollowStartupWindowsAsync(()=>55,()=>false);Assert.Equal(0,hidden);Assert.Equal(0,platform.Activations);
    }
    private sealed class Platform:IGameWindowPlatform
    {
        public int Activations;public bool RejectActivation;public bool IsForegroundProcess(int processId)=>Activations>0;public bool IsForegroundWindow(nint handle)=>Activations>0;
        public IReadOnlyList<GameWindowCandidate> FindWindows(int processId)=>[new(1,processId,false,1920*1080)];public void Activate(GameWindowCandidate window){if(!RejectActivation)Activations++;}
    }
}
