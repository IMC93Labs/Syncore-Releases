using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using SynCore.Infrastructure;

namespace SynCore.App.Services;

public sealed class SteamGridDbSettingsViewModel(ISteamGridDbCredentialStore credentials,SteamGridDbApiClient api,ITheGamesDbCredentialStore theGamesDbCredentials,TheGamesDbApiClient theGamesDbApi,ScraperCredentialSyncService? remoteCredentials=null):INotifyPropertyChanged
{
    private readonly SemaphoreSlim gate=new(1,1);private string apiKey="",status="No configurado",detail="Añade una API key para habilitar candidatos visuales opcionales.",theGamesDbApiKey="",theGamesDbStatus="No configurado",theGamesDbDetail="Recomendado para fondos fullscreen.";private bool initialized,isKeyVisible,isBusy,isTheGamesDbKeyVisible,isTheGamesDbBusy;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string ApiKey{get=>apiKey;set{if(apiKey==value)return;apiKey=value??"";Changed();}}
    public string Status{get=>status;private set{status=value;Changed();}}
    public string Detail{get=>detail;private set{detail=value;Changed();}}
    public bool IsKeyVisible{get=>isKeyVisible;set{if(isKeyVisible==value)return;isKeyVisible=value;Changed();}}
    public bool IsBusy{get=>isBusy;private set{isBusy=value;Changed();}}
    public string TheGamesDbApiKey{get=>theGamesDbApiKey;set{if(theGamesDbApiKey==value)return;theGamesDbApiKey=value??"";Changed();}}
    public string TheGamesDbStatus{get=>theGamesDbStatus;private set{theGamesDbStatus=value;Changed();}}
    public string TheGamesDbDetail{get=>theGamesDbDetail;private set{theGamesDbDetail=value;Changed();}}
    public bool IsTheGamesDbKeyVisible{get=>isTheGamesDbKeyVisible;set{if(isTheGamesDbKeyVisible==value)return;isTheGamesDbKeyVisible=value;Changed();}}
    public bool IsTheGamesDbBusy{get=>isTheGamesDbBusy;private set{isTheGamesDbBusy=value;Changed();}}
    public bool SyncCredentialsWithDrive=>remoteCredentials?.HasLocalConsent==true;
    public string SyncCredentialsExplanation=>"Con tu consentimiento, las claves API se guardan en la configuración privada de SYNCORE en Google Drive. Google cifra los datos en tránsito y reposo; no es cifrado de extremo a extremo. No se sincronizan las credenciales de acceso a Google Drive.";

    public async Task SetCredentialSyncAsync(bool enabled,CancellationToken ct=default)
    {
        if(remoteCredentials is null)throw new InvalidOperationException("La sincronización de credenciales no está disponible.");
        await remoteCredentials.SetConsentAsync(enabled,ct);Changed(nameof(SyncCredentialsWithDrive));
        if(enabled)await RefreshCredentialsAsync(ct);
    }

    public async Task InitializeAsync(CancellationToken ct=default)
    {
        await RefreshCredentialsAsync(ct);
    }

