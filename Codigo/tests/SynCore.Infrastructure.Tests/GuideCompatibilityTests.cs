using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GuideCompatibilityTests
{
    private sealed class Platform : IGuideCompatibilityPlatform
    {
        public bool Installed=true,Fail,KeepInstalled,QueryFails,StoreFails;public int Removals,StoreOpens,Queries;
        public Task<bool> IsInstalledAsync(){Queries++;if(QueryFails)throw new InvalidOperationException("Consulta rechazada");return Task.FromResult(Installed);}
        public Task RemoveAsync(){Removals++;if(Fail)throw new InvalidOperationException("Windows rechazó la operación");if(!KeepInstalled)Installed=false;return Task.CompletedTask;}
        public void OpenStore(){if(StoreFails)throw new InvalidOperationException("Store no disponible");StoreOpens++;}
    }
    [Theory][InlineData(true,"Xbox Game Bar instalada")][InlineData(false,"Xbox Game Bar no instalada")]
    public async Task DetectsCurrentUserPackage(bool installed,string message){var service=new GuideCompatibilityService(new Platform{Installed=installed});await service.RefreshAsync();Assert.Equal(installed,service.Installed);Assert.Equal(message,service.Status);}
    [Fact]public async Task CancelDoesNotRemove(){var platform=new Platform();var service=new GuideCompatibilityService(platform);await service.UninstallAsync(false);Assert.Equal(0,platform.Removals);Assert.Equal(0,platform.Queries);}
    [Fact]public async Task AbsentDoesNotRemove(){var platform=new Platform{Installed=false};var service=new GuideCompatibilityService(platform);await service.UninstallAsync(true);Assert.Equal(0,platform.Removals);Assert.Contains("no instalada",service.Status);}
    [Fact]public async Task VerifiesRemovalAndAdvisesRestart(){var platform=new Platform();var service=new GuideCompatibilityService(platform);await service.UninstallAsync(true);Assert.False(service.Installed);Assert.Equal(2,platform.Queries);Assert.Equal(1,platform.Removals);Assert.Contains("Puede ser necesario reiniciar",service.Status);Assert.False(service.Busy);}
    [Fact]public async Task FailedRemovalIsNotSuccess(){var service=new GuideCompatibilityService(new Platform{Fail=true});await service.UninstallAsync(true);Assert.Contains("No se pudo desinstalar",service.Status);Assert.True(service.Installed);Assert.False(service.Busy);}
    [Fact]public async Task PackageStillPresentIsNotSuccess(){var service=new GuideCompatibilityService(new Platform{KeepInstalled=true});await service.UninstallAsync(true);Assert.True(service.Installed);Assert.Contains("no se ha confirmado",service.Status);Assert.DoesNotContain("Puede ser necesario reiniciar",service.Status);}
    [Fact]public void ReinstallationUsesStore(){var platform=new Platform();new GuideCompatibilityService(platform).Reinstall();Assert.Equal(1,platform.StoreOpens);Assert.Equal(0,platform.Removals);Assert.Equal("ms-windows-store://pdp/?ProductId=9NZKPSTSNW4P",WindowsGuideCompatibilityPlatform.StoreUri);Assert.Equal("Microsoft.XboxGamingOverlay",WindowsGuideCompatibilityPlatform.PackageName);}
    [Fact]public async Task QueryErrorIsNotReportedAsAbsent(){var service=new GuideCompatibilityService(new Platform{QueryFails=true});await service.RefreshAsync();Assert.Null(service.Installed);Assert.Contains("No se pudo comprobar",service.Status);}
    [Fact]public void StoreFailureIsReported(){var service=new GuideCompatibilityService(new Platform{StoreFails=true});service.Reinstall();Assert.Contains("No se pudo abrir Microsoft Store",service.Status);}
    [Fact]public async Task WindowsQueryIsReadOnlyAndReturnsRealState(){var service=new GuideCompatibilityService(new WindowsGuideCompatibilityPlatform());await service.RefreshAsync();Assert.NotNull(service.Installed);Assert.Equal(service.Installed.Value?"Xbox Game Bar instalada":"Xbox Game Bar no instalada",service.Status);}
}
