using SynCore.Core;
using SynCore.App.Services;
using SynCore.Infrastructure;
using Microsoft.Win32;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace SynCore.App;

public partial class ConfigureThisDeviceWindow : Window
{
    private readonly MainViewModel viewModel;private readonly LibraryGameItem item;private ConfigureThisDeviceInspection? inspection;private bool applyingInspection,configuring;private CancellationTokenSource? validationCts;private long validationRevision;
    internal Func<string,string,string,bool>? ConfirmationForTesting{get;set;}public bool Succeeded{get;private set;}
    public ConfigureThisDeviceWindow(MainViewModel viewModel,LibraryGameItem item,IWindowThemeService theme)
    {
        InitializeComponent();this.viewModel=viewModel;this.item=item;theme.Attach(this);FitToWorkArea();GameNameText.Text=item.Game.Name;ExecutablePathText.Text=item.RemoteGame?.LastKnownExecutablePathHint??"";SavePathText.Text="";var known=PortableSavePath.FindExisting(item.Game,item.RemoteGame?.KnownSavePaths??[]);KnownSavePathBox.ItemsSource=known;KnownSavePathLabel.Visibility=KnownSavePathBox.Visibility=known.Count>0?Visibility.Visible:Visibility.Collapsed;if(known.Count==1)KnownSavePathBox.SelectedIndex=0;
        ExecutablePathText.TextChanged+=PathTextChanged;SavePathText.TextChanged+=PathTextChanged;ExecutablePathText.LostKeyboardFocus+=PathLostFocus;SavePathText.LostKeyboardFocus+=PathLostFocus;Loaded+=async(_,_)=>await ValidateNowAsync();
    }

    private void FitToWorkArea(){var area=SystemParameters.WorkArea;MaxWidth=Math.Max(320,area.Width-24);MaxHeight=Math.Max(320,area.Height-24);MinWidth=Math.Min(MinWidth,MaxWidth);MinHeight=Math.Min(MinHeight,MaxHeight);Width=Math.Min(Width,MaxWidth);Height=Math.Min(Height,MaxHeight);}
    private async void ChooseExecutable_Click(object sender,RoutedEventArgs e){var dialog=new OpenFileDialog{Title="Selecciona el ejecutable del juego",Filter="Ejecutable (*.exe)|*.exe",CheckFileExists=true};if(dialog.ShowDialog(this)==true){ExecutablePathText.Text=dialog.FileName;await ValidateNowAsync();}}
    private async void ChooseSave_Click(object sender,RoutedEventArgs e)=>await OpenSaveFolderPickerAsync(null);
    private async void SaveShortcut_Click(object sender,RoutedEventArgs e){if(sender is Button{Tag:string token})await OpenSaveFolderPickerAsync(PortableSavePath.Expand(token));}
    private async Task OpenSaveFolderPickerAsync(string? initialDirectory){var dialog=new OpenFolderDialog{Title="Selecciona la carpeta de partida usada por el juego",Multiselect=false,InitialDirectory=initialDirectory};if(dialog.ShowDialog(this)==true){SavePathText.Text=dialog.FolderName;await ValidateNowAsync();}}
    private void KnownSavePath_Changed(object sender,SelectionChangedEventArgs e){if(KnownSavePathBox.SelectedItem is SavePathSuggestion value)SavePathText.Text=value.Path;}
    private async void Inspect_Click(object sender,RoutedEventArgs e)=>await ValidateNowAsync();
    private void PathTextChanged(object sender,TextChangedEventArgs e){if(!applyingInspection)QueueValidation();}
    private async void PathLostFocus(object sender,RoutedEventArgs e)=>await ValidateNowAsync();

