using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.App;

public partial class MainWindow
{
    private bool oldSaveImportBusy;
    private readonly HashSet<Guid> importedActivationBusy=[];
    private async Task OpenImportedConfigurationAsync(LibraryGameItem item)
    {
        if(oldSaveActivation is null)return;
        if(importedActivationBusy.Contains(item.Game.Id)){ViewModel.ReportOldSaveImportResult($"{item.Game.Name}: la configuración ya está en curso.");return;}
        var game=Clone(item.Game);var installation=item.Installation is null?new GameInstallation{GameId=game.Id,DeviceId=library.CurrentDeviceId}:Clone(item.Installation);
        var choice=ThemedDialogWindow.ShowChoice("Configurar en este equipo","Selecciona un ejecutable o acceso directo para activar las partidas en este PC. Si el juego no está instalado, puedes completar su ficha y configurarlo más adelante.","Seleccionar EXE/LNK","No está instalado todavía","Cancelar",this);
        if(choice is not (ThemedDialogWindow.Choice.Primary or ThemedDialogWindow.Choice.Secondary))return;
        GameCandidate candidate;
        if(choice==ThemedDialogWindow.Choice.Primary)
        {
            var picker=LauncherFileDialogFactory.CreateAddGameDialog();if(picker.ShowDialog(this)!=true)return;
            var launcherPath=picker.FileName;
            candidate=await ViewModel.InspectManualAsync(launcherPath);
            if(candidate.Warnings.Any(value=>value.Contains("Windows",StringComparison.OrdinalIgnoreCase)))
            {ThemedDialogWindow.Show("Destino bloqueado",string.Join("\\n",candidate.Warnings),owner:this);return;}
            var detected=ViewModel.CreateDraft(candidate);
            ApplyDetectedLauncher(game,detected.Game);
            installation=Clone(detected.Installation);installation.GameId=game.Id;installation.DeviceId=library.CurrentDeviceId;
        }
        else
        {
            installation.IsInstalled=false;installation.LaunchPath=null;installation.ResolvedExecutablePath=null;installation.ExecutablePath=null;installation.ShortcutPath=null;
            candidate=new GameCandidate{SuggestedName=game.Name,SourcePath="",LaunchPath="",Kind=LaunchTargetKind.Manual,DetectionSource="Partida importada",Confidence=CandidateConfidence.Low};
        }
        var context=new ImportedSaveActivationContext(oldSaveActivation,game.Id,QueueImportedActivationAsync);
        var wizard=new AddGameWizardWindow(game,installation,candidate,metadataProviders,windowTheme,paths,multimediaRefresh,visualSelector,assets,context){Owner=this};
        if(wizard.ShowDialog()!=true)return;
    }
    private Task QueueImportedActivationAsync(Game game,GameInstallation installation,OldSaveActivationRequest request)
    {
        if(!importedActivationBusy.Add(game.Id))return Task.CompletedTask;
        _=RunImportedActivationAsync(game,installation,request);return Task.CompletedTask;
    }
    private async Task RunImportedActivationAsync(Game game,GameInstallation installation,OldSaveActivationRequest request)
    {
        ShowImportFooter($"{game.Name} · Preparando activación segura");
        try
        {
            await ViewModel.StageImportedActivationAsync(game,installation);
            ShowImportFooter($"{game.Name} · Publicando ficha protegida");
            await ViewModel.EnsureImportedActivationCatalogAsync(game.Id);
            ShowImportFooter($"{game.Name} · Reconstruyendo y verificando partidas");
            await Task.Run(()=>oldSaveActivation!.ConfigureAsync(request));
            game.IsStorageOnly=false;game.IsInstalled=true;installation.IsInstalled=true;
            await ViewModel.SaveGameAsync(game,installation);await ViewModel.RefreshAsync();
            HideImportFooter($"{game.Name}: Partidas configuradas y protegidas. Recuperación manual pendiente en segundo plano; se reintentará al reiniciar si falla.");
        }
        catch(Exception ex)
        {
            await ViewModel.RefreshAsync();
            HideImportFooter($"{game.Name}: Configuración pendiente · {ex.Message} Reintenta desde la ficha.");
        }
        finally{importedActivationBusy.Remove(game.Id);}
    }
    private static void ApplyDetectedLauncher(Game target,Game detected)
    {
        target.Name=detected.Name;target.SortName=detected.SortName;target.ExecutablePath=detected.ExecutablePath;target.ShortcutPath=detected.ShortcutPath;
        target.LaunchUri=detected.LaunchUri;target.Arguments=detected.Arguments;target.WorkingDirectory=detected.WorkingDirectory;target.MainProcessName=detected.MainProcessName;
        target.LocalProductName=detected.LocalProductName;target.LocalFileDescription=detected.LocalFileDescription;target.LocalCompanyName=detected.LocalCompanyName;target.LocalProductVersion=detected.LocalProductVersion;
        if(!string.IsNullOrWhiteSpace(detected.IconPath))target.IconPath=detected.IconPath;
    }
    private void SettingsTopActions_SizeChanged(object sender,SizeChangedEventArgs e)
    {
        var row=e.NewSize.Width<540?1:0;
        Grid.SetRow(SettingsImportOldSavesButton,row);
        Grid.SetRow(SettingsConsoleButton,row);
        Grid.SetRow(SettingsAddGameButton,row);
    }
    private sealed record ImportAssociation(string Label,Guid? GameId)
    {
        public override string ToString()=>Label;
    }
    private sealed record ImportPreviewRow(OldSaveCandidate Candidate,CheckBox Include,TextBox Name,ComboBox Association);
    private sealed class UiImportProgress(Action<OldSaveImportProgress> report,Window window):IProgress<OldSaveImportProgress>
    {
        public void Report(OldSaveImportProgress value)
        {
            if(window.Dispatcher.CheckAccess())report(value);
            else window.Dispatcher.Invoke(()=>report(value));
        }
    }
    private static string StageName(OldSaveImportStage stage)=>stage switch
    {
        OldSaveImportStage.Preparing=>"Preparando",OldSaveImportStage.Uploading=>"Subiendo",
        OldSaveImportStage.Verifying=>"Verificando",OldSaveImportStage.Protected=>"Protegido",
        OldSaveImportStage.Error=>"Error",_=>"Pendiente"
    };
    private void ShowImportFooter(string message,int completed=0,int total=0)
    {
        FooterStatusText.Visibility=Visibility.Collapsed;
        OldSaveImportFooterProgress.Text=message;
        OldSaveImportFooterProgress.Visibility=Visibility.Visible;
        OldSaveImportFooterBar.IsIndeterminate=total<=0;
        OldSaveImportFooterBar.Maximum=Math.Max(1,total);
        OldSaveImportFooterBar.Value=completed;
        OldSaveImportFooterBar.Visibility=Visibility.Visible;
    }
    private void HideImportFooter(string? result=null)
    {
        OldSaveImportFooterProgress.Visibility=Visibility.Collapsed;
        OldSaveImportFooterBar.Visibility=Visibility.Collapsed;
        FooterStatusText.Visibility=Visibility.Visible;
        if(result is not null){ViewModel.ReportOldSaveImportResult(result);_ = ClearImportResultAsync(result);}
    }

