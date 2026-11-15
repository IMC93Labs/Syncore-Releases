using System.Windows;
using System.Windows.Controls;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
namespace SynCore.App;
public partial class ConsoleShellWindow
{
    private ConsoleAddGameView? consoleAddGame;private bool editingNewConsoleGame;
    private System.Windows.Threading.DispatcherTimer? browserPaging;private long nextBrowserPage;
    private void InitializeConsoleAddGame(AppPaths paths,IEnumerable<IGameMetadataProvider> providers)
    {
        consoleAddGame=new(source,paths,providers,assets,visualSelector,multimediaRefresh){DataContext=viewModel};
        var root=(Grid)Content;root.Children.Add(consoleAddGame);Panel.SetZIndex(consoleAddGame,105);
        browserPaging=new(){Interval=TimeSpan.FromMilliseconds(60)};
        ConsoleEditor.SaveFolderPickerOpenChanged+=open=>{if(open)browserPaging.Start();else browserPaging.Stop();};
        browserPaging.Tick+=(_,_)=>
        {
            if(ConsoleEditor.IsSaveFolderPickerOpen&&!ConsoleEditor.IsKeyboardOpen&&IsActive&&gamepad is IConsoleFilePagingState editorState&&editorState.FileBrowserPageDirection is not 0&&Environment.TickCount64>=nextBrowserPage){nextBrowserPage=Environment.TickCount64+180;ConsoleEditor.HandleAction(editorState.FileBrowserPageDirection>0?ConsoleAction.End:ConsoleAction.Home);return;}
            if(consoleAddGame.IsOpen&&!ConsoleEditor.IsOpen&&IsActive&&gamepad is IConsoleFilePagingState state&&state.FileBrowserPageDirection is not 0&&Environment.TickCount64>=nextBrowserPage)
            {nextBrowserPage=Environment.TickCount64+180;consoleAddGame.HandleAction(state.FileBrowserPageDirection>0?ConsoleAction.End:ConsoleAction.Home);}
        };
        ShellView.AddGameRequested+=async()=>
        {
            if(source.HasActiveSession||consoleAddGame.IsOpen)return;
            viewModel.Open(ConsoleView.Library);consoleAddGame.ReducedMotion=viewModel.ReducedAnimations;browserPaging.Start();await consoleAddGame.OpenAsync();
        };
        consoleAddGame.KeyboardRequested+=(title,value,commit,closed)=>{ConsoleEditor.SetAddGameLayout(true,viewModel);ConsoleEditor.OpenTextKeyboard(title,value,commit,()=>{ConsoleEditor.SetAddGameLayout(false);closed();});};
        consoleAddGame.Closed+=()=>{browserPaging.Stop();viewModel.Open(ConsoleView.Library);ShellView.FocusCurrentView(viewModel);};
        consoleAddGame.Added+=async id=>
        {
            try{await viewModel.RefreshLibraryAsync();viewModel.SelectedItem=viewModel.CarouselItems.FirstOrDefault(x=>x.Game?.Game.Id==id);}
            catch(Exception e){ControllerRuntimeDiagnostics.Write("ConsoleAddGame","LibraryRefreshFailed; error="+e.GetType().Name);}
            finally{viewModel.Open(ConsoleView.Library);ShellView.FocusCurrentView(viewModel);}
        };
        consoleAddGame.EditRequested+=(item,save)=>
        {
            if(assets is null||visualSelector is null||multimediaRefresh is null)return;
            editingNewConsoleGame=true;ConsoleEditor.SetAddGameLayout(true,viewModel);ConsoleEditor.Open(item,paths.CurrentDeviceId,assets,visualSelector,multimediaRefresh,save);
        };
        ConsoleEditor.Closed+=(_,_)=>{if(editingNewConsoleGame){editingNewConsoleGame=false;ConsoleEditor.SetAddGameLayout(false);consoleAddGame.ReturnFromEditor();}};
    }
}
