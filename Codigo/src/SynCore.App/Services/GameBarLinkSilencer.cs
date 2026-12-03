using System.IO;
using Microsoft.Win32;

namespace SynCore.App.Services;

/// <summary>
/// When Game Bar has been uninstalled, pressing the Xbox button makes Windows ask which application opens its
/// links. This gives those links a target that does nothing and turns the capture options off, only for the
/// current user. Everything it changes is remembered and put back if Game Bar is installed again.
/// </summary>
internal sealed class GameBarLinkSilencer(RegistryKey user,Func<bool?> gameBarInstalled,Func<string,bool> handledByTheMachine,string inertCommand)
{
    internal static readonly string[] Protocols=["ms-gamebar","ms-gamebarservices","ms-gamingoverlay"];
    internal static readonly (string Key,string Name)[] Settings=
    [
        (@"System\GameConfigStore","GameDVR_Enabled"),
        (@"Software\Microsoft\Windows\CurrentVersion\GameDVR","AppCaptureEnabled"),
        (@"Software\Microsoft\GameBar","UseNexusForGameBarEnabled")
    ];
    internal const string StateKey=@"Software\SYNCORE\GameBarSilencer";
    private const string Marker="SynCoreSilencer";
    private const int Absent=-1;

    internal static GameBarLinkSilencer ForCurrentUser()=>new(Registry.CurrentUser,DetectGameBar,
        protocol=>{using var key=Registry.LocalMachine.OpenSubKey(@"Software\Classes\"+protocol);return key is not null;},
        "\""+Path.Combine(Environment.SystemDirectory,"systray.exe")+"\"");

    // Null means it could not be checked; nothing is changed then.
    private static bool? DetectGameBar()
    {
        try{return new Windows.Management.Deployment.PackageManager().FindPackagesForUser(string.Empty,"Microsoft.XboxGamingOverlay_8wekyb3d8bbwe").Any();}
        catch(Exception ex) when(ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException){return null;}
    }

    internal void Apply()
    {
        switch(gameBarInstalled())
        {
            case true:Restore();return;
            case null:return;
        }
        foreach(var protocol in Protocols)Silence(protocol);
        using var state=user.CreateSubKey(StateKey);
        var firstTime=state.GetValue("SettingsSaved") is null;
        foreach(var (path,name) in Settings)
        {
            using var key=user.CreateSubKey(path);
            if(firstTime)state.SetValue(name,key.GetValue(name) is int previous?previous:Absent,RegistryValueKind.DWord);
            if(key.GetValue(name) is not 0)key.SetValue(name,0,RegistryValueKind.DWord);
        }
        state.SetValue("SettingsSaved",1,RegistryValueKind.DWord);
    }

    private void Silence(string protocol)
    {
        var path=@"Software\Classes\"+protocol;
        // A target chosen by someone else is left alone.
        using(var existing=user.OpenSubKey(path))if(existing is not null&&existing.GetValue(Marker) is null)return;
        if(handledByTheMachine(protocol))return;
        using var link=user.CreateSubKey(path);
        link.SetValue(Marker,1,RegistryValueKind.DWord);link.SetValue("","URL:"+protocol);link.SetValue("URL Protocol","");link.SetValue("NoOpenWith","");
        using var command=link.CreateSubKey(@"shell\open\command");command.SetValue("",inertCommand);
    }

    private void Restore()
    {
        foreach(var protocol in Protocols)
        {
            var path=@"Software\Classes\"+protocol;bool ours;
            using(var key=user.OpenSubKey(path))ours=key?.GetValue(Marker) is not null;
            if(ours)user.DeleteSubKeyTree(path,false);
        }
        using(var state=user.OpenSubKey(StateKey))
        {
            if(state?.GetValue("SettingsSaved") is null)return;
            foreach(var (path,name) in Settings)
            {
                if(state.GetValue(name) is not int previous)continue;
                using var key=user.CreateSubKey(path);
                if(previous==Absent)key.DeleteValue(name,false);else key.SetValue(name,previous,RegistryValueKind.DWord);
            }
        }
        user.DeleteSubKeyTree(StateKey,false);
    }
}