    private async Task RefreshCredentialsAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var steam=await credentials.LoadAsync(ct);
            if(!initialized||string.IsNullOrWhiteSpace(ApiKey)&&!string.IsNullOrWhiteSpace(steam))
            {
                ApiKey=steam??"";Status=string.IsNullOrWhiteSpace(ApiKey)?"No configurado":"Conectado";
                Detail=string.IsNullOrWhiteSpace(ApiKey)?"Steam seguirá funcionando como proveedor base.":"SteamGridDB está disponible para altas y búsquedas multimedia explícitas.";
            }
            var games=await theGamesDbCredentials.LoadAsync(ct);
            if(!initialized||string.IsNullOrWhiteSpace(TheGamesDbApiKey)&&!string.IsNullOrWhiteSpace(games))
            {
                TheGamesDbApiKey=games??"";TheGamesDbStatus=string.IsNullOrWhiteSpace(TheGamesDbApiKey)?"No configurado":"Conectado";
                TheGamesDbDetail=string.IsNullOrWhiteSpace(TheGamesDbApiKey)?"Recomendado para fondos fullscreen.":"TheGamesDB está disponible para altas y búsquedas multimedia explícitas.";
            }
            initialized=true;
        }
        finally{gate.Release();}
    }

    public async Task ValidateAsync(CancellationToken ct=default)
    {
        if(string.IsNullOrWhiteSpace(ApiKey)){Status="No configurado";Detail="Introduce una API key antes de validar.";return;}
        IsBusy=true;try
        {
            var result=await api.ValidateAsync(ApiKey,ct);
            if(result.State==SteamGridDbValidationState.Connected){await credentials.SaveAsync(ApiKey,ct);Status="Conectado";Detail=result.Message;if(remoteCredentials?.HasLocalConsent==true)try{await remoteCredentials.PublishAsync(ct);}catch(InvalidOperationException ex){Detail="Clave local guardada. "+ex.Message;}catch{Detail="Clave local guardada; sincronización con Drive pendiente.";}}
            else if(result.State==SteamGridDbValidationState.InvalidKey){Status="Clave no válida";Detail=result.Message;}
            else Detail=result.Message;
        }
        finally{IsBusy=false;}
    }

    public async Task RemoveAsync(CancellationToken ct=default){IsBusy=true;try{if(remoteCredentials?.HasLocalConsent==true)await remoteCredentials.RemoveRemoteAsync(true,ct);await credentials.DeleteAsync(ct);ApiKey="";IsKeyVisible=false;Status="No configurado";Detail="Steam seguirá funcionando como proveedor base.";}finally{IsBusy=false;}}
    public static void OpenApiKeyPage()=>Process.Start(new ProcessStartInfo("https://www.steamgriddb.com/profile/preferences/api"){UseShellExecute=true});
    public async Task ValidateTheGamesDbAsync(CancellationToken ct=default)
    {
        if(string.IsNullOrWhiteSpace(TheGamesDbApiKey)){TheGamesDbStatus="No configurado";TheGamesDbDetail="Introduce una API key antes de validar.";return;}
        IsTheGamesDbBusy=true;try{var result=await theGamesDbApi.ValidateAsync(TheGamesDbApiKey,ct);if(result.State==TheGamesDbValidationState.Connected){await theGamesDbCredentials.SaveAsync(TheGamesDbApiKey,ct);TheGamesDbStatus="Conectado";TheGamesDbDetail=result.Message;if(remoteCredentials?.HasLocalConsent==true)try{await remoteCredentials.PublishAsync(ct);}catch(InvalidOperationException ex){TheGamesDbDetail="Clave local guardada. "+ex.Message;}catch{TheGamesDbDetail="Clave local guardada; sincronización con Drive pendiente.";}}else if(result.State==TheGamesDbValidationState.InvalidKey){TheGamesDbStatus="Clave no válida";TheGamesDbDetail=result.Message;}else TheGamesDbDetail=result.Message;}finally{IsTheGamesDbBusy=false;}
    }
    public async Task RemoveTheGamesDbAsync(CancellationToken ct=default){IsTheGamesDbBusy=true;try{if(remoteCredentials?.HasLocalConsent==true)await remoteCredentials.RemoveRemoteAsync(false,ct);await theGamesDbCredentials.DeleteAsync(ct);TheGamesDbApiKey="";IsTheGamesDbKeyVisible=false;TheGamesDbStatus="No configurado";TheGamesDbDetail="Recomendado para fondos fullscreen.";}finally{IsTheGamesDbBusy=false;}}
    public static void OpenTheGamesDbApiKeyPage()=>Process.Start(new ProcessStartInfo("https://api.thegamesdb.net/key.php"){UseShellExecute=true});
    private void Changed([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
}