    private void QueueValidation()
    {
        var (revision,cts)=BeginValidation(false);_ = ValidateAfterDelayAsync(revision,cts);
    }
    private async Task ValidateAfterDelayAsync(long revision,CancellationTokenSource cts)
    {
        try{await Task.Delay(250,cts.Token);await InspectAsync(revision,cts);}catch(OperationCanceledException){}
    }
    private Task ValidateNowAsync(){var (revision,cts)=BeginValidation(true);return InspectAsync(revision,cts);}
    private (long Revision,CancellationTokenSource Source) BeginValidation(bool immediate)
    {
        CancelPendingValidation();var source=new CancellationTokenSource();validationCts=source;var revision=++validationRevision;inspection=null;ConfigureButton.IsEnabled=false;ConfigureButton.Content="Configurar de forma segura";ChoicePanel.Visibility=Visibility.Collapsed;ActiveSavePathLabel.Visibility=Visibility.Collapsed;ActiveSavePathText.Visibility=Visibility.Collapsed;ActionExplanationText.Text="Completa y comprueba los campos para continuar.";DisabledReasonText.Text="";InstallationStatusText.Text=immediate?"Validando instalación…":"Pendiente de verificar.";InspectionText.Text=immediate?"Comprobando la partida en modo de solo lectura…":"Pendiente de comprobar.";InspectButton.IsEnabled=!immediate;return(revision,source);
    }
    private async Task InspectAsync(long revision,CancellationTokenSource source)
    {
        var executablePath=ExecutablePathText.Text;var savePath=SavePathText.Text;InspectButton.IsEnabled=false;InstallationStatusText.Text="Validando instalación…";InspectionText.Text="Comprobando la partida en modo de solo lectura…";
        try
        {
            var result=await viewModel.InspectConfigureThisDeviceAsync(item.Game.Id,executablePath,savePath,source.Token);if(source.IsCancellationRequested||revision!=validationRevision||!string.Equals(executablePath,ExecutablePathText.Text,StringComparison.Ordinal)||!string.Equals(savePath,SavePathText.Text,StringComparison.Ordinal))return;inspection=result;
            applyingInspection=true;try{if(result.InstallationCandidates.Count==1)ExecutablePathText.Text=result.InstallationCandidates[0].ExecutablePath;}finally{applyingInspection=false;}
            InstallationStatusText.Text=result.InstallationCandidates.Count==1?"Instalación verificada.":result.InstallationCandidates.Count==0?"No se ha encontrado un ejecutable verificable.":"Hay varios candidatos; elige el ejecutable correcto.";InspectionText.Text=result.Save.Message;ConfigureButton.Content=result.PrimaryAction;
            ChoicePanel.Visibility=result.RequiresConflictChoice?Visibility.Visible:Visibility.Collapsed;CloudChoice.IsChecked=result.Save.State is LocalSaveInspectionState.Missing or LocalSaveInspectionState.Empty;LocalChoice.IsEnabled=result.RequiresConflictChoice;BothChoice.IsEnabled=result.RequiresConflictChoice;ActionExplanationText.Text=result.SaveDecisionExplanation;var hasLocalPath=result.Save.State is not LocalSaveInspectionState.Missing and not LocalSaveInspectionState.Empty&&!string.IsNullOrWhiteSpace(result.Save.Path);ActiveSavePathText.Text=hasLocalPath?result.Save.Path:"";ActiveSavePathLabel.Visibility=hasLocalPath?Visibility.Visible:Visibility.Collapsed;ActiveSavePathText.Visibility=hasLocalPath?Visibility.Visible:Visibility.Collapsed;
            var blocked=result.Save.State is LocalSaveInspectionState.Blocked or LocalSaveInspectionState.TooGeneral or LocalSaveInspectionState.Locked or LocalSaveInspectionState.BrokenJunction or LocalSaveInspectionState.PreviousProfileActive||result.Save.State==LocalSaveInspectionState.ForeignJunction&&!result.CanAdopt;ConfigureButton.IsEnabled=result.InstallationCandidates.Count==1&&!blocked;DisabledReasonText.Text=ConfigureButton.IsEnabled?"":result.InstallationCandidates.Count!=1?"Falta seleccionar un ejecutable válido.":result.Save.Message;
        }
        catch(OperationCanceledException) when(source.IsCancellationRequested){}
        catch(Exception ex){if(revision==validationRevision){inspection=null;InstallationStatusText.Text="No se pudo verificar la instalación.";InspectionText.Text=ex.Message;DisabledReasonText.Text="No se puede continuar hasta resolver el diagnóstico.";ConfigureButton.IsEnabled=false;}}
        finally{if(revision==validationRevision){InspectButton.IsEnabled=true;if(ReferenceEquals(validationCts,source))validationCts=null;}source.Dispose();}
    }
    private void CancelPendingValidation(){var current=validationCts;validationCts=null;if(current is null)return;try{current.Cancel();}catch(ObjectDisposedException){}current.Dispose();}
    internal Task ValidateNowForTestingAsync()=>ValidateNowAsync();

