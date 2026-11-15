using System.IO;
using System.Globalization;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.App.Services;

public enum OsdMode { Disabled,Own,Rtss,Auto }
public enum OsdPosition { TopLeft,TopRight,BottomLeft,BottomRight }
public sealed class OsdSettings
{
    public OsdMode Mode { get; set; }=OsdMode.Disabled;
    public OsdPosition Position { get; set; }=OsdPosition.TopRight;
    public int SizePercent { get; set; }=100;
    public bool ShowFps { get; set; }=true;
    public bool ShowFrameTime { get; set; }=true;
    public bool ShowCpu { get; set; }=true;
    public bool ShowGpu { get; set; }=true;
    public bool ShowRam { get; set; }=true;
    public bool ShowVram { get; set; }=true;
    public bool ShowGpuTemperature { get; set; }
    public bool ShowCpuTemperature { get; set; }
}

public sealed class ConsolePreferences
{
    public int SchemaVersion { get; set; }=14;
    public bool StartInConsole { get; set; }
    public bool RememberLastScreen { get; set; }=true;
    public bool RememberLastGame { get; set; }=true;
    public bool ShowStartupAnimation { get; set; }=true;
    public bool ConfirmBeforeExit { get; set; }=true;
    public bool MinimizeWhenLaunching { get; set; }=true;
    public bool ReturnAfterGame { get; set; }=true;
    public bool ShowCommandBar { get; set; }=true;
    public string LastScreen { get; set; }="Library";
    public string Background { get; set; }="Aurora y mar";
    public string ConsoleTheme { get; set; }=ConsoleThemeService.DefaultTheme;
    public string? CustomBackgroundImagePath { get; set; }
    public bool Fullscreen { get; set; }=true;
    public bool Borderless { get; set; }=true;
    public string PreferredMonitor { get; set; }="Automático";
    public bool AutomaticResolution { get; set; }=true;
    public string InterfaceScale { get; set; }="Normal";
    public int BackgroundIntensity { get; set; }=72;
    public string BackgroundMotion { get; set; }="Pan suave";
    public string BackgroundMotionSpeed { get; set; }="Normal";
    public string Animations { get; set; }="Completas";
    public bool ShowClock { get; set; }=true;
    public bool Use24HourClock { get; set; }=CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');
    public bool SafeAreas { get; set; }=true;
    public bool HighContrast { get; set; }
    public bool InterfaceSounds { get; set; }=true;
    public int InterfaceVolume { get; set; }=65;
    public bool AmbientMusic { get; set; }=true;
    public string? CustomAmbientAudioPath { get; set; }
    public string MusicTrack { get; set; }="Nova";
    public int MusicVolume { get; set; }=25;
    public bool MuteWhenLaunching { get; set; }=true;
    public bool NotificationSound { get; set; }=true;
    public bool AutoEnterWithController { get; set; }=true;
    public string ControllerIcons { get; set; }="Automático";
    public bool InterfaceVibration { get; set; }=true;
    public int VibrationIntensity { get; set; }=65;
    public string StickRepeat { get; set; }="Normal";
    public int DeadZone { get; set; }=20;
    public string PreferredController { get; set; }="Automático";
    public bool PerformanceOverlayShortcut { get; set; }=true;
    public bool PerformanceOverlayShortcutConfigured { get; set; }
    public string PerformanceOverlayHotkey { get; set; }=PerformanceOverlayService.Automatic;
    public OsdSettings Osd { get; set; }=new();
    public string LibrarySort { get; set; }="Jugados recientemente";
    public bool ShowRecent { get; set; }=true;
    public bool ShowFavorites { get; set; }=true;
    public bool HideNotInstalled { get; set; }
    public bool ShowHiddenGames { get; set; }
    public List<Guid> HiddenGameIds { get; set; }=[];
    public string CoverSize { get; set; }="Normal";
    public string CarouselPosition { get; set; }="Abajo";
    public int InterfaceHorizontalOffset { get; set; }
    public int CarouselVerticalOffset { get; set; }
    public int CarouselCoverSize { get; set; }=100;
    public int FocusedCoverSize { get; set; }=110;
    public int CarouselSpacing { get; set; }=10;
    public bool ShowGameTitle { get; set; }
    public int VisibleGames { get; set; }=5;
    public bool DynamicGameBackground { get; set; }=true;
    public bool UseGameLogo { get; set; }=true;
    public bool UseDefaultBackground { get; set; }=true;
    public bool ShowPlayTime { get; set; }=true;
    public bool ShowLastSession { get; set; }=true;
    public bool ShowSaveStatus { get; set; }=true;
    public bool WorkOffline { get; set; }
    public bool ShowNotifications { get; set; }=true;
    public string NotificationDuration { get; set; }="Normal";
    public bool NotifySyncCompleted { get; set; }=true;
    public bool NotifyOffline { get; set; }=true;
    public bool NotifyConflict { get; set; }=true;
    public bool NotifyPendingSave { get; set; }=true;
    public bool DoNotDisturbInGame { get; set; }=true;
    public bool LargeText { get; set; }
    public bool ReduceAnimations { get; set; }
    public bool ReduceTransparency { get; set; }
    public bool KeepControlHelpVisible { get; set; }=true;
    public bool LongerConfirmations { get; set; }
    public string ColorPalette { get; set; }="Estándar";
    public string IdleAfter { get; set; }="Nunca";
}

