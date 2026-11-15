using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class MergedDesktopLauncherPickerV056nTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v056n-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public void PublicDesktopWithLaunchersIsOpenedAndBothDesktopsRemainReachable()
    {
        var common=Directory.CreateDirectory(Path.Combine(root,"PublicDesktop")).FullName;var personal=Directory.CreateDirectory(Path.Combine(root,"PersonalDesktop")).FullName;File.WriteAllBytes(Path.Combine(common,"Project CARS 3.lnk"),[1]);File.WriteAllBytes(Path.Combine(personal,"DirectGame.exe"),[1]);
        var dialog=LauncherFileDialogFactory.CreateAddGameDialog([common,personal]);
        Assert.Equal(common,dialog.InitialDirectory);Assert.Equal([common,personal],dialog.CustomPlaces.Select(value=>value.Path).ToArray());Assert.Contains("*.exe",dialog.Filter);Assert.Contains("*.lnk",dialog.Filter);Assert.Contains("*.bat",dialog.Filter);Assert.Contains("*.cmd",dialog.Filter);
    }

    [Fact]
    public void PersonalDesktopIsUsedWhenPublicDesktopHasNoLaunchers()
    {
        var common=Directory.CreateDirectory(Path.Combine(root,"EmptyPublicDesktop")).FullName;var personal=Directory.CreateDirectory(Path.Combine(root,"PersonalDesktopWithGame")).FullName;File.WriteAllText(Path.Combine(common,"readme.txt"),"x");File.WriteAllBytes(Path.Combine(personal,"Game.exe"),[1]);
        Assert.Equal(personal,LauncherFileDialogFactory.CreateAddGameDialog([common,personal]).InitialDirectory);
    }

    [Fact]
    public void ProductionLocationsIncludePublicAndPersonalDesktop()
    {
        var locations=LauncherFileDialogFactory.DefaultDesktopLocations();Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),locations);Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),locations);Assert.Equal(LauncherFileDialogFactory.MergedDesktopShellPath,LauncherFileDialogFactory.CreateAddGameDialog().InitialDirectory);
    }

    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
