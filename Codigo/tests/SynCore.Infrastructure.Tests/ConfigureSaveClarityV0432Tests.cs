using System.Reflection;
using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConfigureSaveClarityV0432Tests
{
    private static readonly string Codigo=FindCodigo();

    [Fact]
    public void PublicConfigureUiShowsTheActivePathAndUsesPlainLanguage()
    {
        var app=Path.Combine(Codigo,"src","SynCore.App");var view=File.ReadAllText(Path.Combine(app,"ConfigureThisDeviceWindow.xaml"));var code=File.ReadAllText(Path.Combine(app,"ConfigureThisDeviceWindow.xaml.cs"));var service=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.Infrastructure","ConfigureThisDeviceService.cs"));
        Assert.Contains("ActiveSavePathText",view);Assert.Contains("result.Save.Path",code);Assert.Contains("Confirmar partida",code);Assert.Contains("Usar y proteger esta partida",code);Assert.Contains("Usar esta partida y protegerla",service);Assert.DoesNotContain("Adoptar protección",view+code+service);
    }

    [Fact]
    public void ConfirmationIdentifiesTheActiveLocalSaveWithoutPromisingAnUpload()
    {
        const string path=@"C:\Fixture\Partida";var inspection=new ConfigureThisDeviceInspection(Guid.NewGuid(),[],new(LocalSaveInspectionState.PreviousProfileJunction,path,"Verificada"),null,path,false,true,false,"Usar esta partida y protegerla","",ConfigureRecommendationKind.LocalProtectionWithRemoteCopy);var method=typeof(ConfigureThisDeviceWindow).GetMethod("ConfirmationMessage",BindingFlags.NonPublic|BindingFlags.Static)!;var message=(string)method.Invoke(null,[inspection,RemoteSaveChoice.Cloud])!;
        Assert.Contains(path,message);Assert.Contains("Seguirá siendo la partida activa",message);Assert.Contains("vinculada a SYNCORE y Google Drive",message);Assert.Contains("No se moverá, borrará ni sustituirá",message);Assert.DoesNotContain("subida",message,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FinalMessageDistinguishesVerifiedRemoteCopyFromPendingSafeSync()
    {
        var method=typeof(ConfigureThisDeviceService).GetMethod("FinalConfigurationMessage",BindingFlags.NonPublic|BindingFlags.Static)!;string Message(bool remote,bool pending)=>(string)method.Invoke(null,[remote,pending])!;var verified=Message(true,false);var changesPending=Message(true,true);var firstSync=Message(false,false);
        Assert.Contains("La copia de Google Drive está disponible.",verified);Assert.DoesNotContain("se creará",verified);Assert.Contains("cambios pendientes",changesPending);Assert.Contains("próxima sincronización segura",changesPending);Assert.Contains("se creará durante la próxima sincronización segura",firstSync);Assert.All(new[]{verified,changesPending,firstSync},value=>Assert.Contains("La partida de este PC sigue siendo la activa",value));
    }

    [Fact]
    public void ChangingAnExistingProtectedPathUsesExplicitOptionalCopyConfirmation()
    {
        var code=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","Services","SaveFolderChangeWorkflow.cs"));Assert.Contains("Vas a cambiar la carpeta protegida de este juego.",code);Assert.Contains("Crear una copia adicional del contenido protegido actual antes de cambiarlo",code);Assert.Contains("Cambiar carpeta protegida",code);Assert.Contains("ConfigureSaveProtectionAsync(item.Game.Id,path,createAdditionalCopy,distinctMigration)",code);
    }

    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){if(File.Exists(Path.Combine(current.FullName,"SynCore.sln")))return current.FullName;current=current.Parent;}throw new DirectoryNotFoundException("Codigo no encontrado");}
}
