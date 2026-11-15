using SynCore.App.Services;
using SynCore.Core;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;

namespace SynCore.App;

public partial class RemoteDataReviewWindow : Window
{
    private readonly RemoteDataReviewModel model;private CancellationTokenSource? analysisCancellation;private bool started;

    public RemoteDataReviewWindow(RemoteLibraryDiscovery discovery)
    {
        InitializeComponent();model=new RemoteDataReviewModel(discovery);DataContext=model;App.WindowTheme?.Attach(this);
    }

    public RemoteDataReviewWindow(Func<CancellationToken,Task<RemoteLibraryDiscovery>> loader,IWindowThemeService theme)
    {
        InitializeComponent();model=new RemoteDataReviewModel(loader);DataContext=model;theme.Attach(this);Loaded+=Window_Loaded;
    }

    private async void Window_Loaded(object sender,RoutedEventArgs e){if(started)return;started=true;await StartAnalysisAsync();}
    private async Task StartAnalysisAsync(){analysisCancellation?.Dispose();analysisCancellation=new CancellationTokenSource();CancelAnalysisButton.IsEnabled=true;await model.LoadAsync(analysisCancellation.Token);}
    internal Task LoadForTestingAsync()=>StartAnalysisAsync();
    private async void Retry_Click(object sender,RoutedEventArgs e)=>await StartAnalysisAsync();
    private void CancelAnalysis_Click(object sender,RoutedEventArgs e){CancelAnalysisButton.IsEnabled=false;analysisCancellation?.Cancel();}
    private void CopyId_Click(object sender,RoutedEventArgs e){if(sender is FrameworkElement{Tag:string id}&&!string.IsNullOrWhiteSpace(id))Clipboard.SetText(id);}
    protected override void OnClosed(EventArgs e){analysisCancellation?.Cancel();analysisCancellation?.Dispose();base.OnClosed(e);}
}

internal sealed class RemoteDataReviewModel:INotifyPropertyChanged
{
    private readonly Func<CancellationToken,Task<RemoteLibraryDiscovery>>? loader;private bool isLoading,hasError,hasResults;private string summary="",errorMessage="";private IReadOnlyList<RemoteDataReviewRow> items=[];
    public RemoteDataReviewModel(RemoteLibraryDiscovery discovery){Apply(discovery);}
    public RemoteDataReviewModel(Func<CancellationToken,Task<RemoteLibraryDiscovery>> loader){this.loader=loader;}
    public bool IsLoading{get=>isLoading;private set=>Set(ref isLoading,value);}
    public bool HasError{get=>hasError;private set=>Set(ref hasError,value);}
    public bool HasResults{get=>hasResults;private set=>Set(ref hasResults,value);}
    public string Summary{get=>summary;private set=>Set(ref summary,value);}
    public string ErrorMessage{get=>errorMessage;private set=>Set(ref errorMessage,value);}
    public IReadOnlyList<RemoteDataReviewRow> Items{get=>items;private set=>Set(ref items,value);}
    public event PropertyChangedEventHandler? PropertyChanged;

    public async Task LoadAsync(CancellationToken ct=default)
    {
        if(loader is null||IsLoading)return;IsLoading=true;HasError=false;HasResults=false;Summary="";Items=[];ErrorMessage="";
        try{var discovery=await loader(ct);IsLoading=false;Apply(discovery);}
        catch(OperationCanceledException)when(ct.IsCancellationRequested){IsLoading=false;ErrorMessage="El análisis se canceló sin modificar datos. Puedes intentarlo de nuevo.";HasError=true;}
        catch(Exception){IsLoading=false;ErrorMessage="No se pudo revisar Google Drive. Comprueba la conexión e inténtalo de nuevo.";HasError=true;}
        finally{IsLoading=false;}
    }

    private void Apply(RemoteLibraryDiscovery discovery)
    {
        Summary=$"{discovery.ValidGames} juego recuperable · {discovery.PossibleProbeResidues} posibles residuos de prueba · {discovery.IncompleteHistories} historial incompleto";
        Items=discovery.Items.Select(value=>new RemoteDataReviewRow(
            value.Name,
            value.Classification switch{RemoteDataClassification.ValidGame=>"Juego recuperable",RemoteDataClassification.ConfirmedProbe=>"Posible residuo de prueba",RemoteDataClassification.Incomplete=>"Datos incompletos",_=>"Desconocido"},
            value.HistoryStatus==RemoteHistoryStatus.PreviousPackageMissing?"Tu partida actual está disponible. Parte del historial anterior no está disponible.":value.Message,
            value.Classification==RemoteDataClassification.ValidGame?"Se recuperará":"No se importará",
            value.FolderId)).ToArray();
        HasError=false;HasResults=true;
    }
    private void Set<T>(ref T field,T value,[CallerMemberName]string? name=null){if(EqualityComparer<T>.Default.Equals(field,value))return;field=value;PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(name));}
}

internal sealed record RemoteDataReviewRow(string Name,string Status,string Message,string Action,string FolderId);
