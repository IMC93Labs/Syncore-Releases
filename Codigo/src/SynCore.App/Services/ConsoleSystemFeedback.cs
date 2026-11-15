namespace SynCore.App.Services;

public enum ConsoleFeedbackCue { Navigate,Confirm,Back,Success,WarningError }

internal sealed class ConsoleFeedbackGate(Func<DateTimeOffset>? now=null)
{
    internal static readonly TimeSpan NavigationCooldown=TimeSpan.FromMilliseconds(35),ActionCooldown=TimeSpan.FromMilliseconds(70);
    private readonly Func<DateTimeOffset> clock=now??(()=>DateTimeOffset.UtcNow);
    private DateTimeOffset lastNavigation=DateTimeOffset.MinValue,lastAction=DateTimeOffset.MinValue;
    private ConsoleFeedbackCue lastActionCue;
    private readonly object sync=new();
    public bool TryEnter(ConsoleFeedbackCue cue)
    {
        var current=clock();lock(sync)
        {
            if(cue==ConsoleFeedbackCue.Navigate){if(current-lastNavigation<NavigationCooldown)return false;lastNavigation=current;return true;}
            if(cue==lastActionCue&&current-lastAction<ActionCooldown)return false;lastActionCue=cue;lastAction=current;return true;
        }
    }
}

internal sealed class ConsoleSystemFeedback : IDisposable
{
    private readonly Func<ConsoleUiSound,bool> playAudio;
    private readonly IConsoleFeedbackVibrationProvider? vibration;
    private readonly Func<ConsolePreferences> preferences;
    private readonly Func<bool> hapticsActive;
    private readonly ConsoleFeedbackGate gate;
    private readonly object sync=new();
    private CancellationTokenSource? vibrationCancellation;
    private Task vibrationTask=Task.CompletedTask;
    private ConsoleHapticCue? activeVibrationCue;
    private int userInteractionDepth;
    private bool disposed,lastInteractionHaptics;

    internal ConsoleSystemFeedback(ConsoleAudioService audio,IGamepadInputProvider gamepad,Func<ConsolePreferences> preferences,Func<bool> hapticsActive,ConsoleFeedbackGate? gate=null)
        :this(audio.PlayUi,gamepad as IConsoleFeedbackVibrationProvider,preferences,hapticsActive,gate){}
    internal ConsoleSystemFeedback(Func<ConsoleUiSound,bool> playAudio,IConsoleFeedbackVibrationProvider? vibration,Func<ConsolePreferences> preferences,Func<bool>? hapticsActive=null,ConsoleFeedbackGate? gate=null)
    {this.playAudio=playAudio;this.vibration=vibration;this.preferences=preferences;this.hapticsActive=hapticsActive??(()=>true);this.gate=gate??new();}

    public IDisposable BeginUserInteraction(ConsoleAction action,bool emitInitial=true)
    {
        if(disposed)return EmptyScope.Instance;lastInteractionHaptics=hapticsActive();Interlocked.Increment(ref userInteractionDepth);if(emitInitial)Play(ActionCue(action));return new Scope(this);
    }
    public IDisposable BeginUserInteraction(ConsoleFeedbackCue cue)
    {
        if(disposed)return EmptyScope.Instance;lastInteractionHaptics=hapticsActive();Interlocked.Increment(ref userInteractionDepth);Play(cue);return new Scope(this);
    }
    public bool Play(ConsoleFeedbackCue cue)=>Volatile.Read(ref userInteractionDepth)>0&&PlayCore(cue);
    public bool PlayUser(ConsoleFeedbackCue cue,bool allowHaptics=true){lastInteractionHaptics=allowHaptics;return !disposed&&PlayCore(cue,allowHaptics);}
    public bool PlaySystem(ConsoleFeedbackCue cue)=>!disposed&&PlayCore(cue);
    public void ControllerConnectionChanged(bool connected){if(!connected)CancelVibration();}

