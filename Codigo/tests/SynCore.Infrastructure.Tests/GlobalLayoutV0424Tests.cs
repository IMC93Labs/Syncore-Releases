using System.Xml.Linq;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GlobalLayoutV0424Tests
{
    private static string Codigo{get{var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException("Codigo");}}

    [Fact] public void SidebarIdentityUsesFullEmailOrSafeWindowsFallback()
    {
        var connected=new GoogleDriveAccountStatus(GoogleDriveConnectionState.Connected,"OK",DisplayName:"Persona",EmailAddress:"persona.nombre@gmail.com");Assert.Equal("persona.nombre@gmail.com",MainViewModel.ResolveSidebarIdentity(connected,"usuario"));
        var connectedWithoutEmail=connected with{DisplayName="VECTOR",EmailAddress=null};Assert.Equal("usuario",MainViewModel.ResolveSidebarIdentity(connectedWithoutEmail,"EQUIPO\\usuario"));
        Assert.Equal("Usuario local",MainViewModel.ResolveSidebarIdentity(new(GoogleDriveConnectionState.NotConfigured,""),null));
    }

        }
