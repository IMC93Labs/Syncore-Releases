using Microsoft.Win32;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SynCore.App;

public partial class AddGameWizardWindow
{
    private MainViewModel? deviceViewModel;
    private LibraryGameItem? deviceItem;
    private ConfigureThisDeviceInspection? deviceInspection;
    private CancellationTokenSource? deviceInspectionCancellation;
    private bool deviceConfiguring;
    private readonly Dictionary<string,string?> deviceInitialMetadata=new(StringComparer.Ordinal);
    private string? deviceExecutablePath;
    private string? suggestedSave;
    private LocalSaveInspection? suggestedSaveInspection;
    public bool DeviceConfigurationSucceeded { get; private set; }

    internal AddGameWizardWindow(MainViewModel viewModel,LibraryGameItem item,IWindowThemeService theme)
        : this(viewModel,item,theme,item.Game,new GameCandidate{SuggestedName=item.Game.Name,SourcePath=""},null,[],null,null,null,null) { }

    internal AddGameWizardWindow(MainViewModel viewModel,LibraryGameItem item,IWindowThemeService theme,Game draft,
        GameCandidate executableCandidate,string? executablePath,IEnumerable<IGameMetadataProvider> providers,AppPaths? appPaths,IGameMultimediaRefreshService? media,
        IUnifiedVisualAssetSelector? selector,ILibraryAssetService? assets)
        : this(draft,new GameInstallation{GameId=item.Game.Id,ExecutablePath=executablePath,ResolvedExecutablePath=executablePath,
                LaunchPath=executablePath,DeviceId=item.Installation?.DeviceId??Guid.Empty},
            ExistingAnalysis(draft,executableCandidate),providers,theme,appPaths,media,selector,assets)
    {
        deviceViewModel=viewModel;deviceItem=item;
        ProtectExistingMedia(item.Game.Id);
        deviceExecutablePath=executablePath;
        Title="Configurar en este equipo";WizardHeaderTitle.Text=draft.Name;
        SearchBox.Text=draft.Name;SavePathBox.Text="";
        CandidateCountText.Text="Ficha existente de Google Drive";
        CandidateList.ItemsSource=new[]{analysis};CandidateList.SelectedItem=analysis;
        ShowCandidate(analysis,null,"Ficha existente de Google Drive · busca o selecciona multimedia");
        LocalExecutableName.Text=Path.GetFileName(deviceExecutablePath)??"Ejecutable pendiente";
        CaptureDeviceMetadata();
        var portable=item.RemoteGame?.LastKnownSavePathPortable;
        var original=item.RemoteGame?.LastKnownSavePathHint??item.RemoteGame?.SaveSets.Select(value=>value.LastKnownSavePathHint).FirstOrDefault(value=>!string.IsNullOrWhiteSpace(value));
        if(PortableSavePath.IsSafe(portable))
        {
            try{suggestedSave=PortableSavePath.Expand(portable!);DeviceSavePortableText.Text=portable;}
            catch(ArgumentException){DeviceSaveSuggestionLabel.Text="Referencia anterior sin resolución portable";}
            catch(DirectoryNotFoundException){DeviceSaveSuggestionLabel.Text="Referencia anterior sin resolución portable";}
        }
        else DevicePortableRow.Visibility=Visibility.Collapsed;
        if(string.IsNullOrWhiteSpace(suggestedSave)&&!string.IsNullOrWhiteSpace(original)){suggestedSave=original;DeviceSaveSuggestionLabel.Text="Ruta absoluta original (sugerencia; verifica este equipo)";}
        if(!string.IsNullOrWhiteSpace(original)){DeviceSaveOriginalText.Text="Ruta original: "+original;DeviceHistoricalSection.Visibility=Visibility.Visible;}
        var historical=item.RemoteGame?.KnownSavePaths.Where(value=>!string.Equals(value.PortablePath,portable,StringComparison.OrdinalIgnoreCase)).OrderByDescending(value=>value.UpdatedUtc).Select(value=>value.PortablePath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()??[];
        if(historical.Length>0){DeviceHistoricalPaths.Text="Ubicaciones históricas (no seleccionadas): "+string.Join(Environment.NewLine,historical);DeviceHistoricalSection.Visibility=Visibility.Visible;}
        if(!string.IsNullOrWhiteSpace(suggestedSave)){DeviceSaveSuggestionText.Text=suggestedSave;DeviceSaveSuggestion.Visibility=Visibility.Visible;}
        SavePageExplanation.Text="Selecciona y comprueba la carpeta donde este juego guarda sus partidas en este equipo.";
        SavePathLabel.Text="Carpeta de partidas (también puedes pegar la ruta completa)";
        ImportedDestinationHint.Visibility=TargetText.Visibility=Visibility.Collapsed;
        DeviceCloudChoice.Checked+=DeviceChoiceChanged;DeviceLocalChoice.Checked+=DeviceChoiceChanged;DeviceBothChoice.Checked+=DeviceChoiceChanged;
        Update();
    }

    private static GameCandidate ExistingAnalysis(Game draft,GameCandidate executable)=>new()
    {
        SuggestedName=draft.Name,SourcePath=executable.SourcePath,ResolvedExecutablePath=executable.ResolvedExecutablePath,
        LaunchPath=executable.LaunchPath,Kind=executable.Kind,Arguments=executable.Arguments,
        WorkingDirectory=executable.WorkingDirectory,MainProcessName=executable.MainProcessName,
        IconPath=draft.IconPath??executable.IconPath,CoverPath=draft.CoverPath,BackgroundPath=draft.BackgroundPath,
        Description=draft.Description,Developer=draft.Developer,Publisher=draft.Publisher,
        DetectionSource="Ficha recuperada de Google Drive"
    };

    private async Task LoadConfirmedManualRecoverySuggestionAsync()
    {
        if(deviceViewModel is null||deviceItem is null||PortableSavePath.IsSafe(deviceItem.RemoteGame?.LastKnownSavePathPortable))return;
        try
        {
            var portable=await deviceViewModel.GetConfirmedManualRecoveryPathAsync(deviceItem.Game.Id);
            if(!PortableSavePath.IsSafe(portable)||!IsLoaded)return;
            var resolved=PortableSavePath.Expand(portable!);
            suggestedSave=resolved;DeviceSaveSuggestionLabel.Text="Última ubicación activa";
            DeviceSavePortableText.Text=portable;
            DevicePortableRow.Visibility=Visibility.Visible;
            DeviceSaveSuggestionText.Text=resolved;
            if(!string.IsNullOrWhiteSpace(deviceItem.RemoteGame?.LastKnownSavePathHint)){DeviceSaveOriginalText.Text="Referencia absoluta anterior del catálogo: "+deviceItem.RemoteGame.LastKnownSavePathHint;DeviceHistoricalSection.Visibility=Visibility.Visible;}
            DeviceSaveSuggestion.Visibility=Visibility.Visible;
            if(page==2)await CheckSuggestedSaveAsync();
        }
        catch(Exception)
        {
            // La sugerencia remota es auxiliar. La selección manual permanece disponible.
        }
    }

    private async void UseSuggestedSave_Click(object sender,RoutedEventArgs e)
    {
        if(!IsSelectedSavePath(suggestedSave))return;
        if(suggestedSaveInspection is null)await CheckSuggestedSaveAsync();
        if(suggestedSaveInspection?.State is LocalSaveInspectionState.BrokenJunction or LocalSaveInspectionState.Blocked or LocalSaveInspectionState.TooGeneral or LocalSaveInspectionState.Locked)
        {ThemedDialogWindow.Show("Ubicación pendiente de revisión",suggestedSaveInspection.Message+" Puedes recuperar la partida manualmente desde la copia de Drive sin modificar este enlace.",owner:DialogOwner);return;}
        SavePathBox.Text=suggestedSave!;
    }

    private async Task CheckSuggestedSaveAsync()
    {
        var path=suggestedSave;
        if(deviceViewModel is null||deviceItem is null||!IsSelectedSavePath(path))return;
        suggestedSaveInspection=null;UseSuggestedSaveButton.IsEnabled=false;
        DeviceSaveAvailability.Text="Comprobando si la ubicación recordada puede utilizarse…";
        try
        {
            var inspection=await deviceViewModel.InspectConfigureThisDeviceAsync(deviceItem.Game.Id,deviceExecutablePath??"",path);
            if(path!=suggestedSave||!IsLoaded)return;
            suggestedSaveInspection=inspection.Save;
            DeviceSaveAvailability.Text=inspection.Save.State switch
            {
                LocalSaveInspectionState.RecoverableBrokenJunction=>"Necesita reparar el enlace anterior; la copia de Drive está verificada.",
                LocalSaveInspectionState.BrokenJunction=>"Ubicación recordada, no utilizable: "+inspection.Save.Message,
                LocalSaveInspectionState.ManagedJunction or LocalSaveInspectionState.PreviousProfileJunction=>"Ubicación comprobada y utilizable.",
                LocalSaveInspectionState.RealSave or LocalSaveInspectionState.InitialConfigurationOnly=>"Ubicación comprobada con contenido local; se conservará antes de resolver las diferencias.",
                _=>"Ubicación recordada; "+inspection.Save.Message
            };
            UseSuggestedSaveButton.IsEnabled=inspection.Save.State is not (LocalSaveInspectionState.BrokenJunction or LocalSaveInspectionState.Blocked or LocalSaveInspectionState.TooGeneral or LocalSaveInspectionState.Locked);
        }
        catch(Exception ex){if(path==suggestedSave){DeviceSaveAvailability.Text="No se pudo comprobar la ubicación: "+ex.Message;UseSuggestedSaveButton.IsEnabled=false;}}
    }

    private static bool IsSelectedExecutable(string? path)
    {
        try{return !string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path)&&Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(path);}
        catch(ArgumentException){return false;}
    }