    private bool PlayCore(ConsoleFeedbackCue cue,bool? allowHaptics=null)
    {
        if(disposed||!gate.TryEnter(cue))return false;var value=preferences();var played=false;
        if(value.InterfaceSounds)played=playAudio(AudioCue(cue));
        if((allowHaptics??lastInteractionHaptics)&&value.InterfaceVibration&&value.VibrationIntensity>0&&vibration is not null){QueueVibration(HapticCue(cue),value.VibrationIntensity);played=true;}
        return played;
    }
    private void QueueVibration(ConsoleHapticCue cue,int intensity)
    {
        CancellationTokenSource next;Task previous;
        lock(sync)
        {
            // Repeated navigation must not keep cancelling a pulse before the device finishes it.
            // Drop overlapping navigation pulses instead of accumulating a delayed haptic queue.
            if(cue==ConsoleHapticCue.Navigate&&activeVibrationCue==cue&&!vibrationTask.IsCompleted)return;
            vibrationCancellation?.Cancel();next=new CancellationTokenSource();vibrationCancellation=next;activeVibrationCue=cue;previous=vibrationTask;vibrationTask=RunAsync(previous,next,cue,intensity);
        }
    }
    private async Task RunAsync(Task previous,CancellationTokenSource owner,ConsoleHapticCue cue,int intensity)
    {
        try{try{await previous.ConfigureAwait(false);}catch{}if(!owner.IsCancellationRequested&&vibration is not null)await vibration.PlayConsoleFeedbackVibrationAsync(cue,intensity,owner.Token).ConfigureAwait(false);}
        catch(OperationCanceledException)when(owner.IsCancellationRequested){}
        finally{lock(sync){if(ReferenceEquals(vibrationCancellation,owner))vibrationCancellation=null;}owner.Dispose();}
    }
    private void CancelVibration()
    {
        CancellationTokenSource? current;lock(sync){current=vibrationCancellation;vibrationCancellation=null;}current?.Cancel();vibration?.StopConsoleVibration();
    }
    internal Task PendingHaptics{get{lock(sync)return vibrationTask;}}
    private void EndUserInteraction()=>Interlocked.Decrement(ref userInteractionDepth);
    public void Dispose(){if(disposed)return;disposed=true;CancelVibration();}

    internal static ConsoleFeedbackCue ActionCue(ConsoleAction action)=>action switch
    {
        ConsoleAction.Up or ConsoleAction.Down or ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.NextPage or ConsoleAction.PreviousPage or ConsoleAction.Home or ConsoleAction.End=>ConsoleFeedbackCue.Navigate,
        ConsoleAction.Back=>ConsoleFeedbackCue.Back,
        _=>ConsoleFeedbackCue.Confirm
    };
    private static ConsoleUiSound AudioCue(ConsoleFeedbackCue cue)=>cue switch{ConsoleFeedbackCue.Navigate=>ConsoleUiSound.Move,ConsoleFeedbackCue.Back=>ConsoleUiSound.Back,ConsoleFeedbackCue.Success=>ConsoleUiSound.Notification,ConsoleFeedbackCue.WarningError=>ConsoleUiSound.Error,_=>ConsoleUiSound.Accept};
    private static ConsoleHapticCue HapticCue(ConsoleFeedbackCue cue)=>cue switch{ConsoleFeedbackCue.Navigate=>ConsoleHapticCue.Navigate,ConsoleFeedbackCue.Back=>ConsoleHapticCue.Back,ConsoleFeedbackCue.Success=>ConsoleHapticCue.Success,ConsoleFeedbackCue.WarningError=>ConsoleHapticCue.WarningError,_=>ConsoleHapticCue.Confirm};

    private sealed class Scope(ConsoleSystemFeedback owner):IDisposable{private ConsoleSystemFeedback? value=owner;public void Dispose()=>Interlocked.Exchange(ref value,null)?.EndUserInteraction();}
    private sealed class EmptyScope:IDisposable{public static readonly EmptyScope Instance=new();public void Dispose(){}}
}
