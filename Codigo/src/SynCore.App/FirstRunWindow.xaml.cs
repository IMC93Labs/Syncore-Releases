using SynCore.App.Services;
using SynCore.Core;
using System.ComponentModel;
using System.Windows;

namespace SynCore.App;

public partial class FirstRunWindow : Window
{
    private readonly IFirstRunService firstRun;private readonly IGoogleDriveAccountService drive;private readonly IRemoteLibraryService remoteLibrary;
    private RemoteLibraryDiscovery? pendingRecovery;private CancellationTokenSource? connectCancellation;private bool isBusy;private bool recoveryCompleted;private int recoveredGames;private int page;
    internal Func<string,string,string,bool>? ConfirmationForTesting{get;set;}

    public FirstRunWindow(IFirstRunService firstRun,bool demo,IWindowThemeService windowTheme,IGoogleDriveAccountService drive,IRemoteLibraryService remoteLibrary)
    {InitializeComponent();this.firstRun=firstRun;this.drive=drive;this.remoteLibrary=remoteLibrary;if(demo)Title+=" [DEMO]";windowTheme.Attach(this);}

    private async void Window_Loaded(object sender,RoutedEventArgs e)
    {var area=SystemParameters.WorkArea;MaxWidth=Math.Max(320,area.Width-24);MaxHeight=Math.Max(320,area.Height-24);MinWidth=Math.Min(MinWidth,MaxWidth);MinHeight=Math.Min(MinHeight,MaxHeight);Width=Math.Min(Width,MaxWidth);Height=Math.Min(Height,MaxHeight);var status=await drive.GetStatusAsync();if(status.State==GoogleDriveConnectionState.Connected&&status.RootState==RemoteRootState.Verified){page=1;UpdatePage();await FindLibraryAsync();}}

    private void Next_Click(object sender,RoutedEventArgs e){page=1;UpdatePage();SetIdleState();}
    private void CloseWindow_Click(object sender,RoutedEventArgs e)=>Close();
    private void Back_Click(object sender,RoutedEventArgs e){if(isBusy)return;page=0;UpdatePage();}
    private void CancelConnect_Click(object sender,RoutedEventArgs e)=>connectCancellation?.Cancel();
    private void UpdatePage(){WelcomePage.Visibility=page==0?Visibility.Visible:Visibility.Collapsed;DrivePage.Visibility=page==1?Visibility.Visible:Visibility.Collapsed;BackButton.Visibility=page==1?Visibility.Visible:Visibility.Collapsed;NextButton.Visibility=page==0?Visibility.Visible:Visibility.Collapsed;StepLabel.Text=$"Paso {page+1} de 2";}
    internal void ShowDriveForValidation(){page=1;UpdatePage();SetIdleState();}
    internal void ShowCompletedForValidation(int games){page=1;recoveredGames=games;recoveryCompleted=true;UpdatePage();ShowCompletedState();}

    private async void Connect_Click(object sender,RoutedEventArgs e)
    {
        if(isBusy)return;
        if(recoveryCompleted){await CompleteAsync("GoogleDrive");return;}
        if(pendingRecovery is not null){await RecoverLibraryAsync();return;}
        BeginBusy("Abriendo Google Drive…",true);
        connectCancellation=new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try
        {
            var status=await drive.ConnectAsync(connectCancellation.Token);
            if(status.State==GoogleDriveConnectionState.Connected&&status.RootState==RemoteRootState.Verified){Activate();Topmost=true;Topmost=false;await FindLibraryAsync();}
            else SetErrorState();
        }
        catch(OperationCanceledException){SetErrorState();}
        catch(Exception){SetErrorState();}
        finally{EndBusy();}
    }

    private async Task FindLibraryAsync()
    {
        BeginBusy("Buscando tus juegos…",true);
        try
        {
            var result=await remoteLibrary.SynchronizeAsync(connectCancellation?.Token??CancellationToken.None);
            if(result.RequiresRecoveryConfirmation&&result.Discovery is not null)
            {
                pendingRecovery=result.Discovery;DriveStatus.Text=$"Hemos encontrado {result.Discovery.ValidGames} juego recuperable.";ConnectButton.Content="Recuperar biblioteca";ConnectButton.Visibility=Visibility.Visible;ConnectButton.IsEnabled=true;ReviewButton.Visibility=Visibility.Visible;UseLocalButton.Visibility=Visibility.Visible;
            }
            else if(result.Success){recoveryCompleted=true;recoveredGames=result.Imported;ShowCompletedState();}
            else SetErrorState();
        }
        catch(OperationCanceledException){SetErrorState();}
        catch(Exception){DriveStatus.Text="No se pudo buscar tu biblioteca. Comprueba la conexión e inténtalo de nuevo.";SetErrorState(false);}
        finally{EndBusy();}
    }

