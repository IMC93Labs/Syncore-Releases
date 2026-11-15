namespace SynCore.App.Services;

internal enum ConsoleBackgroundMotionKind { Static,SlowZoom,SoftPan }

internal sealed record ConsoleBackgroundMotionProfile(ConsoleBackgroundMotionKind Kind,TimeSpan Duration,double Scale,double OffsetXRatio,double OffsetYRatio)
{
    internal static ConsoleBackgroundMotionProfile From(ConsolePreferences preferences)
    {
        if(preferences.ReduceAnimations||preferences.BackgroundMotion=="Estático")return new(ConsoleBackgroundMotionKind.Static,TimeSpan.Zero,1,0,0);
        var duration=preferences.BackgroundMotionSpeed switch{"Lenta"=>TimeSpan.FromSeconds(20),"Rápida"=>TimeSpan.FromSeconds(8),_=>TimeSpan.FromSeconds(12)};
        return preferences.BackgroundMotion=="Pan suave"
            ?new(ConsoleBackgroundMotionKind.SoftPan,duration,1.05,.02,-.016)
            :new(ConsoleBackgroundMotionKind.SlowZoom,duration,1.045,0,0);
    }
}
