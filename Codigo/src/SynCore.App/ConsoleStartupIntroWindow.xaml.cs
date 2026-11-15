using System.Security.Cryptography;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media.Animation;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using SynCore.App.Services;
using SynCore.Infrastructure;
using NAudio.Wave;

namespace SynCore.App;

public partial class ConsoleStartupIntroWindow:Window
{
    private static ConsoleStartupIntroWindow? activeStartup;
    private bool reducedMotion;
    internal static bool ConsumeStartupAction(ConsoleAction action)
    {
        if(activeStartup is not {} intro)return false;
        if(action is ConsoleAction.Accept or ConsoleAction.Back or ConsoleAction.Menu)intro.Skip();
        return true;
    }
    internal void Skip(){if(diagnosticPrefix!="startupIntro"||ended.Task.IsCompleted)return;try{player?.SetPause(true);}catch{}Finish(true);}
    private const int SwShow=5;private readonly AppPaths paths;private readonly string visualAsset,diagnosticPrefix;private readonly string? sfxAsset;private readonly long usefulStartMilliseconds,usefulEndMilliseconds;private readonly TimeSpan fallbackDuration;private readonly float sfxVolume;private readonly ConsoleMonitorBounds targetBounds;private readonly TaskCompletionSource<bool> ended=new(TaskCreationOptions.RunContinuationsAsynchronously);private readonly TaskCompletionSource<bool> presented=new(TaskCreationOptions.RunContinuationsAsynchronously);private readonly TaskCompletionSource<bool> playbackStarted=new(TaskCreationOptions.RunContinuationsAsynchronously);private string? preparedSfxPath;private WaveOutEvent? sfxOutput;private AudioFileReader? sfxReader;private MediaPlayer? player;private Media? videoMedia;private int displayedPicturesBeforeSeek;private bool started,voutReady,frameVerified,videoVisible,playbackReleased;public bool WasCancelled { get; private set; }
    public ConsoleStartupIntroWindow(AppPaths paths,ConsolePreferences preferences,ConsoleMonitorBounds targetBounds):this(paths,ConsoleStartupIntroProfile.From(preferences),targetBounds){reducedMotion=preferences.ReduceAnimations;}
    private ConsoleStartupIntroWindow(AppPaths paths,ConsoleStartupIntroProfile profile,ConsoleMonitorBounds targetBounds):this(paths,profile.VisualAsset,profile.SfxAsset,profile.UsefulStartMilliseconds,profile.UsefulEndMilliseconds,profile.FallbackDuration,"startupIntro",targetBounds,profile.SfxVolume){}
    private ConsoleStartupIntroWindow(AppPaths paths,string visualAsset,string? sfxAsset,long usefulStartMilliseconds,long usefulEndMilliseconds,TimeSpan fallbackDuration,string diagnosticPrefix,ConsoleMonitorBounds targetBounds,float sfxVolume=0){InitializeComponent();this.paths=paths;this.visualAsset=visualAsset;this.sfxAsset=sfxAsset;this.usefulStartMilliseconds=usefulStartMilliseconds;this.usefulEndMilliseconds=usefulEndMilliseconds;this.fallbackDuration=fallbackDuration;this.diagnosticPrefix=diagnosticPrefix;this.targetBounds=targetBounds;this.sfxVolume=Math.Clamp(sfxVolume,0,1);Left=SystemParameters.VirtualScreenLeft-32768;Top=SystemParameters.VirtualScreenTop-32768;Width=1920;Height=1080;}
    internal static ConsoleStartupIntroWindow CreateExit(AppPaths paths,ConsoleMonitorBounds targetBounds)=>new(paths,"GameSyncHub_console_exit_simple_v2.mp4",null,0,700,TimeSpan.FromMilliseconds(1700),"consoleExit",targetBounds);
    private void Window_Loaded(object sender,RoutedEventArgs e){if(diagnosticPrefix=="startupIntro"){activeStartup=this;Visual.SkipRequested+=Skip;PreviewKeyDown+=(_,key)=>{if(key.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space or System.Windows.Input.Key.Escape){Skip();key.Handled=true;}};}PrepareOffscreenSurface();Visual.ShowVideo();}
    public Task<bool> WaitUntilPresentedAsync()=>presented.Task;
    public Task<bool> WaitUntilPlaybackStartedAsync()=>playbackStarted.Task;
    internal Task CrossfadeToShellAsync()
    {
        if(!IsLoaded||WasCancelled||reducedMotion)return Task.CompletedTask;var handle=new WindowInteropHelper(this).EnsureHandle();ConsoleFullscreenWindow.PositionTopmost(handle,targetBounds,false);DwmFlush();var completed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);var animation=new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(180)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.HoldEnd};animation.Completed+=(_,_)=>completed.TrySetResult(true);BeginAnimation(OpacityProperty,animation,HandoffBehavior.SnapshotAndReplace);ControllerRuntimeDiagnostics.Write("AutoMode","IntroToLibraryCrossfadeStarted; durationMs=180; cover=topmost; bounds=rcMonitor");return completed.Task;
    }
    public async Task PlayAsync()
    {
        if(started){await ended.Task;return;}started=true;var warm=ConsoleStartupMediaEngine.WarmAsync(paths);var warmResult=await Task.WhenAny(warm,ended.Task,Task.Delay(fallbackDuration));if(warmResult!=warm){if(!ended.Task.IsCompleted)Finish(false);await ended.Task;return;}await warm;var video=ConsoleStartupMedia.Extract(paths,visualAsset);preparedSfxPath=sfxAsset is null||sfxVolume<=0?null:ConsoleStartupMedia.Extract(paths,sfxAsset);
        if(video is null){ControllerRuntimeDiagnostics.Write("AutoMode",$"{diagnosticPrefix}AssetMissing; visual");playbackStarted.TrySetResult(false);Finish(false);return;}await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);ControllerRuntimeDiagnostics.Write("AutoMode",$"{diagnosticPrefix}VideoSource; path={video}; exists={File.Exists(video)}; bytes={new FileInfo(video).Length}");
        try
        {
            var engine=await ConsoleStartupMediaEngine.GetAsync(paths);if(Visual.VideoHandle==IntPtr.Zero)throw new InvalidOperationException("La superficie de vídeo no está lista.");Visual.HideVideo();player=new MediaPlayer(engine);player.EndReached+=Player_EndReached;player.EncounteredError+=Player_EncounteredError;player.Vout+=Player_Vout;player.TimeChanged+=Player_TimeChanged;player.Playing+=Player_Playing;videoMedia=new Media(engine,new Uri(video));player.Hwnd=Visual.VideoHandle;Visual.ShowVideo();ControllerRuntimeDiagnostics.Write("AutoMode",$"{diagnosticPrefix}NativeEngineReady; engine=libvlc; hwnd={Visual.VideoHandle}; path={video}");var accepted=player.Play(videoMedia);playbackStarted.TrySetResult(accepted);ControllerRuntimeDiagnostics.Write("AutoMode",$"{diagnosticPrefix}VideoStarted; accepted={accepted}");if(!accepted){Finish(false);return;}
        }
        catch(Exception ex){playbackStarted.TrySetResult(false);ControllerRuntimeDiagnostics.Write("AutoMode",$"{diagnosticPrefix}VideoFailed; error={ex.GetType().Name}; message={ex.Message}");Finish(false);return;}
        var completed=await Task.WhenAny(ended.Task,Task.Delay(fallbackDuration));if(completed!=ended.Task){ControllerRuntimeDiagnostics.Write("AutoMode",$"{diagnosticPrefix}FallbackElapsed; durationMs={fallbackDuration.TotalMilliseconds:0}");Finish(false);}await ended.Task;
    }
    private void Player_EndReached(object? sender,EventArgs e)=>Dispatcher.BeginInvoke(FinishCompleted,DispatcherPriority.Normal);
    private void Player_EncounteredError(object? sender,EventArgs e)=>Dispatcher.BeginInvoke(FinishFailed,DispatcherPriority.Normal);
    private void Player_Playing(object? sender,EventArgs e)=>Dispatcher.BeginInvoke(()=>{if(player is not null&&player.Time<usefulStartMilliseconds)player.Time=usefulStartMilliseconds;},DispatcherPriority.Normal);
    private void Player_Vout(object? sender,MediaPlayerVoutEventArgs e)=>Dispatcher.BeginInvoke(()=>{if(e.Count<=0||voutReady||player is null)return;voutReady=true;player.Time=usefulStartMilliseconds;displayedPicturesBeforeSeek=GetDisplayedPictures();ControllerRuntimeDiagnostics.Write("AutoMode",$"VoutReady; rewindToFirstUsefulFrame=True; displayedPictures={displayedPicturesBeforeSeek}");_=WatchDisplayedFrameAsync();},DispatcherPriority.Normal);
    private void Player_TimeChanged(object? sender,MediaPlayerTimeChangedEventArgs e)=>Dispatcher.BeginInvoke(()=>HandleVideoTime(e.Time),DispatcherPriority.Normal);
    private void HandleVideoTime(long time){if(player is null||ended.Task.IsCompleted)return;if(videoVisible&&time>=usefulEndMilliseconds){ControllerRuntimeDiagnostics.Write("AutoMode","FinalFadeReached");try{player.SetPause(true);}catch{}Finish(true);}}
    private async Task WatchDisplayedFrameAsync(){for(var attempt=0;attempt<80&&!frameVerified&&!ended.Task.IsCompleted;attempt++){var displayed=GetDisplayedPictures();var time=GetPlayerTime();if(time>=usefulStartMilliseconds&&displayed>displayedPicturesBeforeSeek){await Dispatcher.InvokeAsync(()=>ConfirmDisplayedFrame(time,displayed),DispatcherPriority.Send);return;}await Task.Delay(15).ConfigureAwait(false);}await Dispatcher.InvokeAsync(()=>ConfirmDisplayedFrame(GetPlayerTime(),GetDisplayedPictures()),DispatcherPriority.Send);}
    private long GetPlayerTime(){try{return player?.Time??0;}catch{return 0;}}
    private int GetDisplayedPictures(){try{return videoMedia is null?0:videoMedia.Statistics.DisplayedPictures;}catch{return 0;}}
    private void ConfirmDisplayedFrame(long time,int displayedPictures){if(frameVerified||ended.Task.IsCompleted)return;frameVerified=voutReady&&displayedPictures>displayedPicturesBeforeSeek;ControllerRuntimeDiagnostics.Write("AutoMode",$"FirstVideoFrameVerified; displayed={frameVerified}; timeMs={time}; displayedPictures={displayedPictures}");if(frameVerified)ShowVideoWhenReady();}
    private void ShowVideoWhenReady(){if(!voutReady||!frameVerified||videoVisible||ended.Task.IsCompleted)return;StartSfx();RevealBufferedVideo();videoVisible=true;presented.TrySetResult(true);ControllerRuntimeDiagnostics.Write("AutoMode","VideoHwndVisible");}
    private void FinishCompleted()=>Finish(true);
    private void FinishFailed(){ControllerRuntimeDiagnostics.Write("AutoMode",$"{diagnosticPrefix}VideoFailed; engine=libvlc");Finish(false);}
    public void Cancel(){if(ended.Task.IsCompleted)return;WasCancelled=true;ControllerRuntimeDiagnostics.Write("AutoMode","startupIntroCancelled; reason=controller-disconnected");Finish(false);}
    private void Finish(bool played){if(ended.Task.IsCompleted)return;playbackStarted.TrySetResult(false);if(!videoVisible)presented.TrySetResult(false);DisposeSfx();ended.TrySetResult(played);ControllerRuntimeDiagnostics.Write("AutoMode",$"{diagnosticPrefix}Finished; played={played}; cancelled={WasCancelled}");}
    internal Task ReleasePlaybackAsync(){if(playbackReleased)return Task.CompletedTask;if(Dispatcher.CheckAccess()){ReleasePlayback();return Task.CompletedTask;}return Dispatcher.InvokeAsync(ReleasePlayback,DispatcherPriority.Send).Task;}
    private void ReleasePlayback(){if(playbackReleased)return;playbackReleased=true;var currentPlayer=player;var currentMedia=videoMedia;player=null;videoMedia=null;if(currentPlayer is not null){currentPlayer.EndReached-=Player_EndReached;currentPlayer.EncounteredError-=Player_EncounteredError;currentPlayer.Vout-=Player_Vout;currentPlayer.TimeChanged-=Player_TimeChanged;currentPlayer.Playing-=Player_Playing;try{currentPlayer.Hwnd=IntPtr.Zero;}catch{}}Visual.HideVideo();if(videoVisible)ControllerRuntimeDiagnostics.Write("AutoMode","VideoHwndHidden; playbackDetachedBeforeWindowClose=True");DisposeSfx();if(currentPlayer is not null||currentMedia is not null)_=DisposePlaybackAsync(currentPlayer,currentMedia);}
    private static Task DisposePlaybackAsync(MediaPlayer? currentPlayer,Media? currentMedia)=>Task.Run(()=>{try{currentPlayer?.Stop();}catch{}try{currentMedia?.Dispose();}catch{}try{currentPlayer?.Dispose();}catch{}ControllerRuntimeDiagnostics.Write("AutoMode","IntroPlaybackCleanupCompleted");});
    private void Window_Closed(object? sender,EventArgs e){if(ReferenceEquals(activeStartup,this))activeStartup=null;Visual.SkipRequested-=Skip;ReleasePlayback();playbackStarted.TrySetResult(false);presented.TrySetResult(false);ended.TrySetResult(false);}
    private void StartSfx(){var path=preparedSfxPath;preparedSfxPath=null;if(path is null)return;try{sfxReader=new AudioFileReader(path){Volume=sfxVolume};var offset=TimeSpan.FromMilliseconds(Math.Max(0,GetPlayerTime()-usefulStartMilliseconds));if(offset<sfxReader.TotalTime)sfxReader.CurrentTime=offset;sfxOutput=new WaveOutEvent{DesiredLatency=80,NumberOfBuffers=3};sfxOutput.Init(sfxReader);sfxOutput.Play();}catch{DisposeSfx();}}
    private void DisposeSfx(){preparedSfxPath=null;sfxOutput?.Stop();sfxOutput?.Dispose();sfxReader?.Dispose();sfxOutput=null;sfxReader=null;}
    private void PrepareOffscreenSurface(){var handle=new WindowInteropHelper(this).EnsureHandle();ConsoleFullscreenWindow.PrepareBorderless(handle);ConsoleFullscreenWindow.PositionOffscreen(handle,targetBounds);UpdateLayout();ControllerRuntimeDiagnostics.Write("AutoMode","IntroVideoSurfacePreparedOffscreen; bounds=rcMonitor");}
    private void RevealBufferedVideo(){var handle=new WindowInteropHelper(this).EnsureHandle();ConsoleFullscreenWindow.PositionTopmost(handle,targetBounds,true);ShowWindow(handle,SwShow);ForceForeground(handle);Activate();DwmFlush();ControllerRuntimeDiagnostics.Write("AutoMode","IntroBufferedFrameRevealed; foregroundRequested=True; topmost=True; bounds=rcMonitor; compositorFlushed=True");}
    private static void ForceForeground(IntPtr handle){var foreground=GetForegroundWindow();var currentThread=GetCurrentThreadId();var foregroundThread=foreground==IntPtr.Zero?0:GetWindowThreadProcessId(foreground,out _);var attached=foregroundThread!=0&&foregroundThread!=currentThread&&AttachThreadInput(currentThread,foregroundThread,true);try{BringWindowToTop(handle);SetForegroundWindow(handle);SetFocus(handle);}finally{if(attached)AttachThreadInput(currentThread,foregroundThread,false);}}
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool ShowWindow(IntPtr window,int command);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr window,out uint processId);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool AttachThreadInput(uint idAttach,uint idAttachTo,[MarshalAs(UnmanagedType.Bool)]bool attach);
    [DllImport("user32.dll")]private static extern IntPtr SetFocus(IntPtr window);
    [DllImport("kernel32.dll")]private static extern uint GetCurrentThreadId();
    [DllImport("dwmapi.dll")]private static extern int DwmFlush();
}

