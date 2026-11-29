using SynCore.Core;

namespace SynCore.App;

public enum CloudIssueAction { None,ConfigureInstallation,ConfigureProtection,VerifyPackage,Repair,ReviewMigration,ActivateMigration,CheckConnection }

// Presentation only: the existing cloud status and repair services remain authoritative.
public sealed record CloudGameIssueItem(GameCloudStatus Status)
{
    public bool IsUninstalled=>(Status.Overall is "Falta localizar el juego" or "Pendiente de vincular")&&Status.CanLinkInstallation&&Status.RemoteProtocol==RemoteProtocolVersion.ResilientPackageV2&&!Status.CanReviewMigration;
    // Installation is independent from sync state: a game can be fully synchronised and not installed here.
    public bool IsNotInstalledHere=>Status.CanLinkInstallation;
    public bool HasIssue=>!MainWindow.PcCloudInformational(Status);
    public bool IsHealthy=>Status.Overall=="Todo sincronizado";
    public bool IsPending=>!HasIssue&&!IsUninstalled&&!IsHealthy;
    public int SortOrder=>HasIssue?0:IsPending?1:IsUninstalled?2:3;
    public string Accent=>HasIssue?"#F36B74":IsHealthy?"#BBFA18":"#9FAEB5";
    public string Summary=>IsUninstalled?"No instalado en este equipo; no es un error de sincronización.":Status.Overall switch
    {
        "Todo sincronizado"=>IsNotInstalledHere?"Partida y copias verificadas. Juego no instalado en este equipo.":"Partida y copias verificadas.",
        "Paquete pendiente de verificación"=>"Falta comprobar el paquete; la partida local se conserva.",
        "Sincronización pendiente"=>"Hay trabajo pendiente; los reintentos se gestionan automáticamente.",
        "Sin conexión · Sincronización pendiente"=>"Sin conexión; la partida local y el trabajo pendiente se conservan.",
        "Juego en ejecución"=>"La comprobación final se realizará al cerrar el juego.",
        _=>Status.StatusDetails.Split('\n',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??Status.Overall
    };
    public CloudIssueAction Action=>IsHealthy||Status.Overall=="Juego en ejecución"?CloudIssueAction.None:
        Status.CanExecuteMigration?CloudIssueAction.ActivateMigration:
        Status.CanReviewMigration?CloudIssueAction.ReviewMigration:
        IsUninstalled?CloudIssueAction.ConfigureInstallation:
        Status.Overall switch
        {
            "Paquete pendiente de verificación"=>CloudIssueAction.VerifyPackage,
            "Sin conexión · Sincronización pendiente"=>CloudIssueAction.CheckConnection,
            "Sincronización pendiente"=>CloudIssueAction.None,
            "Protección local necesita revisión" or "Pendiente de activación"=>CloudIssueAction.ConfigureProtection,
            _=>CloudIssueAction.Repair
        };
    public bool HasAction=>Action!=CloudIssueAction.None;
    public bool CanReviewConfiguration=>Action is CloudIssueAction.VerifyPackage or CloudIssueAction.Repair or CloudIssueAction.ConfigureProtection;
    public string ActionText=>Action switch
    {
        CloudIssueAction.ConfigureInstallation=>"Configurar en este equipo",
        CloudIssueAction.ConfigureProtection=>"Reparar protección",
        CloudIssueAction.VerifyPackage=>"Verificar paquete",
        CloudIssueAction.ReviewMigration=>"Revisar migración",
        CloudIssueAction.ActivateMigration=>"Activar sistema seguro",
        CloudIssueAction.CheckConnection=>"Comprobar conexión",
        CloudIssueAction.Repair=>Status.Overall=="Conflicto de partidas"?"Elegir versión y reparar":"Revisar y reparar",
        _=>IsHealthy?"Comprobado":"En curso"
    };
}

// Issues, Uninstalled (nothing local to verify yet), Pending and Healthy partition Total. NotInstalledHere overlaps them.
public sealed record CloudIssueSummary(int Total,int Issues,int Uninstalled,int Pending,int Healthy,int NotInstalledHere)
{
    public static CloudIssueSummary From(IEnumerable<GameCloudStatus> statuses)
    {
        var rows=statuses.Select(status=>new CloudGameIssueItem(status)).ToArray();
        return new(rows.Length,rows.Count(row=>row.HasIssue),rows.Count(row=>row.IsUninstalled),rows.Count(row=>row.IsPending),rows.Count(row=>row.IsHealthy),rows.Count(row=>row.IsNotInstalledHere));
    }
    public string Text=>$"{Total} juego{S(Total)} · {Issues} incidencia{S(Issues)} · {Pending} pendiente{S(Pending)} · {Healthy} correcto{S(Healthy)}"+(Uninstalled>0?$" · {Uninstalled} por vincular":"")+$" · {NotInstalledHere} sin instalar en este equipo (no es un error)";
    private static string S(int count)=>count==1?"":"s";
}
