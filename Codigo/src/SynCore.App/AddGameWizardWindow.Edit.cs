using Microsoft.Win32;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using System.Windows;
using System.Windows.Controls;

namespace SynCore.App;

// Editing a card uses the screens of "Añadir un juego", with direct access to each section.
public partial class AddGameWizardWindow
{
    private GameEditorModel? editModel;
    private MediaEditSnapshot? mediaSnapshot;
    private ILaunchTargetResolver? editLaunchTargets;
    private Func<Task<string?>>? editChangeSaveFolder;
    private string? editShortDescription;
    private bool editSearched;
    private string editLaunchState="";

    /// <summary>False when only the card changed: the game does not need to be installed to save it.</summary>
    internal bool LaunchChanged=>editModel is not null&&LaunchState()!=editLaunchState;

    private string LaunchState()=>string.Join("\u001f",Installation.IsInstalled,Installation.ForceAntiUac,Installation.LaunchPath,Installation.ResolvedExecutablePath,
        Game.LaunchUri,Game.Arguments,Game.WorkingDirectory,Game.MainProcessName,editModel!.KnownExecutablesText);

    /// <summary>Asks before a search result replaces the data the player has not customised.</summary>
    internal Func<GameCandidate,bool>? ConfirmUseResult{get;set;}

    /// <summary>Opens an existing card. <paramref name="game"/> and <paramref name="installation"/> must be copies.</summary>
    internal static AddGameWizardWindow ForEditing(Game game,GameInstallation installation,IEnumerable<IGameMetadataProvider> providers,
        IWindowThemeService theme,AppPaths paths,IGameMultimediaRefreshService? multimediaRefresh,IUnifiedVisualAssetSelector? visualSelector,
        ILibraryAssetService? assets,ILaunchTargetResolver? launchTargets=null)
    {
        // Taken before anything can write: if the copy fails, the card is not opened.
        var snapshot=MediaEditSnapshot.Capture(game.Id,paths);
        var executable=installation.ResolvedExecutablePath??installation.ExecutablePath??game.ExecutablePath;
        var analysis=new GameCandidate
        {
            SuggestedName=game.Name,SourcePath=installation.LaunchPath??executable??"",ResolvedExecutablePath=executable,
            LaunchPath=installation.LaunchPath,IconPath=game.IconPath,CoverPath=game.CoverPath,BackgroundPath=game.BackgroundPath,
            Description=game.Description,Developer=game.Developer,Publisher=game.Publisher,DetectionSource="Ficha de la biblioteca"
        };
        var window=new AddGameWizardWindow(game,installation,analysis,providers,theme,paths,multimediaRefresh,visualSelector,assets);
        window.BeginEdit(snapshot,launchTargets);
        return window;
    }

    private void BeginEdit(MediaEditSnapshot snapshot,ILaunchTargetResolver? launchTargets)
    {
        mediaSnapshot=snapshot;editLaunchTargets=launchTargets;
        editModel=new GameEditorModel(Game,Installation);editShortDescription=Game.ShortDescription;
        EditOptionsPage.DataContext=editModel;editLaunchState=LaunchState();
        EditLogoPanel.Visibility=Visibility.Visible;WizardMultimediaButton.Content="Cambiar imágenes";
        WizardMultimediaButton.SetResourceReference(StyleProperty,"SynCore.Button.Primary");
        Title="Editar juego";WizardHeaderTitle.Text="Editar juego";StepText.Text="Pulsa una imagen para ponerla o cambiarla. Nada se guarda hasta pulsar «Guardar».";
        SummaryHeaderTitle.Text=Game.Name;
        SearchBox.Text=Game.Name;CandidateList.ItemsSource=null;CandidateCountText.Text="Pulsa «Buscar» para ver resultados";
        LoadPreview();page=1;Update();
    }

    internal void ConfigureEditSaveFolder(string? path,Func<Task<string?>> change)
    {
        ShowSaveFolder(path);editChangeSaveFolder=change;EditSaveFolderButton.IsEnabled=true;
    }

    private void ShowSaveFolder(string? path)=>EditSaveFolderText.Text=string.IsNullOrWhiteSpace(path)?"Sin configurar":path;

    private async void EditSaveFolder_Click(object sender,RoutedEventArgs e)
    {
        if(editChangeSaveFolder is null)return;
        EditSaveFolderButton.IsEnabled=false;
        try{ShowSaveFolder(await editChangeSaveFolder());}
        finally{EditSaveFolderButton.IsEnabled=true;}
    }

