using System.Windows;
using Microsoft.Extensions.Logging;
using SynCore.Core;

namespace SynCore.App.Services;

// Shared UI entry point: the existing protection/migration service owns all writes and rollback.
internal static class SaveFolderChangeWorkflow
{
    internal static string? CurrentPath(MainViewModel model,Guid gameId)=>CurrentPath(model.Profiles,gameId,model.CurrentDeviceId);
    internal static string? CurrentPath(IEnumerable<SaveProfile> profiles,Guid gameId,Guid deviceId)=>profiles.FirstOrDefault(profile=>profile.GameId==gameId&&profile.DeviceId==deviceId)?.NormalizedPath;
    internal static async Task ConfigureAsync(MainViewModel model,LibraryGameItem item,string path,Window owner,ILogger? logger=null)
    {
        if(model.IsSaveAssociationBusy)return;
        if(item.IsRunning||item.NeedsProtectionRecovery){ThemedDialogWindow.Show("Carpeta de partidas",item.IsRunning?"Cierra el juego antes de cambiar su carpeta de partidas.":"Revisa primero la protección pendiente de este juego desde Partidas.",owner:owner);return;}
        try
        {
            var safety=model.EvaluateSavePath(path);var portable=model.GetPortableSavePath(path);var migration=await model.HasSameGameSavePathOverlapAsync(item.Game.Id,path);var distinctMigration=migration&&await model.HasDistinctMigrationContentsAsync(item.Game.Id,path);
            if(migration&&safety.Level==PathSafetyLevel.Suspicious&&safety.Reasons.All(value=>value.Contains("enlace o punto de reanálisis",StringComparison.OrdinalIgnoreCase)))safety=new(PathSafetyLevel.Allowed,safety.NormalizedPath,[]);
            var reason=safety.Reasons.Count==0?"Ruta específica sin indicadores críticos.":string.Join(" ",safety.Reasons);
            var action=migration?"Acción real: migración segura. Se verificarán hashes, se activará y verificará la nueva protección antes de retirar la anterior y se restaurará la ubicación antigua solo si su estado previo es verificable.":"Acción real: snapshot → staging → caché local → backup del origen → junction NTFS → verificación.";
            var summary=$"Juego: {item.Game.Name}\nRuta: {safety.NormalizedPath??path}\nPlantilla portable: {portable}\nClasificación: {safety.Level}\nMotivo: {reason}\nJunctions: habilitados\nSnapshots: habilitados\n\n{action}\n\nPara máxima protección de tus partidas, inicia el juego desde SYNCORE o desde un acceso directo protegido creado por SYNCORE.";
            if(safety.Level==PathSafetyLevel.Blocked){ThemedDialogWindow.Show("Ruta bloqueada",summary,owner:owner,acceptText:"Cerrar");return;}
            var createAdditionalCopy=false;var confirmed=safety.Level==PathSafetyLevel.Suspicious
                ?ThemedDialogWindow.Show("Ruta sospechosa",summary,true,owner,"Proteger de todos modos","Cancelar",false)
                :migration?false:ThemedDialogWindow.Show("Proteger carpeta de partidas",summary,true,owner,"Proteger carpeta","Cancelar");
            if(distinctMigration){var change=ThemedDialogWindow.ShowPathMigrationChoice(owner);confirmed=change.Confirmed;createAdditionalCopy=change.OptionSelected;}
            else if(migration){var change=ThemedDialogWindow.ShowWithOption("Cambiar carpeta protegida","Vas a cambiar la carpeta protegida de este juego.\n\nLa nueva carpeta se verificará antes de retirar la protección anterior. El rollback técnico seguirá disponible aunque no crees una copia adicional.","Crear una copia adicional del contenido protegido actual antes de cambiarlo",owner,"Cambiar carpeta protegida","Cancelar");confirmed=change.Confirmed;createAdditionalCopy=change.OptionSelected;}
            if(!confirmed)return;
            var result=await model.ConfigureSaveProtectionAsync(item.Game.Id,path,createAdditionalCopy,distinctMigration);
            ThemedDialogWindow.Show(result.Success?(result.IsMigration?"Protección migrada":"Protección activada"):(migration?"Migración detenida":"No se pudo proteger"),result.Message,owner:owner,acceptText:"Cerrar");
        }
        catch(Exception ex)
        {
            logger?.LogError(ex,"Error controlado durante la asociación de un perfil de partidas para {GameId}.",item.Game.Id);ThemedDialogWindow.Show("No se pudo asociar la carpeta","La ruta no pudo procesarse de forma segura. No se guardó ningún perfil y la aplicación puede continuar.",owner:owner,acceptText:"Cerrar");
        }
    }
}
