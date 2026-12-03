using Microsoft.Win32;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Works inside a throwaway key; the real Windows settings are never touched.
public sealed class GameBarLinkSilencerTests:IDisposable
{
    private readonly string sandbox=@"Software\SynCoreTests\gamebar-"+Guid.NewGuid().ToString("N");
    private readonly RegistryKey user;
    private bool? installed=false;
    private readonly HashSet<string> machine=[];

    public GameBarLinkSilencerTests()=>user=Registry.CurrentUser.CreateSubKey(sandbox);

    private GameBarLinkSilencer Silencer()=>new(user,()=>installed,machine.Contains,"\"inert.exe\"");
    private object? Value(string key,string name){using var found=user.OpenSubKey(key);return found?.GetValue(name);}
    private object? Command(string protocol)=>Value($@"Software\Classes\{protocol}\shell\open\command","");

    [Fact]
    public void WithoutGameBarTheLinksAndCaptureOptionsAreSilenced()
    {
        using(var key=user.CreateSubKey(@"System\GameConfigStore"))key.SetValue("GameDVR_Enabled",1,RegistryValueKind.DWord);
        Silencer().Apply();Silencer().Apply();
        foreach(var protocol in GameBarLinkSilencer.Protocols)Assert.Equal("\"inert.exe\"",Command(protocol));
        foreach(var (key,name) in GameBarLinkSilencer.Settings)Assert.Equal(0,Value(key,name));
    }

    [Fact]
    public void InstallingGameBarAgainPutsEverythingBack()
    {
        using(var key=user.CreateSubKey(@"System\GameConfigStore"))key.SetValue("GameDVR_Enabled",1,RegistryValueKind.DWord);
        Silencer().Apply();Silencer().Apply();
        installed=true;Silencer().Apply();
        foreach(var protocol in GameBarLinkSilencer.Protocols)Assert.Null(Command(protocol));
        Assert.Equal(1,Value(@"System\GameConfigStore","GameDVR_Enabled"));
        Assert.Null(Value(@"Software\Microsoft\GameBar","UseNexusForGameBarEnabled"));
        Assert.Null(Value(GameBarLinkSilencer.StateKey,"SettingsSaved"));
    }

    [Fact]
    public void TargetsChosenByOthersAreNeverReplacedOrRemoved()
    {
        using(var key=user.CreateSubKey(@"Software\Classes\ms-gamebar\shell\open\command"))key.SetValue("","\"other.exe\"");
        machine.Add("ms-gamingoverlay");
        Silencer().Apply();
        Assert.Equal("\"other.exe\"",Command("ms-gamebar"));Assert.Null(Command("ms-gamingoverlay"));Assert.Equal("\"inert.exe\"",Command("ms-gamebarservices"));
        installed=true;Silencer().Apply();
        Assert.Equal("\"other.exe\"",Command("ms-gamebar"));
    }

    [Theory][InlineData(true)][InlineData(null)]
    public void NothingChangesWhenGameBarIsPresentOrUnknown(bool? state)
    {
        installed=state;Silencer().Apply();
        Assert.Empty(user.GetSubKeyNames());
    }

    public void Dispose(){user.Dispose();Registry.CurrentUser.DeleteSubKeyTree(sandbox,false);}
}