    private async Task ClearImportResultAsync(string result)
    {
        await Task.Delay(TimeSpan.FromSeconds(8));
        if(!oldSaveImportBusy&&ViewModel.Status==result)ViewModel.ReportOldSaveImportResult("Preparado");
    }

    private async void ImportOldSaves_Click(object sender,RoutedEventArgs e)
    {
        if(oldSaveImport is null||oldSaveImportBusy)return;
        var action=ThemedDialogWindow.ShowOldSaveSource(this);
        if(action is not (ThemedDialogWindow.Choice.Primary or ThemedDialogWindow.Choice.Secondary))return;
        string? selected=null;var folderMode=OldSaveFolderMode.Auto;
        if(action==ThemedDialogWindow.Choice.Secondary)
        {
            var dialog=new Microsoft.Win32.OpenFileDialog{Title="Seleccionar archivo de partidas",Filter="Archivos ZIP o RAR (*.zip;*.rar)|*.zip;*.rar|Archivo ZIP (*.zip)|*.zip|Archivo RAR (*.rar)|*.rar",CheckFileExists=true};
            if(dialog.ShowDialog(this)==true)selected=dialog.FileName;
        }
        else
        {
            using var dialog=new System.Windows.Forms.FolderBrowserDialog{Description="Selecciona la carpeta de partidas antiguas"};
            if(dialog.ShowDialog()==System.Windows.Forms.DialogResult.OK)selected=dialog.SelectedPath;
            if(selected is not null)
            {
                var mode=ThemedDialogWindow.ShowChoice("Tipo de carpeta",
                    "¿Esta carpeta contiene las partidas de un solo juego o subcarpetas de varios juegos?",
                    "Un juego","Raíz con juegos","Cancelar",this);
                if(mode is not (ThemedDialogWindow.Choice.Primary or ThemedDialogWindow.Choice.Secondary))return;
                folderMode=mode==ThemedDialogWindow.Choice.Primary?OldSaveFolderMode.SingleGame:OldSaveFolderMode.GameRoot;
            }
        }
        if(selected is null)return;
        SettingsImportOldSavesButton.IsEnabled=false;
        ShowImportFooter("Analizando partidas seleccionadas…");
        try
        {
            var source=selected;
            var candidates=await Task.Run(()=>oldSaveImport.PreviewAsync(source,folderMode:folderMode));
            HideImportFooter();
            var choices=ShowOldSaveImportPreview(candidates);
            if(choices is not null)
            {
                oldSaveImportBusy=true;
                _=Dispatcher.BeginInvoke(new Action(()=>_ = RunOldSaveImportBatchAsync(choices)));
            }
        }
        catch(Exception ex)
        {
            HideImportFooter();
            ThemedDialogWindow.Show("Importación detenida",ex.Message+"\n\nLos originales no se han modificado.",owner:this);
        }
        finally{if(!oldSaveImportBusy)SettingsImportOldSavesButton.IsEnabled=true;}
    }

