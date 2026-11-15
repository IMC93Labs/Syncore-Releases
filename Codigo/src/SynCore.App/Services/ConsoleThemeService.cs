using System.Windows;
using System.Windows.Media;

namespace SynCore.App.Services;

public sealed record ConsoleThemePalette(
    string Name,Color Background,Color Surface,Color Panel,Color PanelStrong,Color Border,
    Color Accent,Color AccentStrong,Color Text,Color Muted,Color Overlay,
    Color Success,Color Warning,Color Error)
{
    public Brush Brush(Color color)
    {
        var brush=new SolidColorBrush(color);brush.Freeze();return brush;
    }
}

public static class ConsoleThemeService
{
    public const string DefaultTheme="Predeterminado";
    private static readonly IReadOnlyDictionary<string,ConsoleThemePalette> Palettes=
        new[]{
            Theme(DefaultTheme,"#0B0D0E","#131617","#E6131617","#F0181F20","#FF333A37","#B7F52A","#8ED118","#F3F5F2","#989F9B","#E60B0D0E","#75BD78","#D9AE55","#D96A63"),
            Theme("Oscuro","#06080C","#0D1117","#E60D1117","#F0151A21","#FF252D37","#8FA7C2","#C0CCDA","#F3F5F7","#949EAA","#E606080C","#75917D","#AB8650","#AF5B61"),
            Theme("Azul","#080C12","#111822","#E6111822","#F0192430","#FF2D3947","#789BC3","#B5C9DF","#F4F6F8","#99A6B5","#E6080C12","#769280","#B08A53","#B45D63"),
            Theme("Rojo","#0D090B","#181316","#E6181316","#F0221A1F","#FF3B3036","#A78389","#CFB9BD","#F4F6F8","#A79CA0","#E60D090B","#7A9581","#B18A52","#B96368"),
            Theme("Verde","#080D0B","#111915","#E6111915","#F019241F","#FF2D3A34","#7E9D8C","#B9CEC3","#F4F6F8","#99A69F","#E6080D0B","#75957F","#B18B53","#B45D63"),
            Theme("Claro","#171B21","#20262E","#E620262E","#F029313B","#FF3B4551","#91A9C5","#CBD6E2","#F7F8FA","#B2BBC5","#E6171B21","#82A089","#BE955B","#C3676D"),
            Theme("Minimalista","#111514","#202623","#FF202623","#FF292F2C","#FF454E48","#B7F52A","#8ED118","#F3F5F2","#AFB9B0","#FF111514","#8BC997","#E8BC69","#ED8A82"),
            Theme("Cristal","#080F17","#263544","#88263544","#C0304351","#AA8BABB5","#BDD9B2","#E2F1DC","#FFFFFF","#C7D5DC","#AA080F17","#9DDEA9","#F0CC88","#F7A69C"),
            Theme("Alto contraste","#000000","#080808","#FF080808","#FF171717","#FFFFFFFF","#D0FF51","#D0FF51","#FFFFFF","#E0E0E0","#FF000000","#A8FFB2","#FFE08A","#FFADA8")
        }.ToDictionary(value=>value.Name,StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> Names { get; }=[DefaultTheme,"Oscuro","Azul","Rojo","Verde","Claro","Minimalista","Cristal","Alto contraste"];
    public static string Normalize(string? name)=>name is not null&&Palettes.ContainsKey(name)?Palettes.Keys.First(key=>key.Equals(name,StringComparison.OrdinalIgnoreCase)):DefaultTheme;
    public static ConsoleThemePalette Get(string? name)=>Palettes[Normalize(name)];

    public static void Apply(ResourceDictionary resources,string? name)
    {
        var p=Get(name);
        Set(resources,"ConsoleThemeBackgroundBrush",p.Background);Set(resources,"ConsoleThemeSurfaceBrush",p.Surface);
        Set(resources,"ConsoleThemePanelBrush",p.Panel);Set(resources,"ConsoleThemePanelStrongBrush",p.PanelStrong);
        Set(resources,"ConsoleThemeBorderBrush",p.Border);Set(resources,"ConsoleThemeAccentBrush",p.Accent);
        Set(resources,"ConsoleThemeAccentStrongBrush",p.AccentStrong);Set(resources,"ConsoleThemeTextBrush",p.Text);
        Set(resources,"ConsoleThemeMutedBrush",p.Muted);Set(resources,"ConsoleThemeOverlayBrush",p.Overlay);
        Set(resources,"ConsoleThemeSuccessBrush",p.Success);Set(resources,"ConsoleThemeWarningBrush",p.Warning);Set(resources,"ConsoleThemeErrorBrush",p.Error);
        resources["ConsoleVisualBackgroundColor"]=p.Background;resources["ConsoleVisualSurfaceColor"]=p.Surface;resources["ConsoleVisualSurfaceStrongColor"]=p.PanelStrong;resources["ConsoleVisualBorderColor"]=p.Border;resources["ConsoleVisualTextPrimaryColor"]=p.Text;resources["ConsoleVisualTextSecondaryColor"]=p.Muted;resources["ConsoleVisualFocusColor"]=p.Accent;resources["ConsoleVisualSuccessColor"]=p.Success;resources["ConsoleVisualWarningColor"]=p.Warning;resources["ConsoleVisualDangerColor"]=p.Error;
        Set(resources,"ConsoleVisualBackgroundBrush",p.Background);Set(resources,"ConsoleVisualSurfaceBrush",p.Panel);Set(resources,"ConsoleVisualSurfaceStrongBrush",p.PanelStrong);
        Set(resources,"ConsoleVisualOverlayBrush",p.Overlay);Set(resources,"ConsoleVisualBorderBrush",p.Border);Set(resources,"ConsoleVisualTextPrimaryBrush",p.Text);Set(resources,"ConsoleVisualTextSecondaryBrush",p.Muted);Set(resources,"ConsoleVisualMutedBrush",p.Muted);
        Set(resources,"ConsoleVisualFocusBrush",p.Accent);Set(resources,"ConsoleVisualActiveBrush",WithAlpha(p.Accent,96));
        Set(resources,"ConsoleVisualSelectedBrush",WithAlpha(p.Accent,52));Set(resources,"ConsoleVisualCurrentBrush",p.Success);Set(resources,"ConsoleVisualSuccessBrush",p.Success);Set(resources,"ConsoleVisualWarningBrush",p.Warning);
        Set(resources,"ConsoleVisualDangerBrush",p.Error);Set(resources,"ConsoleVisualDisabledBrush",WithAlpha(p.Muted,102));
        resources["ConsoleThemeBackgroundColor"]=p.Background;resources["ConsoleThemeBackgroundSoftColor"]=WithAlpha(p.Background,120);resources["ConsoleThemeBackgroundVeilColor"]=WithAlpha(p.Background,188);resources["ConsoleThemeOverlayColor"]=p.Overlay;
        var minimal=p.Name=="Minimalista";var glass=p.Name=="Cristal";var contrast=p.Name=="Alto contraste";
        resources["ConsoleRadiusSmall"]=new CornerRadius(minimal||contrast?4:10);resources["ConsoleRadiusMedium"]=new CornerRadius(minimal||contrast?6:glass?18:16);resources["ConsoleRadiusLarge"]=new CornerRadius(minimal||contrast?8:glass?32:24);resources["ConsoleRadiusModal"]=new CornerRadius(minimal||contrast?12:32);
        resources["ConsoleBorderThin"]=new Thickness(contrast?2:minimal?0:1);resources["ConsoleBorderFocus"]=new Thickness(contrast?4:minimal?2:3);
        if(minimal){Set(resources,"ConsoleVisualActiveBrush",WithAlpha(p.Accent,36));Set(resources,"ConsoleVisualSelectedBrush",WithAlpha(p.Accent,20));}
        if(contrast){Set(resources,"ConsoleVisualActiveBrush",Color.FromRgb(48,56,24));Set(resources,"ConsoleVisualSelectedBrush",Color.FromRgb(40,40,40));resources["ConsoleThemeBackgroundVeilColor"]=WithAlpha(p.Background,230);}
        if(glass)resources["ConsoleThemeBackgroundVeilColor"]=WithAlpha(p.Background,110);
    }

    // Scoped to Settings and Control Center; the library and PC retain their own theme.
    internal static void ApplyControlPanel(ResourceDictionary resources)
    {
        foreach(var pair in new Dictionary<string,string>{
            ["ConsoleVisualBackgroundBrush"]="#070F16",["ConsoleVisualSurfaceBrush"]="#101C27",
            ["ConsoleVisualSurfaceStrongBrush"]="#0B1721",["ConsoleVisualBorderBrush"]="#284659",
            ["ConsoleVisualTextPrimaryBrush"]="#F4F7FA",["ConsoleVisualTextSecondaryBrush"]="#ADB8C4",
            ["ConsoleVisualFocusBrush"]="#BBFA18",["ConsoleVisualSelectedBrush"]="#243BFA18",
            ["ConsoleVisualActiveBrush"]="#4000E5EB"})
            Set(resources,pair.Key,(Color)ColorConverter.ConvertFromString(pair.Value));
    }

    public static void ApplyToConsoleDialog(ResourceDictionary resources,string? name)
    {
        Apply(resources,name);var p=Get(name);
        Set(resources,"BackgroundPrimaryBrush",p.Background);Set(resources,"BackgroundSecondaryBrush",p.Surface);
        Set(resources,"SurfacePrimaryBrush",p.Panel);Set(resources,"SurfaceElevatedBrush",p.PanelStrong);
        Set(resources,"TextPrimaryBrush",p.Text);Set(resources,"TextSecondaryBrush",p.Muted);
        Set(resources,"BorderDefaultBrush",p.Border);Set(resources,"BorderAccentBrush",p.Accent);
        Set(resources,"BrandCyanBrush",p.Accent);Set(resources,"SuccessBrush",p.Success);
        Set(resources,"WarningBrush",p.Warning);Set(resources,"ErrorBrush",p.Error);
    }

    private static ConsoleThemePalette Theme(string name,params string[] colors)
    {
        var c=colors.Select(Parse).ToArray();
        return new(name,c[0],c[1],c[2],c[3],c[4],c[5],c[6],c[7],c[8],c[9],c[10],c[11],c[12]);
    }
    private static Color Parse(string value)=>(Color)ColorConverter.ConvertFromString(value);
    private static Color WithAlpha(Color color,byte alpha)=>Color.FromArgb(alpha,color.R,color.G,color.B);
    private static void Set(ResourceDictionary resources,string key,Color color)
    {
        var brush=new SolidColorBrush(color);brush.Freeze();resources[key]=brush;
    }
}