    private static bool IsSelectedSavePath(string? path)
    {
        try{return !string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path);}
        catch(ArgumentException){return false;}
    }

    private void UpdateDevicePage()
    {
        Update();
    }

    private static bool DeviceInspectionAllowsContinue(ConfigureThisDeviceInspection result)
    {
        var blocked=result.Save.State is LocalSaveInspectionState.Blocked or LocalSaveInspectionState.TooGeneral or LocalSaveInspectionState.Locked or LocalSaveInspectionState.BrokenJunction or LocalSaveInspectionState.PreviousProfileActive
            ||result.Save.State==LocalSaveInspectionState.ForeignJunction&&!result.CanAdopt
            ||result.Save.State==LocalSaveInspectionState.RecoverableBrokenJunction&&result.RemoteCommitId is null
            ||(result.Save.State is LocalSaveInspectionState.Missing or LocalSaveInspectionState.Empty)&&result.Recommendation!=ConfigureRecommendationKind.RemoteContinuation;
        return result.InstallationCandidates.Count==1&&!blocked;
    }

    private void ApplySelectedCandidateToExistingGame(GameCandidate selected,GameMetadata? metadata)
    {
        // Candidate selection can complete missing artwork/details, but the remote GameId and
        // already populated profile remain authoritative until the user edits the ficha.
        Game.IconPath ??= metadata?.IconPath??selected.IconPath;
        Game.CoverPath ??= metadata?.CoverPath??selected.CoverPath;
        Game.BackgroundPath ??= metadata?.BackgroundPath??selected.BackgroundPath;
        Game.Description ??= metadata?.Description??selected.Description;
        Game.Developer ??= metadata?.Developer??selected.Developer;
        Game.Publisher ??= metadata?.Publisher??selected.Publisher;
        Game.ReleaseDate ??= metadata?.ReleaseDate;
        if(Game.Genres.Count==0&&metadata?.Genres.Count>0)Game.Genres=[..metadata.Genres];
        if(Game.Platforms.Count==0&&metadata?.Platforms.Count>0)Game.Platforms=[..metadata.Platforms];
        Game.MetadataProviderId ??= selected.ProviderId;
        Game.MetadataExternalId ??= selected.ExternalId;
    }

    private void DeviceChoiceChanged(object sender,RoutedEventArgs e){if(deviceViewModel is not null&&page==3)UpdateDevicePage();}

    private async Task AdvanceDeviceAsync()
    {
        if(page==0&&selectedPreview is not null&&CandidateList.SelectedItem is GameCandidate selected&&!selected.IsNone)
        {
            ApplySelectedCandidateToExistingGame(selected,selectedPreview.Metadata);
            confirmedCandidate=selected;LoadPreview();page=1;Update();NameBox.Focus();return;
        }
        if(page==1){ApplyPreview();page=2;Update();SavePathBox.Focus();await CheckSuggestedSaveAsync();return;}
        if(page==2&&IsSelectedSavePath(SavePathBox.Text)){page=3;Update();await InspectDeviceAsync();return;}
        if(page==3&&deviceInspection is not null&&NextButton.IsEnabled)await ConfigureDeviceAsync();
    }

    private async Task InspectDeviceAsync()
    {
        CancelDeviceInspection();deviceInspection=null;DeviceChoicePanel.Visibility=Visibility.Collapsed;DeviceActivePath.Text=DeviceDecisionText.Text=DeviceResultText.Text="";
        DeviceMainExplanation.Text="Comprobando las partidas de este equipo y Google Drive…";DevicePreservationExplanation.Visibility=DeviceTechnicalDetails.Visibility=Visibility.Collapsed;
        DeviceInspectionStatus.Text=DeviceMainExplanation.Text;DeviceInspectionProgress.Visibility=Visibility.Visible;UpdateDevicePage();
        await Dispatcher.Yield(DispatcherPriority.Background);
        if(page!=3)return;
        var source=new CancellationTokenSource();deviceInspectionCancellation=source;
        var executable=deviceExecutablePath??"";var save=SavePathBox.Text.Trim();
        try
        {
            var result=await deviceViewModel!.InspectConfigureThisDeviceAsync(deviceItem!.Game.Id,executable,save,source.Token);
            if(source.IsCancellationRequested||page!=3||executable!=deviceExecutablePath||save!=SavePathBox.Text.Trim())return;
            deviceInspection=result;
            DeviceInspectionProgress.Visibility=Visibility.Collapsed;
            DeviceInspectionStatus.Text=result.InstallationCandidates.Count==1?result.Save.Message:"No se pudo verificar un único ejecutable para este juego. Vuelve atrás y elige el correcto.";
            var repair=result.Save.State==LocalSaveInspectionState.RecoverableBrokenJunction&&result.InstallationCandidates.Count==1;
            DeviceMainExplanation.Text=repair
                ?"Hemos verificado la copia de Google Drive y reconocido la ubicación anterior de este juego. Podemos restaurar sus partidas y reparar la carpeta de guardado."
                :DeviceInspectionStatus.Text;
            DevicePreservationExplanation.Visibility=repair?Visibility.Visible:Visibility.Collapsed;
            DeviceTechnicalDetails.Visibility=Visibility.Visible;
            DeviceActivePath.Text=result.Save.State is LocalSaveInspectionState.Missing or LocalSaveInspectionState.Empty?"":result.Save.State==LocalSaveInspectionState.RecoverableBrokenJunction?"Enlace anterior sin datos accesibles: "+result.Save.Path:"Partida local: "+result.Save.Path;
            DeviceDecisionText.Text=result.SaveDecisionExplanation;
            if(DeviceInspectionAllowsContinue(result)&&result.RequiresConflictChoice)
            {
                DeviceCloudChoice.IsChecked=DeviceLocalChoice.IsChecked=DeviceBothChoice.IsChecked=false;
                DeviceCloudChoice.IsEnabled=DeviceBothChoice.IsEnabled=result.RemoteCommitId is not null;
                DeviceChoicePanel.Visibility=Visibility.Visible;
                if(result.Recommendation==ConfigureRecommendationKind.LocalOnly)DeviceLocalChoice.IsChecked=true;
            }
            UpdateDevicePage();
        }
        catch(OperationCanceledException) when(source.IsCancellationRequested){}
        catch(Exception ex){if(!source.IsCancellationRequested&&page==3){DeviceInspectionProgress.Visibility=Visibility.Collapsed;DeviceMainExplanation.Text="No se pudo completar la comprobación.";DeviceInspectionStatus.Text=DeviceMainExplanation.Text;DeviceResultText.Text=ex.Message;DeviceTechnicalDetails.Visibility=Visibility.Visible;UpdateDevicePage();}}
        finally{if(ReferenceEquals(deviceInspectionCancellation,source))deviceInspectionCancellation=null;source.Dispose();}
    }

    private void CancelDeviceInspection()
    {
        var source=deviceInspectionCancellation;deviceInspectionCancellation=null;
        if(source is null)return;
        try{source.Cancel();}catch(ObjectDisposedException){}
    }

    private async Task ConfigureDeviceAsync()
    {
        var inspection=deviceInspection!;
        var choice=inspection.Save.State==LocalSaveInspectionState.ForeignJunction?RemoteSaveChoice.Local:
            DeviceBothChoice.IsChecked==true?RemoteSaveChoice.KeepBoth:
            DeviceLocalChoice.IsChecked==true?RemoteSaveChoice.Local:RemoteSaveChoice.Cloud;
        var accept=inspection.Save.State==LocalSaveInspectionState.RecoverableBrokenJunction?"Confirmar restauración y reparación":inspection.CanAdopt?"Usar y proteger esta partida":"Confirmar configuración";
        var message=ConfigureThisDeviceWindow.ConfirmationMessage(inspection,choice);
        if(!ThemedDialogWindow.Show("Confirmar partida",message,true,DialogOwner,accept,"Cancelar"))return;
        deviceConfiguring=true;NextButton.IsEnabled=false;BackButton.IsEnabled=false;DeviceMainExplanation.Text="Registrando la restauración segura…";
        try
        {
            ApplyPreview();
            await deviceViewModel!.UpdateRecoveredMetadataAsync(deviceItem!.Game.Id,DeviceMetadataChanges());
            await deviceViewModel.StartConfirmedDeviceRecoveryAsync(new(Guid.NewGuid(),deviceItem.Game.Id,deviceExecutablePath!,SavePathBox.Text.Trim(),choice,true,inspection.RemoteCommitId,null,true),deviceItem.Game.Name);
            DeviceConfigurationSucceeded=true;committed=true;deviceConfiguring=false;DialogResult=true;return;
        }
        catch(Exception ex){deviceInspection=null;DeviceResultText.Text=ex.Message;DeviceMainExplanation.Text="La operación se detuvo de forma segura. Vuelve atrás para comprobar de nuevo.";DeviceTechnicalDetails.IsExpanded=true;}
        finally{deviceConfiguring=false;BackButton.IsEnabled=true;UpdateDevicePage();}
    }

    private void CaptureDeviceMetadata()
    {
        foreach(var value in CurrentDeviceMetadata())deviceInitialMetadata[value.Key]=value.Value;
    }

    private Dictionary<string,string?> DeviceMetadataChanges()=>CurrentDeviceMetadata()
        .Where(value=>!string.Equals(deviceInitialMetadata.GetValueOrDefault(value.Key),value.Value,StringComparison.Ordinal))
        .ToDictionary(value=>value.Key,value=>value.Value,StringComparer.Ordinal);

    private Dictionary<string,string?> CurrentDeviceMetadata()=>new(StringComparer.Ordinal)
    {
        [nameof(Game.Name)]=Game.Name,[nameof(Game.Developer)]=Game.Developer,[nameof(Game.Publisher)]=Game.Publisher,
        [nameof(Game.Description)]=Game.Description,[nameof(Game.ReleaseDate)]=Game.ReleaseDate?.ToString("O"),
        [nameof(Game.Genres)]=string.Join('|',Game.Genres),[nameof(Game.Platforms)]=string.Join('|',Game.Platforms),
        [nameof(Game.IconPath)]=Game.IconPath,[nameof(Game.CoverPath)]=Game.CoverPath,
        [nameof(Game.BackgroundPath)]=Game.BackgroundPath
    };

    protected override void OnClosing(CancelEventArgs e)
    {
        if(deviceConfiguring){e.Cancel=true;return;}
        base.OnClosing(e);
    }

    private static string? KnownExecutable(GameInstallation installation)=>new[]{installation.ResolvedExecutablePath,installation.ExecutablePath}.FirstOrDefault(path=>!string.IsNullOrWhiteSpace(path));

    // A shortcut or launcher can be playable even when no .exe could be identified behind it; say so instead of showing an empty line.
    internal static string ReviewLaunchText(GameInstallation installation)
    {
        if(KnownExecutable(installation) is {} executable)return $"Ejecutable: {executable}";
        var launch=new[]{installation.LaunchPath,installation.ShortcutPath,installation.LaunchUri}.FirstOrDefault(path=>!string.IsNullOrWhiteSpace(path));
        return (launch is null?"Lanzador: se localizará después":$"Lanzador: {launch}")+"\nEjecutable: no identificado (algunas funciones podrían no estar disponibles)";
    }

    internal static string ReviewNoticeFor(GameInstallation installation)=>KnownExecutable(installation) is null
        ?"Se creará una sola ficha local. No se ha iniciado ni modificado ningún archivo del juego."
        :"Se creará una sola ficha local. El ejecutable solo se ha leído para obtener sus datos y no se ha iniciado ni modificado.";
}
