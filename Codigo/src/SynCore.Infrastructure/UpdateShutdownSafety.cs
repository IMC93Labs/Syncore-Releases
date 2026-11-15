namespace SynCore.Infrastructure;

/// <summary>Separates unsafe local save mutations from recoverable cloud transport before an update.</summary>
public sealed record UpdateShutdownAssessment(bool SafeToInstall,bool HasRecoverableCloudWork,string Message);

public static class UpdateShutdownSafety
{
    public static UpdateShutdownAssessment Assess(bool gameRunning,bool localSaveMutation,TransferCenterSnapshot transfers)
    {
        if(gameRunning)return new(false,false,"Cierra el juego antes de actualizar.");
        if(localSaveMutation||transfers.HasCriticalForUpdaterShutdown)return new(false,false,"Espera a que finalice una operación local crítica de partidas antes de actualizar.");
        return new(true,transfers.HasRecoverableCloudWork,transfers.HasRecoverableCloudWork?"Hay una sincronización cloud recuperable.":"Es seguro actualizar.");
    }
}