    private async void Configure_Click(object sender,RoutedEventArgs e)
    {
        if(Succeeded||configuring||inspection is null)return;var choice=inspection.Save.State==LocalSaveInspectionState.ForeignJunction?RemoteSaveChoice.Local:BothChoice.IsChecked==true?RemoteSaveChoice.KeepBoth:LocalChoice.IsChecked==true?RemoteSaveChoice.Local:RemoteSaveChoice.Cloud;var acceptText=inspection.CanAdopt?"Usar y proteger esta partida":inspection.PrimaryAction;var confirmation=ConfirmationMessage(inspection,choice);
        if(!(ConfirmationForTesting?.Invoke("Confirmar partida",confirmation,acceptText)??ThemedDialogWindow.Show("Confirmar partida",confirmation,true,this,acceptText,"Cancelar")))return;
        configuring=true;ConfigureContentScroll.IsEnabled=false;ConfigureButton.IsEnabled=false;CancelButton.IsEnabled=false;DisabledReasonText.Text="Configurando y verificando el resultado…";
        try
        {
            var result=await viewModel.ConfigureThisDeviceAsync(new(Guid.NewGuid(),item.Game.Id,ExecutablePathText.Text,SavePathText.Text,choice,true));ResultText.Text=result.Message;
            if(result.Success){Succeeded=true;configuring=false;Close();return;}
            DisabledReasonText.Text="La operación no se completó. Revisa el mensaje y vuelve a intentarlo.";
        }
        catch(Exception ex){ResultText.Text=ex.Message;DisabledReasonText.Text="La operación falló de forma segura. Revisa el diagnóstico y vuelve a intentarlo.";}
        finally{if(!Succeeded){configuring=false;ConfigureContentScroll.IsEnabled=true;ConfigureButton.IsEnabled=true;CancelButton.IsEnabled=true;}}
    }
    internal static string ConfirmationMessage(ConfigureThisDeviceInspection value,RemoteSaveChoice choice)=>value.Save.State==LocalSaveInspectionState.RecoverableBrokenJunction
        ?$"Se restaurará Current verificado de Google Drive en:\n{value.Save.Path}\n\nEl enlace antiguo se preservará en Recovery antes de preparar la nueva protección. No contiene una partida local accesible. Las copias históricas ya conservadas no se tocarán. Si falla una comprobación, se intentará devolver el enlace a su ubicación anterior. ¿Confirmas la restauración y reparación?"
        :value.Recommendation switch
    {
        ConfigureRecommendationKind.LocalProtectionWithRemoteCopy=>$"Se usará la partida de este PC:\n{value.Save.Path}\n\nSeguirá siendo la partida activa y quedará vinculada a SYNCORE y Google Drive. No se moverá, borrará ni sustituirá ningún archivo.",
        ConfigureRecommendationKind.LocalChangesPending=>$"Se usará la partida de este PC:\n{value.Save.Path}\n\nSeguirá siendo la partida activa y quedará vinculada a Google Drive. Los cambios pendientes se sincronizarán después mediante el flujo normal; esta configuración no realizará una subida nueva ni sustituirá archivos.",
        ConfigureRecommendationKind.RemoteContinuation=>"Hay una copia verificada disponible en Google Drive. Solo se aplicará el flujo seguro elegido y no se sustituirá automáticamente ninguna partida de este PC.",
        ConfigureRecommendationKind.Divergence=>choice==RemoteSaveChoice.KeepBoth?$"No se ha podido confirmar que la partida de este PC y la de Google Drive sean la misma:\n{value.Save.Path}\n\nAl confirmar, se verificará una copia recuperable de la partida local y se restaurará Current de Drive como partida activa. Si alguna verificación falla, la configuración quedará pendiente.":choice==RemoteSaveChoice.Cloud?$"Se restaurará Current de Drive como partida activa en:\n{value.Save.Path}\n\nAntes se conservará una copia verificada de los archivos locales existentes. Confirma para iniciar la operación.":$"Se utilizará la partida de este equipo en:\n{value.Save.Path}\n\nLa versión actual de Drive quedará conservada como Previous. Confirma para iniciar la operación.",
        _=>value.SaveDecisionExplanation
    };
    protected override void OnClosing(CancelEventArgs e){if(configuring){e.Cancel=true;return;}base.OnClosing(e);}
    protected override void OnClosed(EventArgs e){CancelPendingValidation();base.OnClosed(e);}
    private void Cancel_Click(object sender,RoutedEventArgs e){if(!configuring)Close();}
}
