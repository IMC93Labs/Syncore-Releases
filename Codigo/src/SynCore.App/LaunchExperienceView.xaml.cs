using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SynCore.App.Services;

namespace SynCore.App;

public partial class LaunchExperienceView : UserControl
{
    private readonly Stopwatch frameClock=new();
    private bool rendering;
    private double lastFrame,nextFrame;
    private MiniArcadeState? state;
    private IGamepadInputProvider? gamepad;
    private MiniArcadeEngine? engine;
    private MiniArcadeSounds? audio;
    private long generation;
    private int lastScore=-1,lastCue;
    private bool configuring,wasActive;
    internal bool IsRunning=>rendering;
    internal string GameName=>GameTitle.Text;
    internal string Status { get=>LoadStatus.Text;set=>LoadStatus.Text=value; }
    internal MiniArcadeEngine? Engine=>engine;
    internal Func<bool>? InteractionAllowed { get; set; }
    public LaunchExperienceView()
    {
        InitializeComponent();
        Unloaded+=(_,_)=>Stop();
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)Stop();};
    }
    internal async void Begin(string title,ImageSource artwork,MiniArcadeState preferences,IGamepadInputProvider? input,ImageSource? background=null)
    {
        Stop();var current=++generation;GameTitle.Text=title;Artwork.Source=artwork;Backdrop.Source=background??artwork;state=preferences;gamepad=input;
        Status="Preparando el lanzamiento…";ResumeActivity();
        try
        {
            await preferences.Ready;
            if(generation!=current)return;
            configuring=true;SoundOption.IsChecked=preferences.Sounds;configuring=false;
            ArcadePanel.Visibility=preferences.Enabled?Visibility.Visible:Visibility.Collapsed;
            if(!preferences.Enabled)return;
            engine=new();engine.Reset(preferences.LastGame);Arena.Engine=engine;RefreshGame();
            lastFrame=nextFrame=0;frameClock.Restart();rendering=true;CompositionTarget.Rendering+=Tick;
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){DisableArcade();}
    }
    internal void ResumeActivity()=>Spinner.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromSeconds(1.1)){RepeatBehavior=RepeatBehavior.Forever});
    internal void Stop()
    {
        generation++;StopRendering();frameClock.Reset();wasActive=false;
        if(engine is not null)state?.ProtectRecord(engine.Game,engine.Score);
        engine=null;Arena.Engine=null;Artwork.Source=null;Backdrop.Source=null;gamepad=null;state=null;audio?.Dispose();audio=null;
        Spinner.BeginAnimation(RotateTransform.AngleProperty,null);
    }
    internal void FreezeForHandoff()
    {
        generation++;StopRendering();frameClock.Reset();wasActive=false;
        if(engine is not null)state?.ProtectRecord(engine.Game,engine.Score);
        engine=null;Arena.Engine=null;ArcadePanel.Visibility=Visibility.Collapsed;gamepad=null;audio?.Dispose();audio=null;
        Spinner.BeginAnimation(RotateTransform.AngleProperty,null);
    }
    private bool MayPlay=>IsVisible&&Window.GetWindow(this) is{IsActive:true,WindowState:not WindowState.Minimized}&&(InteractionAllowed?.Invoke()??true);
    internal bool HandleAction(ConsoleAction action)
    {
        if(engine is null||!MayPlay)return false;
        if(action is ConsoleAction.NextPage or ConsoleAction.PreviousPage){Switch(action==ConsoleAction.NextPage?1:-1);return true;}
        if(action is ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down or ConsoleAction.Accept){if(engine.IsOver)state?.ProtectRecord(engine.Game,engine.Score);engine.Act(action);return true;}
        return false;
    }
    internal bool HandleKey(KeyEventArgs e)
    {
        if(engine is null||!MayPlay||Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))return false;
        var action=e.Key switch{Key.Q or Key.PageUp=>ConsoleAction.PreviousPage,Key.E or Key.PageDown=>ConsoleAction.NextPage,Key.A or Key.Left=>ConsoleAction.Left,Key.D or Key.Right=>ConsoleAction.Right,Key.W or Key.Up=>ConsoleAction.Up,Key.S or Key.Down=>ConsoleAction.Down,Key.Space or Key.Enter=>ConsoleAction.Accept,_=>ConsoleAction.None};
        if(action==ConsoleAction.None)return false;
        if(!e.IsRepeat)HandleAction(action);
        e.Handled=true;return true;
    }
    private void Tick(object? sender,EventArgs e)
    {
        try
        {
            if(engine is null)return;
            var elapsed=frameClock.Elapsed.TotalSeconds;
            if(elapsed+.0005<nextFrame)return;
            var dt=elapsed-lastFrame;if(dt>.25)RuntimeLifecycleDiagnostics.Candidate($"ArcadeFrameGap elapsedMs={dt*1000:F1} active={MayPlay}");lastFrame=elapsed;nextFrame=Math.Max(nextFrame+1d/60,elapsed);
            var active=MayPlay;
            Arena.Paused=!active;
            if(!active)
            {
                if(wasActive){audio?.Dispose();audio=null;Arena.InvalidateVisual();}wasActive=false;return;
            }
            var resuming=!wasActive;wasActive=true;
            var keyboard=(Keyboard.IsKeyDown(Key.Left)||Keyboard.IsKeyDown(Key.A)?-1:0)+(Keyboard.IsKeyDown(Key.Right)||Keyboard.IsKeyDown(Key.D)?1:0);
            var axis=keyboard!=0?keyboard:gamepad is IArcadeDirectionalState directions?directions.ArcadeHorizontalAxis:0;
            if(!resuming&&(!engine.Started||engine.IsOver)&&axis==0)return;
            engine.Step(dt,axis);
            if(engine.IsOver)state?.ProtectRecord(engine.Game,engine.Score);
            if(engine.Score!=lastScore)
            {
                lastScore=engine.Score;
                Scores.Text=$"Puntuación  {engine.Score:N0}     ·     Récord  {Math.Max(engine.Score,state?.Record(engine.Game)??0):N0}";
            }
            if(state?.PersistenceError is{} error)Scores.ToolTip=error;
            if(engine.Cue!=lastCue){lastCue=engine.Cue;if(state?.Sounds==true)(audio??=new()).Play(engine.IsOver);}
            Arena.InvalidateVisual();
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){DisableArcade();}
    }
    private void DisableArcade()
    {
        StopRendering();engine=null;Arena.Engine=null;gamepad=null;audio?.Dispose();audio=null;ArcadePanel.Visibility=Visibility.Collapsed;
    }
    private void StopRendering(){if(rendering)CompositionTarget.Rendering-=Tick;rendering=false;}
    private void Switch(int delta)
    {
        if(engine is null||state is null||!MayPlay)return;
        state.ProtectRecord(engine.Game,engine.Score);var game=(MiniArcadeGame)(((int)engine.Game+delta+4)%4);
        engine.Reset(game);state.Select(game);lastFrame=nextFrame=0;frameClock.Restart();RefreshGame();Arena.InvalidateVisual();
    }
    internal void RefreshGame()
    {
        if(engine is null)return;lastScore=-1;lastCue=0;Arena.Paused=false;
        ArcadeTitle.Text=engine.Game switch{MiniArcadeGame.DinoRun=>"Dino Run",_=>engine.Game.ToString()};
        Controls.Text=engine.Game switch
        {
            MiniArcadeGame.Snake=>"Cruceta / stick / WASD: dirigir · A / ✕ / Espacio: empezar o reiniciar",
            MiniArcadeGame.Breakout=>"← → / stick: mover · A / ✕ / Espacio: lanzar o reiniciar",
            _=>"A / ✕ / ↑ / Espacio: "+(engine.Game==MiniArcadeGame.Flappy?"volar":"saltar")+" · Espacio: reiniciar"
        }+"    |    L1 / R1 · Q / E: cambiar juego";
        Scores.Text=$"Puntuación  {engine.Score:N0}     ·     Récord  {state?.Record(engine.Game)??0:N0}";
    }
    private void Previous_Click(object sender,RoutedEventArgs e)=>Switch(-1);
    private void Next_Click(object sender,RoutedEventArgs e)=>Switch(1);
    private void Sounds_Changed(object sender,RoutedEventArgs e)
    {
        if(configuring||state is null)return;
        _=state.SetSoundsAsync(SoundOption.IsChecked==true);
        if(SoundOption.IsChecked!=true){audio?.Dispose();audio=null;}
    }
}
