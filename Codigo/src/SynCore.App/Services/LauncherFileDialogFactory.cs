using Microsoft.Win32;
using System.IO;

namespace SynCore.App.Services;

public static class LauncherFileDialogFactory
{
    public const string LauncherFilter="Ejecutables y lanzadores (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd";
    public const string MergedDesktopShellPath="shell:Desktop";
    private static readonly HashSet<string> SupportedExtensions=new([".exe",".lnk",".bat",".cmd"],StringComparer.OrdinalIgnoreCase);

    public static OpenFileDialog CreateAddGameDialog(IReadOnlyList<string>? desktopLocations=null)
    {
        var locations=(desktopLocations??DefaultDesktopLocations()).Where(value=>!string.IsNullOrWhiteSpace(value)&&Directory.Exists(value)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();var initial=desktopLocations is null?MergedDesktopShellPath:locations.FirstOrDefault(ContainsLauncher)??locations.FirstOrDefault();var dialog=new OpenFileDialog{Title="Selecciona un juego o acceso directo",Filter=LauncherFilter,CheckFileExists=true,Multiselect=false,InitialDirectory=initial??""};foreach(var location in locations)dialog.CustomPlaces.Add(new FileDialogCustomPlace(location));return dialog;
    }

    public static IReadOnlyList<string> DefaultDesktopLocations()=>new[]{Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)};
    private static bool ContainsLauncher(string directory){try{return Directory.EnumerateFiles(directory).Any(path=>SupportedExtensions.Contains(Path.GetExtension(path)));}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){return false;}}
}