public interface IConsolePreferencesService
{
    Task<ConsolePreferences> LoadAsync(CancellationToken ct=default);
    Task SaveAsync(ConsolePreferences value,CancellationToken ct=default);
    Task<ConsolePreferences> ResetAsync(CancellationToken ct=default);
}

public sealed class ConsolePreferencesService(ISettingsRepository settings) : IConsolePreferencesService
{
    internal const string Key="console.preferences.v2";
    private static readonly JsonSerializerOptions JsonOptions=new(){PropertyNameCaseInsensitive=true};

    public async Task<ConsolePreferences> LoadAsync(CancellationToken ct=default)
    {
        var raw=await settings.GetAsync(Key,ct);
        if(!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                var value=JsonSerializer.Deserialize<ConsolePreferences>(raw,JsonOptions)??new();
                using var document=JsonDocument.Parse(raw);var root=document.RootElement;
                var schemaProperty=root.EnumerateObject().FirstOrDefault(property=>property.Name.Equals(nameof(ConsolePreferences.SchemaVersion),StringComparison.OrdinalIgnoreCase));
                var previousSchema=schemaProperty.Value.ValueKind==JsonValueKind.Number&&schemaProperty.Value.TryGetInt32(out var schema)?schema:0;
                if(!Has(root,nameof(ConsolePreferences.AmbientMusic)))value.AmbientMusic=true;
                if(!Has(root,nameof(ConsolePreferences.InterfaceSounds)))value.InterfaceSounds=true;
                if(!Has(root,nameof(ConsolePreferences.MusicVolume)))value.MusicVolume=25;
                if(!Has(root,nameof(ConsolePreferences.InterfaceVolume)))value.InterfaceVolume=65;
                if(!Has(root,nameof(ConsolePreferences.Osd)))value.Osd=new(){Mode=value.PerformanceOverlayShortcut?OsdMode.Rtss:OsdMode.Disabled};
                if(!Has(root,nameof(ConsolePreferences.PerformanceOverlayShortcutConfigured)))
                {
                    value.PerformanceOverlayShortcut=true;
                    value.PerformanceOverlayShortcutConfigured=false;
                }
                if(!Has(root,nameof(ConsolePreferences.CarouselCoverSize)))value.CarouselCoverSize=value.CoverSize switch{"Pequeño"=>88,"Grande"=>112,_=>100};
                if(previousSchema<6)value.MusicTrack="Nova";
                if(previousSchema<11)
                {
                    value.ShowCommandBar=value.ShowCommandBar&&value.KeepControlHelpVisible;
                    value.ReduceAnimations=value.ReduceAnimations||!value.Animations.Equals("Completas",StringComparison.OrdinalIgnoreCase);
                }
                if(previousSchema<12)value.InterfaceVibration=true;
                if(!Has(root,nameof(ConsolePreferences.VibrationIntensity)))value.VibrationIntensity=65;
                if(previousSchema<13)
                {
                    if(!Has(root,nameof(ConsolePreferences.InterfaceVolume))||value.InterfaceVolume==35)value.InterfaceVolume=65;
                    if(!Has(root,nameof(ConsolePreferences.VibrationIntensity))||value.VibrationIntensity==30)value.VibrationIntensity=65;
                }
                return Normalize(value);
            }
            catch(JsonException){return await ResetAsync(ct);}
        }
        var migrated=new ConsolePreferences();
        var oldBackground=await settings.GetAsync("console.background",ct);
        var oldMusic=await settings.GetAsync("console.music",ct);
        if(oldBackground is not null)migrated.Background="Aurora y mar";
        if(oldMusic=="Silencio")migrated.AmbientMusic=false;
        await SaveAsync(migrated,ct);
        return migrated;
    }

    public Task SaveAsync(ConsolePreferences value,CancellationToken ct=default)
    {
        value=Normalize(value);return settings.SetAsync(Key,JsonSerializer.Serialize(value,JsonOptions),ct);
    }

    public async Task<ConsolePreferences> ResetAsync(CancellationToken ct=default)
    {
        var value=new ConsolePreferences();await SaveAsync(value,ct);return value;
    }

    private static ConsolePreferences Normalize(ConsolePreferences value)
    {
        value.SchemaVersion=14;value.Background="Aurora y mar";value.ConsoleTheme=ConsoleThemeService.Normalize(value.ConsoleTheme);value.Osd??=new();
        if(!Enum.IsDefined(value.Osd.Mode))value.Osd.Mode=OsdMode.Disabled;if(!Enum.IsDefined(value.Osd.Position))value.Osd.Position=OsdPosition.TopRight;
        value.Osd.SizePercent=Math.Clamp(value.Osd.SizePercent,75,150);
        value.HiddenGameIds=(value.HiddenGameIds??[]).Where(value=>value!=Guid.Empty).Distinct().ToList();
        value.KeepControlHelpVisible=value.ShowCommandBar;
        value.Animations=value.ReduceAnimations?"Reducidas":"Completas";
        value.InterfaceVolume=Math.Clamp(value.InterfaceVolume,0,100);value.MusicVolume=Math.Clamp(value.MusicVolume,0,150);
        if(!string.IsNullOrWhiteSpace(value.CustomAmbientAudioPath)){try{value.CustomAmbientAudioPath=Path.GetFullPath(value.CustomAmbientAudioPath);}catch{value.CustomAmbientAudioPath=null;}}
        if(!string.IsNullOrWhiteSpace(value.CustomBackgroundImagePath)){try{value.CustomBackgroundImagePath=Path.GetFullPath(value.CustomBackgroundImagePath);}catch{value.CustomBackgroundImagePath=null;}}
        value.BackgroundIntensity=Math.Clamp(value.BackgroundIntensity,25,100);
        if(value.BackgroundMotion is not ("Estático" or "Zoom lento" or "Pan suave"))value.BackgroundMotion="Estático";
        if(value.BackgroundMotionSpeed is not ("Lenta" or "Normal" or "Rápida"))value.BackgroundMotionSpeed="Normal";
        value.VibrationIntensity=Math.Clamp(value.VibrationIntensity,0,200);value.DeadZone=Math.Clamp(value.DeadZone,5,50);value.VisibleGames=Math.Clamp(value.VisibleGames,4,6);value.InterfaceHorizontalOffset=Math.Clamp(value.InterfaceHorizontalOffset,-20,20);value.CarouselVerticalOffset=Math.Clamp(value.CarouselVerticalOffset,-120,120);value.CarouselCoverSize=Math.Clamp(value.CarouselCoverSize,80,120);value.FocusedCoverSize=100+Math.Clamp((int)Math.Round((value.FocusedCoverSize-100)/5d,MidpointRounding.AwayFromZero),0,8)*5;value.CarouselSpacing=Math.Clamp(value.CarouselSpacing,0,20);
        if(value.CarouselPosition is not ("Arriba" or "Centro" or "Abajo" or "Izquierda" or "Derecha"))value.CarouselPosition="Arriba";
        value.LibrarySort=value.LibrarySort switch{"Nombre A–Z" or "Nombre A-Z" or "Nombre"=>"Nombre A–Z","Nombre Z–A" or "Nombre Z-A"=>"Nombre Z–A","Favoritos"=>"Favoritos","Todos los juegos"=>"Todos los juegos",_=>"Jugados recientemente"};

        if(value.Animations is not ("Completas" or "Reducidas" or "Desactivadas"))value.Animations="Completas";
        if(value.IdleAfter is not ("Nunca" or "5 minutos" or "10 minutos" or "20 minutos"))value.IdleAfter="Nunca";
        if(value.InterfaceScale is not ("Pequeña" or "Normal" or "Grande"))value.InterfaceScale="Normal";
        if(value.MusicTrack is not ("Nova" or "Aurora"))value.MusicTrack="Nova";
        if(string.IsNullOrWhiteSpace(value.PerformanceOverlayHotkey)||PerformanceOverlayService.ParseDisplayHotkey(value.PerformanceOverlayHotkey) is null&&!value.PerformanceOverlayHotkey.Equals(PerformanceOverlayService.Automatic,StringComparison.OrdinalIgnoreCase))value.PerformanceOverlayHotkey=PerformanceOverlayService.Automatic;
        return value;
    }

    private static bool Has(JsonElement root,string name)=>root.EnumerateObject().Any(property=>property.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
}