    private async void RetryOldSaveImport_Click(object sender,RoutedEventArgs e)
    {
        if(oldSaveImport is null||oldSaveImportBusy||sender is not FrameworkElement{DataContext:LibraryGameItem item}||!item.CanRetryOldSaveImport)return;
        oldSaveImportBusy=true;
        SettingsImportOldSavesButton.IsEnabled=false;
        ShowImportFooter($"{item.Game.Name} · 0/1 · Reintentando");
        try
        {
            var result=await Task.Run(()=>oldSaveImport.RetryAsync(item.Game.Id));
            await ViewModel.RefreshAsync();
            HideImportFooter($"{item.Game.Name}: {result.Status}");
        }
        catch(Exception ex)
        {
            await ViewModel.RefreshAsync();
            HideImportFooter($"{item.Game.Name}: reintento pendiente · {ex.Message}");
        }
        finally{oldSaveImportBusy=false;SettingsImportOldSavesButton.IsEnabled=true;}
    }

    private async Task RunOldSaveImportBatchAsync(IReadOnlyList<OldSaveImportChoice> choices)
    {
        var completed=0;var protectedCount=0;var pendingCount=0;var errors=0;
        ShowImportFooter($"Importando partidas · 0/{choices.Count} · Pendiente",0,choices.Count);
        try
        {
            foreach(var choice in choices)
            {
                var candidate=choice.Candidate with{Name=choice.ConfirmedName.Trim()};
                var report=new UiImportProgress(value=>ShowImportFooter($"{candidate.Name} · {completed}/{choices.Count} · {StageName(value.Stage)}",completed,choices.Count),this);
                try
                {
                    var result=await Task.Run(()=>oldSaveImport!.ImportAsync(candidate,choice.GameId,
                        createSeparateGame:choice.GameId is null,progress:report));
                    if(result.Status==OldSaveImportService.ProtectedRoutePending)protectedCount++;
                    else if(result.Status==OldSaveImportService.LocalPending)pendingCount++;
                    else errors++;
                }
                catch(Exception ex)
                {
                    errors++;
                    ShowImportFooter($"{candidate.Name} · {completed}/{choices.Count} · Error: {ex.Message}",completed,choices.Count);
                }
                completed++;
                ShowImportFooter($"{candidate.Name} · {completed}/{choices.Count} · Actualizando biblioteca",completed,choices.Count);
                await ViewModel.RefreshAsync();
            }
        }
        finally
        {
            oldSaveImportBusy=false;
            SettingsImportOldSavesButton.IsEnabled=true;
            HideImportFooter($"Importación finalizada: {protectedCount} protegidos, {pendingCount} pendientes, {errors} con error. Reintenta los pendientes desde Biblioteca.");
        }
    }

