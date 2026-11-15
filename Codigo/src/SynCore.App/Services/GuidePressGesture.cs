using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
namespace SynCore.App.Services;

internal sealed record GuideButtonState(bool Down,string ControllerIdentity,long Timestamp);

// A short gesture is accepted only on release. Repeated down/release events are ignored.
internal sealed class GuidePressGesture
{
    internal const double HoldThresholdSeconds=.6;
    internal const double FeedbackDurationSeconds=6;
    internal const double FeedbackDelaySeconds=.3;
    private long? downAt;private string identity="";private bool held;
    internal bool IsDown=>downAt.HasValue;
    internal string ControllerIdentity=>identity;
    internal double Elapsed(long now)=>downAt is long start?Math.Max(0,(now-start)/(double)Stopwatch.Frequency):0;
    internal double FeedbackProgress(long now)=>Math.Min(FeedbackDurationSeconds,Elapsed(now));
    internal double RemainingSeconds(long now)=>Math.Ceiling((FeedbackDurationSeconds-FeedbackProgress(now))*10)/10;
    internal bool ShouldShowFeedback(long now)=>IsDown&&Elapsed(now)>=FeedbackDelaySeconds;
    internal bool IsHeld(long now)=>IsDown&&(held||Elapsed(now)>=HoldThresholdSeconds);
    internal bool Observe(GuideButtonState state)
    {
        if(state.Down){if(!IsDown){downAt=state.Timestamp;identity=state.ControllerIdentity;held=false;}return false;}
        if(!IsDown||!string.Equals(identity,state.ControllerIdentity,StringComparison.OrdinalIgnoreCase))return false;
        if(state.Timestamp<downAt!.Value)return false;bool shortPress=Elapsed(state.Timestamp)<HoldThresholdSeconds;Cancel();return shortPress;
    }
    internal void Tick(long now){if(IsHeld(now))held=true;}
    internal void Cancel(){downAt=null;identity="";held=false;}
}

// Passive feedback only; this window never acquires focus or changes controller input.
internal sealed class GuidePressPresenter:IDisposable
{
    private readonly GuidePressGesture gesture=new();private readonly Action<string> shortPress;
    private readonly Func<string> theme;private readonly DispatcherTimer timer;private readonly Action<string>? diagnostic;
    private Window? window;private ProgressBar? progress;private TextBlock? duration;
    internal GuidePressPresenter(Action<string> shortPress,Func<string> theme,Action<string>? diagnostic=null)
    {
        this.shortPress=shortPress;this.theme=theme;this.diagnostic=diagnostic;timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(33)};timer.Tick+=Tick;
    }
    internal void Observe(GuideButtonState state)
    {
        diagnostic?.Invoke($"GUIDE UI RECEIVED Down={state.Down} Identity={state.ControllerIdentity} RecordedTick={state.Timestamp} DeliveryMs={(Stopwatch.GetTimestamp()-state.Timestamp)*1000d/Stopwatch.Frequency:0.000}");
        var identity=gesture.ControllerIdentity;bool accepted=gesture.Observe(state);
        if(gesture.IsDown){timer.Start();Tick(this,EventArgs.Empty);}else{timer.Stop();Hide();if(accepted)shortPress(identity);}
    }
    private void Tick(object? sender,EventArgs e)
    {
        var now=Stopwatch.GetTimestamp();gesture.Tick(now);if(!gesture.ShouldShowFeedback(now))return;
        if(window is null)
        {
            progress=new ProgressBar{Minimum=0,Maximum=GuidePressGesture.FeedbackDurationSeconds,Value=gesture.FeedbackProgress(now),Height=5,Margin=new(0,14,0,0)};
            duration=new TextBlock{Text=gesture.RemainingSeconds(now).ToString("0.0",System.Globalization.CultureInfo.GetCultureInfo("es-ES")),FontSize=14,Margin=new(0,8,0,0),TextAlignment=TextAlignment.Center};
            var content=new StackPanel();content.Children.Add(new TextBlock{Text="Apagando mando...",FontSize=24,FontWeight=FontWeights.SemiBold});content.Children.Add(progress);content.Children.Add(duration);
            window=new Window{Width=360,SizeToContent=SizeToContent.Height,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,AllowsTransparency=true,Background=Brushes.Transparent,ShowActivated=false,ShowInTaskbar=false,Focusable=false,IsHitTestVisible=false,Topmost=true,WindowStartupLocation=WindowStartupLocation.CenterScreen,Cursor=System.Windows.Input.Cursors.None,ForceCursor=true};
            var palette=ConsoleThemeService.Get(theme());window.Foreground=palette.Brush(palette.Text);progress.Foreground=palette.Brush(palette.Accent);duration.Foreground=palette.Brush(palette.Muted);
            window.Content=new Border{Background=palette.Brush(palette.PanelStrong),CornerRadius=new(16),Padding=new(24),Child=content};
            window.SourceInitialized+=(_,_)=>{var source=(HwndSource)PresentationSource.FromVisual(window)!;source.AddHook(PassiveMessage);};window.Show();
            diagnostic?.Invoke($"GUIDE FEEDBACK SHOWN Identity={gesture.ControllerIdentity} Progress={progress.Value:0.000} DurationSeconds={GuidePressGesture.FeedbackDurationSeconds}");return;
        }
        progress!.Value=gesture.FeedbackProgress(now);duration!.Text=gesture.RemainingSeconds(now).ToString("0.0",System.Globalization.CultureInfo.GetCultureInfo("es-ES"));
    }
    private static nint PassiveMessage(nint hwnd,int message,nint wparam,nint lparam,ref bool handled){if(message==0x21){handled=true;return 3;}if(message==0x84){handled=true;return -1;}return 0;}
    private void Hide(){window?.Close();window=null;progress=null;duration=null;}
    internal string ControllerIdentity=>gesture.ControllerIdentity;
    internal bool IsFeedbackVisible=>window?.IsVisible==true;
    internal double FeedbackValue=>progress?.Value??0;
    internal string? CountdownText=>duration?.Text;
    internal void Cancel(){timer.Stop();gesture.Cancel();Hide();}
    public void Dispose(){Cancel();timer.Tick-=Tick;}
}
