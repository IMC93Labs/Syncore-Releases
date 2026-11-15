using System.Windows;
using System.Windows.Controls;

namespace SynCore.App;

public partial class MainWindow
{
    private readonly HashSet<Guid> cloudIssueActions=[];
    private async void ResolveCloudIssue_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not Button{DataContext:CloudGameIssueItem row} button||!row.HasAction||!cloudIssueActions.Add(row.Status.GameId))return;
        button.IsEnabled=false;
        var action=button.Tag is "Configure"?CloudIssueAction.ConfigureInstallation:row.Action;
        try
        {
            var item=ViewModel.FindCloudIssueGame(row.Status.GameId);
            if(item is null){ThemedDialogWindow.Show("Ficha no disponible","Actualiza el estado antes de continuar.",owner:this);return;}
            if(item.IsRunning||ViewModel.IsGameRecoveryInProgress(item.Game.Id)){ThemedDialogWindow.Show("Operación en curso","Espera al cierre del juego o a que termine la recuperación. La partida se conserva.",owner:this);return;}
            switch(action)
            {
                case CloudIssueAction.ConfigureInstallation:
                    if(item.RequiresImportedConfiguration)await OpenImportedConfigurationAsync(item);
                    else await OpenConfigureThisDeviceAsync(item);
                    break;
                case CloudIssueAction.ConfigureProtection:
                    if(item.CanRepairSaveHealth)await ViewModel.RepairCloudHealthAsync(item);
                    else await AssociateSaveAsync(item);
                    break;
                case CloudIssueAction.VerifyPackage:
                    var results=await ViewModel.VerifyPendingCloudPackagesAsync();
                    var result=results.FirstOrDefault(value=>value.GameId==item.Game.Id);
                    ThemedDialogWindow.Show(result?.Verified==true?"Paquete verificado":"Comprobación de partidas",result?.Message??"Estado comprobado. Consulta el resultado actualizado en esta sección.",owner:this);
                    break;
                case CloudIssueAction.ReviewMigration: await ReviewMigrationAsync(row.Status);break;
                case CloudIssueAction.ActivateMigration: await ActivateMigrationAsync(row.Status);break;
                case CloudIssueAction.CheckConnection:
                    if(!ViewModel.IsGoogleDriveConnected)ConnectGoogleDrive_Click(sender,e);
                    else {var connection=await ViewModel.TestGoogleDriveAsync();ThemedDialogWindow.Show("Conexión con Google Drive",connection.Message,owner:this);}
                    break;
                case CloudIssueAction.Repair:
                    if(!ThemedDialogWindow.Show("Revisar y reparar partidas",$"{item.Game.Name}\n\n{row.Status.Overall}\n{row.Status.StatusDetails}\n\nSe usarán las herramientas de reparación existentes. Las variantes se conservarán y, si hay avances diferentes, tendrás que elegir.",true,this,"Revisar y reparar","Cancelar",false))break;
                    if(item.CanRepairSaveHealth)await ViewModel.RepairCloudHealthAsync(item);
                    else await ReviewAndRepairCloudConflictAsync(item,this);
                    break;
            }
        }
        catch(Exception error){ThemedDialogWindow.Show("No se pudo completar",error.Message,owner:this);}
        finally
        {
            cloudIssueActions.Remove(row.Status.GameId);button.IsEnabled=true;
            ViewModel.CurrentPage="Sync";
            // Refresh without starting a second repair or retrying ambiguous operations.
            if(row.Action!=CloudIssueAction.VerifyPackage)
                try{await ViewModel.RefreshCloudIssueStatusAsync();}catch(Exception error){ViewModel.SetRepairStatus(error.Message);}
        }
    }
}