    private OldSaveImportChoice[]? ShowOldSaveImportPreview(IReadOnlyList<OldSaveCandidate> candidates)
    {
        var window=new Window{Title="Vista previa de partidas",Owner=this,Width=850,Height=620,MinWidth=660,MinHeight=420,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.CanResize,
            ShowInTaskbar=false,Icon=Icon,FontFamily=FontFamily};
        window.SetResourceReference(BackgroundProperty,"SynCore.Brush.BorderStrong");
        WindowChrome.SetWindowChrome(window,new WindowChrome{CaptionHeight=48,ResizeBorderThickness=new Thickness(6),CornerRadius=new CornerRadius(14),GlassFrameThickness=new Thickness(0),UseAeroCaptionButtons=false});
        App.WindowTheme?.Attach(window);
        var surface=new Border{Padding=new Thickness(20),BorderThickness=new Thickness(1)};
        surface.SetResourceReference(StyleProperty,"SynCore.Card.Elevated");
        surface.SetResourceReference(Border.BorderBrushProperty,"SynCore.Brush.BorderStrong");
        var root=new DockPanel();surface.Child=root;window.Content=surface;
        var header=new Grid{Margin=new Thickness(0,0,0,10)};
        header.ColumnDefinitions.Add(new ColumnDefinition());header.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var title=new TextBlock{Text="Vista previa de partidas",FontSize=23,VerticalAlignment=VerticalAlignment.Center};
        title.SetResourceReference(StyleProperty,"SynCore.PageHeader");
        var close=new Button{Content="×",Width=40,Height=40};close.SetResourceReference(StyleProperty,"SynCore.Dialog.CloseButton");
        WindowChrome.SetIsHitTestVisibleInChrome(close,true);
        close.Click+=(_,_)=>window.Close();Grid.SetColumn(close,1);header.Children.Add(title);header.Children.Add(close);
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var explanation=new TextBlock{Text=$"{candidates.Count} juego(s) detectado(s). Revisa nombres y asociaciones antes de importar.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};
        explanation.SetResourceReference(StyleProperty,"SynCore.HelperText");DockPanel.SetDock(explanation,Dock.Top);root.Children.Add(explanation);
        var actions=new Grid{Margin=new Thickness(0,12,0,0)};
        actions.ColumnDefinitions.Add(new ColumnDefinition());actions.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});actions.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var cancel=new Button{Content="Cancelar",MinWidth=130};cancel.SetResourceReference(StyleProperty,"SynCore.Button.Secondary");
        var start=new Button{Content="Importar seleccionados",MinWidth=210,Margin=new Thickness(10,0,0,0)};
        start.SetResourceReference(StyleProperty,"SynCore.Button.Primary");Grid.SetColumn(cancel,1);Grid.SetColumn(start,2);
        actions.Children.Add(cancel);actions.Children.Add(start);DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
        cancel.Click+=(_,_)=>window.Close();
        var list=new StackPanel();root.Children.Add(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=list});
        var games=ViewModel.Games.Where(x=>!x.IsRemovedFromLibrary).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        var options=new[]{new ImportAssociation("Crear ficha nueva",null)}.Concat(games.Select(x=>new ImportAssociation($"Asociar: {x.Name}",x.Id))).ToArray();
        var rows=new List<ImportPreviewRow>();
        foreach(var candidate in candidates)
        {
            var card=new Border{Padding=new Thickness(12),Margin=new Thickness(0,0,0,10)};card.SetResourceReference(StyleProperty,"SynCore.Card");
            var panel=new StackPanel();card.Child=panel;
            var include=new CheckBox{Content=candidate.Name,IsChecked=true,Margin=new Thickness(0,0,0,8)};
            include.SetResourceReference(StyleProperty,"SynCore.Toggle.CheckBox");
            var fields=new Grid();fields.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            fields.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            var name=new TextBox{Text=candidate.Name,Margin=new Thickness(0,0,12,0),ToolTip="Nombre confirmado del juego"};
            name.SetResourceReference(StyleProperty,"SynCore.Input.TextBox");
            var association=new ComboBox{ItemsSource=options,SelectedIndex=0,MinWidth=200};
            association.SetResourceReference(StyleProperty,"SynCore.Input.ComboBox");
            if(candidate.Matches.Count==1)association.SelectedItem=options.FirstOrDefault(x=>x.GameId==candidate.Matches[0].Id)??options[0];
            Grid.SetColumn(association,1);fields.Children.Add(name);fields.Children.Add(association);
            panel.Children.Add(include);panel.Children.Add(fields);list.Children.Add(card);
            rows.Add(new(candidate,include,name,association));
        }
        OldSaveImportChoice[]? selected=null;
        start.Click+=(_,_)=>
        {
            try
            {
                selected=OldSaveImportBatchValidation.Confirm(rows.Select(row=>new OldSaveImportChoice(row.Candidate,row.Name.Text,
                    ((ImportAssociation)row.Association.SelectedItem).GameId,row.Include.IsChecked==true)).ToArray(),games).ToArray();
                window.DialogResult=true;
            }
            catch(Exception ex){ThemedDialogWindow.Show("Revisar vista previa",ex.Message,owner:window);}
        };
        window.ShowDialog();
        return selected;
    }
}
