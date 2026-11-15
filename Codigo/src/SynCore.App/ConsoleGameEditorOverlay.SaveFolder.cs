using System.Windows;
using System.Windows.Controls;

namespace SynCore.App;

public partial class ConsoleGameEditorOverlay
{
    private ConsoleFileBrowserView? saveFolderBrowser;
    private TaskCompletionSource<string?>? saveFolderCompletion;
    private Func<string,Task<string?>>? changeSaveFolder;
    private string? saveFolderConfiguration;
    private Action? pickerKeyboardClosed;
    internal bool IsSaveFolderPickerOpen=>saveFolderBrowser?.IsOpen==true;
    internal event Action<bool>? SaveFolderPickerOpenChanged;

    internal void ConfigureSaveFolder(string? path,string configurationDirectory,Func<string,Task<string?>> change)
    {
        saveFolderConfiguration=configurationDirectory;changeSaveFolder=change;
        SaveFolderValue.Text=string.IsNullOrWhiteSpace(path)?"Sin configurar":path;
        SaveFolderValue.ToolTip=path;SaveFolderButton.Visibility=Visibility.Visible;
    }

    private async void SaveFolder_Click(object sender,RoutedEventArgs e)
    {
        if(changeSaveFolder is null||saveFolderConfiguration is null||saveFolderCompletion is not null)return;
        SaveFolderButton.IsEnabled=false;
        try
        {
            var path=await SelectSaveFolderAsync(saveFolderConfiguration);
            if(path is not null)
            {
                var current=await changeSaveFolder(path);
                SaveFolderValue.Text=string.IsNullOrWhiteSpace(current)?"Sin configurar":current;SaveFolderValue.ToolTip=current;
            }
        }
        finally{SaveFolderButton.IsEnabled=true;if(IsOpen)SaveFolderButton.Focus();}
    }

    private async Task<string?> SelectSaveFolderAsync(string configurationDirectory)
    {
        if(saveFolderBrowser is null)
        {
            saveFolderBrowser=new(configurationDirectory);
            ((Grid)Content).Children.Add(saveFolderBrowser);Panel.SetZIndex(saveFolderBrowser,1);Panel.SetZIndex(KeyboardOverlay,2);
            saveFolderBrowser.SelectedPath+=path=>saveFolderCompletion?.TrySetResult(path);
            saveFolderBrowser.Cancelled+=()=>saveFolderCompletion?.TrySetResult(null);
            saveFolderBrowser.KeyboardRequested+=(title,value,commit,closed)=>{pickerKeyboardClosed=closed;OpenKeyboard(title,value,commit);};
        }
        saveFolderCompletion=new(TaskCreationOptions.RunContinuationsAsynchronously);
        try{SaveFolderPickerOpenChanged?.Invoke(true);await saveFolderBrowser.OpenAsync(selectFolder:true);return await saveFolderCompletion.Task;}
        finally{saveFolderBrowser.Close();saveFolderCompletion=null;SaveFolderPickerOpenChanged?.Invoke(false);}
    }
}