    private async Task RecoverLibraryAsync()
    {
        var recovery=pendingRecovery!;BeginBusy("Recuperando tu biblioteca…",false);
        try
        {
            var result=await remoteLibrary.ConfirmRecoveryAsync(recovery.OperationId,connectCancellation?.Token??CancellationToken.None);
            if(!result.Success)throw new InvalidOperationException(result.Message);
            recoveredGames=result.Imported>0?result.Imported:recovery.ValidGames;pendingRecovery=null;recoveryCompleted=true;ShowCompletedState();
        }
        catch(OperationCanceledException){SetErrorState();}
        catch(Exception){DriveStatus.Text="No se ha podido recuperar la biblioteca. Puedes intentarlo de nuevo.";SetErrorState(false);}
        finally{EndBusy();}
    }

    private void BeginBusy(string message,bool cancellable){isBusy=true;DriveStatus.Text=message;DriveProgress.Visibility=Visibility.Visible;ConnectButton.Visibility=Visibility.Collapsed;ReviewButton.Visibility=Visibility.Collapsed;UseLocalButton.Visibility=Visibility.Collapsed;CancelConnectButton.Visibility=cancellable?Visibility.Visible:Visibility.Collapsed;BackButton.IsEnabled=false;}
    private void EndBusy(){isBusy=false;connectCancellation?.Dispose();connectCancellation=null;DriveProgress.Visibility=Visibility.Collapsed;CancelConnectButton.Visibility=Visibility.Collapsed;BackButton.IsEnabled=true;if(!recoveryCompleted&&pendingRecovery is null&&ConnectButton.Visibility!=Visibility.Visible){ConnectButton.Visibility=Visibility.Visible;ConnectButton.IsEnabled=true;}}
    private void SetIdleState(){if(isBusy||recoveryCompleted||pendingRecovery is not null)return;DriveStatus.Text="Todavía no se ha conectado ninguna cuenta.";ConnectButton.Content="Conectar con Google Drive";ConnectButton.Visibility=Visibility.Visible;ConnectButton.IsEnabled=true;ReviewButton.Visibility=Visibility.Collapsed;UseLocalButton.Visibility=Visibility.Visible;}
    private void SetErrorState(bool standardMessage=true){if(standardMessage)DriveStatus.Text="No se ha completado la conexión. Puedes intentarlo de nuevo.";ConnectButton.Content="Intentar de nuevo";ConnectButton.Visibility=Visibility.Visible;ConnectButton.IsEnabled=true;ReviewButton.Visibility=pendingRecovery is null?Visibility.Collapsed:Visibility.Visible;UseLocalButton.Visibility=Visibility.Visible;}
    private void ShowCompletedState(){DriveTitle.Text="Todo listo";DriveIntro.Visibility=Visibility.Collapsed;DriveStatus.Text=recoveredGames==1?"Se ha recuperado 1 juego.":$"Se han recuperado {recoveredGames} juegos.";DriveActions.HorizontalAlignment=HorizontalAlignment.Center;ConnectButton.Content="Ir a la biblioteca";ConnectButton.Visibility=Visibility.Visible;ConnectButton.IsEnabled=true;ReviewButton.Visibility=Visibility.Collapsed;UseLocalButton.Visibility=Visibility.Collapsed;CancelConnectButton.Visibility=Visibility.Collapsed;BackButton.Visibility=Visibility.Collapsed;FooterActions.Visibility=Visibility.Collapsed;StepLabel.Text="Configuración completada";Dispatcher.BeginInvoke(CenterCompletedWindow,System.Windows.Threading.DispatcherPriority.Loaded);}
    private void CenterCompletedWindow(){var area=Owner is{IsVisible:true} owner?new Rect(owner.Left,owner.Top,owner.ActualWidth,owner.ActualHeight):SystemParameters.WorkArea;Left=area.Left+Math.Max(0,(area.Width-ActualWidth)/2);Top=area.Top+Math.Max(0,(area.Height-ActualHeight)/2);}

    private void Review_Click(object sender,RoutedEventArgs e){if(pendingRecovery is not null)new RemoteDataReviewWindow(pendingRecovery){Owner=this}.ShowDialog();}
    private async void UseLocal_Click(object sender,RoutedEventArgs e)
    {
        if(isBusy)return;
        const string title="Usar sin Google Drive";
        const string message="Tus partidas se protegerán únicamente en este equipo. No estarán respaldadas en la nube ni podrán recuperarse automáticamente en otro PC.";
        const string action="Continuar solo en este equipo";
        var accepted=ConfirmationForTesting?.Invoke(title,message,action)??ThemedDialogWindow.Show(title,message,true,this,action,"Volver y conectar Drive");
        if(accepted)await CompleteAsync("LocalLater");
    }
    private void Window_Closing(object? sender,CancelEventArgs e)=>connectCancellation?.Cancel();
    private async Task CompleteAsync(string storage){await firstRun.SaveAsync(new FirstRunState{IsCompleted=true,CurrentStep=1,StorageOption=storage,CompletedUtc=DateTimeOffset.UtcNow,WizardVersion=3});if(Owner is MainWindow main){await main.RefreshAfterFirstRunAsync();main.ShowLibraryAndActivate();}try{DialogResult=true;}catch(InvalidOperationException){Close();}}
}