    private async void EditTab_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not Button{Tag:string value}||!int.TryParse(value,out var target))return;
        await ShowEditSectionAsync(target);
    }

    internal async Task ShowEditSectionAsync(int target)
    {
        if(editModel is null||target==page)return;
        if(page==1)ApplyPreview();
        page=target;
        if(page==1)LoadPreview();
        Update();
        // The first visit to the search shows results for the current name; none is applied.
        if(page==0&&!editSearched){editSearched=true;await SearchCandidatesAsync(SearchBox.Text,false);}
    }

    private void UpdateEditPage()
    {
        EditTabs.Visibility=SaveEditButton.Visibility=Visibility.Visible;
        CandidatePage.Visibility=page==0?Visibility.Visible:Visibility.Collapsed;
        PreviewPage.Visibility=page==1?Visibility.Visible:Visibility.Collapsed;
        EditOptionsPage.Visibility=page==2?Visibility.Visible:Visibility.Collapsed;
        SavePage.Visibility=ReviewPage.Visibility=BackButton.Visibility=Visibility.Collapsed;
        SummaryHeaderTitle.Visibility=Visibility.Collapsed;
        LocalReferencePanel.Visibility=Visibility.Collapsed;
        NextButton.Visibility=page==0?Visibility.Visible:Visibility.Collapsed;
        NextButton.Content="Usar este resultado";
        NextButton.IsEnabled=page==0&&SelectedResult() is not null;
        foreach(var (tab,index) in new[]{(EditSearchTab,0),(EditCardTab,1),(EditOptionsTab,2)})
            tab.SetResourceReference(Control.BorderBrushProperty,index==page?"SynCore.Brush.Accent":"SynCore.Brush.Border");
        foreach(var (tab,index) in new[]{(EditSearchTab,0),(EditCardTab,1),(EditOptionsTab,2)})
            tab.BorderThickness=new Thickness(index==page?3:1);
    }

    // Only a loaded store result can be applied to an existing card.
    private GameCandidate? SelectedResult()=>CandidateList.SelectedItem is GameCandidate{IsRemoteCandidate:true} candidate
        &&selectedPreview is not null&&ReferenceEquals(selectedPreview.Candidate,candidate)?candidate:null;

    internal async Task UseSearchResultAsync()
    {
        if(editModel is null||SelectedResult() is not {} selected)return;
        var confirmed=ConfirmUseResult?.Invoke(selected)??ThemedDialogWindow.Show("Usar este resultado",
            $"Se actualizarán con «{selected.SuggestedName}» los datos e imágenes que no hayas personalizado. El nombre de la ficha no cambia.",
            true,DialogOwner,"Usar","Cancelar");
        if(!confirmed)return;
        var metadata=selectedPreview!.Metadata;var name=Game.Name;var sortName=Game.SortName;
        confirmedCandidate=selected;
        ApplyCandidateBasics(selected);
        if(metadata is not null)GameMetadataMerger.ApplyWithoutVisualAssets(Game,metadata);
        Game.Name=name;Game.SortName=sortName;
        NextButton.IsEnabled=false;CandidatePreviewStatus.Text="Actualizando imágenes…";
        try{await RefreshMultimediaAsync(metadata);}
        catch(Exception ex) when(ex is not OperationCanceledException)
        {
            ThemedDialogWindow.Show("Imágenes pendientes","Se han aplicado los datos, pero no se pudieron actualizar las imágenes: "+ex.Message,owner:DialogOwner);
        }
        LoadPreview();page=1;Update();
    }

    private async void SaveEdit_Click(object sender,RoutedEventArgs e)
    {
        var validation=PrepareEditedCard();
        if(!validation.Success){ThemedDialogWindow.Show(validation.Title,validation.Message,owner:DialogOwner);return;}
        committed=true;CancelPending();
        if(IntegratedCompleted is not null){IntegratedCompleted(true);return;}
        DialogResult=true;
        await Task.CompletedTask;
    }

    /// <summary>Moves what is on screen into the card being saved.</summary>
    internal GameEditorValidationResult PrepareEditedCard()
    {
        if(editModel is null)throw new InvalidOperationException("La ficha no se está editando.");
        if(page==1)ApplyPreview();
        if(string.IsNullOrWhiteSpace(Game.Name))return new(false,"Nombre obligatorio","Introduce un nombre para el juego.");
        if(LaunchChanged&&GameEditorWorkflow.ValidateProcess(Game) is {Success:false} invalid)return invalid;
        static List<string> Values(string text)=>text.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var alternatives=Values(editModel.AlternativeNamesText);
        if(!alternatives.SequenceEqual(Game.AlternativeNames)){Game.AlternativeNames=alternatives;Game.UserEditedMetadataFields.Add(nameof(Game.AlternativeNames));}
        if(!string.Equals(editShortDescription??"",Game.ShortDescription??"",StringComparison.Ordinal))Game.UserEditedMetadataFields.Add(nameof(Game.ShortDescription));
        Game.Categories=Values(editModel.CategoriesText);
        if(LaunchChanged)
        {
            var executables=Values(editModel.KnownExecutablesText).Select(value=>System.IO.Path.GetFileNameWithoutExtension(value)!)
                .Where(value=>!string.IsNullOrWhiteSpace(value)&&value.IndexOfAny(['\\','/','*','?'])<0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Game.KnownExecutables=executables;Installation.KnownExecutables=executables.ToList();
            GameEditorWorkflow.NormalizeLaunch(Game,Installation);
        }
        return GameEditorValidationResult.Valid;
    }

    private async void EditBrowseLauncher_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Filter="Ejecutables y lanzadores (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd",CheckFileExists=true};
        if(editModel is null||dialog.ShowDialog(DialogOwner)!=true)return;
        await GameEditorWorkflow.ApplyLauncherAsync(Game,Installation,dialog.FileName,editLaunchTargets);editModel.Refresh();
    }

    private void EditBrowseExecutable_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Filter="Ejecutables (*.exe)|*.exe",CheckFileExists=true};
        if(editModel is null||dialog.ShowDialog(DialogOwner)!=true)return;
        GameEditorWorkflow.ApplyResolvedExecutable(Game,Installation,dialog.FileName);editModel.Refresh();
    }

    // An existing card keeps its images; only a brand new draft may be deleted.
    private void ProtectExistingMedia(Guid gameId)
    {
        if(paths is not null)mediaSnapshot=MediaEditSnapshot.Capture(gameId,paths);
    }

    private void FinishDraftMultimedia()
    {
        if(mediaSnapshot is null){if(!committed)draftMultimedia?.Cleanup();return;}
        if(committed){mediaSnapshot.Dispose();return;}
        if(!mediaSnapshot.Restore())diagnostics?.Write("MediaRestoreIncomplete");
    }
}
