using System.IO;
using System.Windows;
using SynCore.Infrastructure;

namespace SynCore.App;

public partial class AddGameWizardWindow
{
    /// <summary>Looks up how a known game was set up before: name, store provider and store id.</summary>
    internal Func<string,string?,string?,Task<RememberedGameSetup?>>? RememberedSetupLookup{get;set;}
    private RememberedGameSetup? rememberedSetup;
    private long rememberedGeneration;
    private string? rememberedKey;

    // Only for a brand new game: "configure on this device" and imported copies already show their own suggestions.
    internal async Task RefreshRememberedSetupAsync()
    {
        var key=string.Join("|",NameBox.Text.Trim(),Game.MetadataProviderId,Game.MetadataExternalId);
        // The wizard refreshes its pages often; search again only when the chosen game changes.
        if(key==rememberedKey)return;
        rememberedKey=key;var generation=++rememberedGeneration;
        rememberedSetup=null;RememberedSetupPanel.Visibility=Visibility.Collapsed;
        if(RememberedSetupLookup is null||deviceViewModel is not null||importedActivation is not null)return;
        RememberedGameSetup? found;
        try{found=await RememberedSetupLookup(NameBox.Text.Trim(),Game.MetadataProviderId,Game.MetadataExternalId);}
        catch(Exception ex)
        {
            if(generation==rememberedGeneration)rememberedKey=null;
            // The suggestion is optional; choosing the folder by hand keeps working.
            System.Diagnostics.Debug.WriteLine($"Remembered setup unavailable: {ex.Message}");return;
        }
        if(generation!=rememberedGeneration||found is null)return;
        var executable=HasIdentifiedExecutable?null:found.ExecutablePath;
        if(found.SavePath is null&&executable is null)return;
        rememberedSetup=found;
        RememberedTitle.Text=$"Ya configuraste «{found.GameName}»";
        RememberedSaveRow.Visibility=found.SavePath is null?Visibility.Collapsed:Visibility.Visible;
        RememberedSaveText.Text=found.SavePath??"";
        RememberedSaveStatus.Text=found.SavePath is null?"":Directory.Exists(found.SavePath)
            ?"La carpeta existe en este equipo."
            :"La carpeta todavía no existe en este equipo. Compruébala antes de usarla.";
        RememberedExecutableRow.Visibility=executable is null?Visibility.Collapsed:Visibility.Visible;
        RememberedExecutableText.Text=executable??"";
        RememberedSetupPanel.Visibility=Visibility.Visible;
    }

    private bool HasIdentifiedExecutable=>!string.IsNullOrWhiteSpace(Installation.ResolvedExecutablePath??Installation.ExecutablePath);

    private void UseRememberedSave_Click(object sender,RoutedEventArgs e)
    {
        if(rememberedSetup?.SavePath is {} path)SavePathBox.Text=path;
    }

    private void UseRememberedExecutable_Click(object sender,RoutedEventArgs e)
    {
        if(rememberedSetup?.ExecutablePath is not {} path||!File.Exists(path))return;
        Installation.ResolvedExecutablePath=path;Installation.ExecutablePath=path;Installation.ExecutableExists=true;
        Installation.MainProcessName??=Path.GetFileNameWithoutExtension(path);
        Game.ExecutablePath??=path;
        RememberedExecutableRow.Visibility=Visibility.Collapsed;
        TargetText.Text+=$"\nEjecutable elegido: {Path.GetFileName(path)}";
    }
}