internal sealed record ConsoleStartupIntroProfile(string VisualAsset,string? SfxAsset,long UsefulStartMilliseconds,long UsefulEndMilliseconds,TimeSpan FallbackDuration,float SfxVolume)
{
    internal const string StandardVisual="SynCore_startup_visual.mp4",StandardSfx="GameSyncHub_digital_assembly_sfx.wav",ReducedVisual="SynCore_startup_reduced_visual.mp4",ReducedSfx="GameSyncHub_digital_assembly_reduced_sfx.wav";
    internal static ConsoleStartupIntroProfile From(ConsolePreferences preferences)
    {
        var volume=preferences.InterfaceSounds?Math.Clamp(preferences.InterfaceVolume,0,100)/100f:0;
        return preferences.ReduceAnimations
            ?new(ReducedVisual,ReducedSfx,40,700,TimeSpan.FromMilliseconds(1450),volume)
            :new(StandardVisual,StandardSfx,120,2200,TimeSpan.FromMilliseconds(2900),volume);
    }
}

internal static class ConsoleStartupMedia
{
    internal static string? Extract(AppPaths paths,string name)
    {
        try{var resource=Application.GetResourceStream(new Uri($"/SynCore;component/Assets/Console/Startup/{name}",UriKind.Relative));if(resource is null)return null;using var memory=new MemoryStream();resource.Stream.CopyTo(memory);var bytes=memory.ToArray();var directory=Path.Combine(paths.Root,"MediaCache","startup-intro-v1");Directory.CreateDirectory(directory);var target=Path.Combine(directory,name);var hash=Convert.ToHexString(SHA256.HashData(bytes));if(!File.Exists(target)||new FileInfo(target).Length!=bytes.Length||Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target)))!=hash)File.WriteAllBytes(target,bytes);return target;}catch{return null;}
    }
}

