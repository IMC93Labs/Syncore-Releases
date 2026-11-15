using System.Diagnostics;
using System.Windows;
using Windows.Management.Deployment;

namespace SynCore.App.Services;

public interface IGuideCompatibilityPlatform
{
    Task<bool> IsInstalledAsync();
    Task RemoveAsync();
    void OpenStore();
}

public sealed class GuideCompatibilityService(IGuideCompatibilityPlatform platform)
{
    public const string Confirmation = "En algunas versiones de Windows, Xbox Game Bar abre Vista de tareas al mantener Guide. Esta corrección opcional puede evitarlo, pero no funciona necesariamente en todas las versiones.\n\nSe desinstalará Xbox Game Bar solo para tu usuario. Perderás sus funciones, incluida la posibilidad de grabar y capturar con Game Bar; no se borrarán grabaciones guardadas. No se elimina GameInput ni los controladores de mandos.\n\nPuede ser necesario reiniciar Windows. ¿Desinstalar Xbox Game Bar?";
    public bool? Installed { get; private set; }
    public bool Busy { get; private set; }
    public string Status { get; private set; } = "Comprobando Xbox Game Bar…";
    public async Task RefreshAsync()
    {
        if (Busy) return;
        Busy = true;
        try { Installed = await platform.IsInstalledAsync(); Status = Installed.Value ? "Xbox Game Bar instalada" : "Xbox Game Bar no instalada"; }
        catch (Exception ex) { Installed = null; Status = "No se pudo comprobar Xbox Game Bar: " + ex.Message; }
        finally { Busy = false; }
    }
    public async Task UninstallAsync(bool confirmed)
    {
        if (!confirmed || Busy) return;
        Busy = true;
        try
        {
            // Recheck after confirmation: never remove another package or another user's app.
            Installed = await platform.IsInstalledAsync();
            if (!Installed.Value) { Status = "Xbox Game Bar no instalada"; return; }
            Status = "Desinstalando Xbox Game Bar…";
            await platform.RemoveAsync();
            Installed = await platform.IsInstalledAsync();
            Status = Installed.Value ? "Xbox Game Bar sigue instalada. La desinstalación no se ha confirmado; puedes reintentarlo." : "Xbox Game Bar desinstalada. Puede ser necesario reiniciar Windows para aplicar el cambio. SYNCORE no reiniciará el equipo.";
        }
        catch (Exception ex) { Status = "No se pudo desinstalar Xbox Game Bar: " + ex.Message; }
        finally { Busy = false; }
    }
    public void Reinstall()
    {
        try { platform.OpenStore(); Status = "Microsoft Store abierta. Instala Xbox Game Bar allí; SYNCORE no la instala automáticamente."; }
        catch (Exception ex) { Status = "No se pudo abrir Microsoft Store: " + ex.Message; }
    }
}

public sealed class WindowsGuideCompatibilityPlatform : IGuideCompatibilityPlatform
{
    public const string PackageName = "Microsoft.XboxGamingOverlay";
    public const string StoreUri = "ms-windows-store://pdp/?ProductId=9NZKPSTSNW4P";
    public Task<bool> IsInstalledAsync() => Task.Run(() => new PackageManager().FindPackagesForUser(string.Empty).Any(package => package.Id.Name == PackageName));
    public async Task RemoveAsync()
    {
        var names = await Task.Run(() => new PackageManager().FindPackagesForUser(string.Empty).Where(package => package.Id.Name == PackageName).Select(package => package.Id.FullName).ToArray());
        var manager = new PackageManager();
        foreach (var name in names)
        {
            var result = await manager.RemovePackageAsync(name);
            if (result.ExtendedErrorCode is not null) throw new InvalidOperationException(result.ErrorText, result.ExtendedErrorCode);
        }
    }
    public void OpenStore() => Process.Start(new ProcessStartInfo(StoreUri) { UseShellExecute = true });
}

internal static class GuideCompatibilityDialogs
{
    internal static async Task OpenAsync(GuideCompatibilityService service, Window owner)
    {
        if(service.Busy)return;
        await service.RefreshAsync();
        if(service.Installed is null){ThemedDialogWindow.Show("Compatibilidad del botón Guide",service.Status,owner:owner);return;}
        if(service.Installed==false)
        {
            if(ThemedDialogWindow.Show("Compatibilidad del botón Guide","Xbox Game Bar no instalada. No se realizará ningún cambio. Puedes reinstalarla desde Microsoft Store.",true,owner,"Reinstalar Xbox Game Bar","Cerrar"))OpenStore(service,owner);
            return;
        }
        bool confirmed=ThemedDialogWindow.Show("Compatibilidad del botón Guide",GuideCompatibilityService.Confirmation,true,owner,"Desinstalar Xbox Game Bar","Cancelar",focusAccept:false);
        await service.UninstallAsync(confirmed);
        if(confirmed)ThemedDialogWindow.Show("Compatibilidad del botón Guide",service.Status,owner:owner);
    }
    internal static void OpenStore(GuideCompatibilityService service,Window owner){service.Reinstall();ThemedDialogWindow.Show("Xbox Game Bar",service.Status,owner:owner);}
}