internal static class ConsoleStartupMediaEngine
{
    private static readonly SemaphoreSlim gate=new(1,1);private static Task? warm;private static LibVLC? engine;
    internal static Task WarmAsync(AppPaths paths)=>warm??=Task.Run(async()=>{ConsoleStartupMedia.Extract(paths,ConsoleStartupIntroProfile.StandardVisual);ConsoleStartupMedia.Extract(paths,ConsoleStartupIntroProfile.StandardSfx);ConsoleStartupMedia.Extract(paths,ConsoleStartupIntroProfile.ReducedVisual);ConsoleStartupMedia.Extract(paths,ConsoleStartupIntroProfile.ReducedSfx);ConsoleStartupMedia.Extract(paths,"GameSyncHub_console_exit_simple_v2.mp4");await gate.WaitAsync();try{if(engine is not null)return;LibVLCSharp.Shared.Core.Initialize();engine=new LibVLC("--no-video-title-show","--no-snapshot-preview","--no-audio","--quiet");ControllerRuntimeDiagnostics.Write("AutoMode","startupIntroNativeEngineWarm; engine=libvlc; snapshotPreview=False");}finally{gate.Release();}});
    internal static async Task<LibVLC> GetAsync(AppPaths paths){await WarmAsync(paths);return engine??throw new InvalidOperationException("LibVLC no se pudo inicializar.");}
    internal static void Dispose(){var current=engine;engine=null;current?.Dispose();}
}
