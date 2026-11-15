using System.Collections.Concurrent;
using SynCore.Core;

namespace SynCore.Infrastructure;

internal static class GoogleDriveUnifiedLayout
{
    internal const string FolderMime="application/vnd.google-apps.folder";
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> FolderLocks=[];

    internal static string SafeGameFolderName(string? name,Guid gameId)
    {
        var source=string.IsNullOrWhiteSpace(name)?"Juego":name.Trim();
        var invalid=Path.GetInvalidFileNameChars().Concat(['/','\\']).ToHashSet();
        var clean=new string(source.Select(character=>char.IsControl(character)||invalid.Contains(character)?'-':character).ToArray());
        while(clean.Contains("  ",StringComparison.Ordinal))clean=clean.Replace("  "," ",StringComparison.Ordinal);
        clean=clean.Trim(' ','.','-');if(clean.Length==0)clean="Juego";
        const int maximumTitleLength=88;if(clean.Length>maximumTitleLength)clean=clean[..maximumTitleLength].TrimEnd(' ','.','-');
        return $"{clean} - {gameId:N}"[..(clean.Length+11)];
    }

    internal static async Task<GlobalFolders> GetGlobalsAsync(IGoogleDriveApi api,string rootId,bool create,CancellationToken ct)
    {
        var games=await GetOrCreateCanonicalFolderAsync(api,rootId,"Juegos",new Dictionary<string,string>{{"gshType","games"}},new Dictionary<string,string>{{"gshType","games"},{"gshSchema","13"}},create,ct);
        var system=await GetOrCreateCanonicalFolderAsync(api,rootId,"Sistema - no tocar",new Dictionary<string,string>{{"gshType","system"}},new Dictionary<string,string>{{"gshType","system"},{"gshSchema","13"}},create,ct);
        if(games is null||system is null)throw new InvalidDataException("La estructura remota unificada no existe.");
        if(create&&games.Name!="Juegos")games=await api.MoveAsync(games.Id,rootId,"Juegos",WithSchema(games.AppProperties),ct);
        if(create&&system.Name!="Sistema - no tocar")system=await api.MoveAsync(system.Id,rootId,"Sistema - no tocar",WithSchema(system.AppProperties),ct);
        return new(games,system);
    }

    internal static async Task<GameFolders?> GetGameAsync(IGoogleDriveApi api,string gamesId,Guid gameId,string? name,bool create,CancellationToken ct,string? existingFolderName=null)
    {
        var identity=new Dictionary<string,string>{{"gshGame",gameId.ToString("N")}};
        var game=await GetOrCreateCanonicalFolderAsync(api,gamesId,SafeGameFolderName(name??"Juego",gameId),identity,new Dictionary<string,string>{{"gshType","game"},{"gshGame",gameId.ToString("N")},{"gshSchema","13"}},create,ct);
        if(game is null)return null;
        var desired=existingFolderName??SafeGameFolderName(name??ReadableExistingName(game.Name),gameId);
        if(create)
        {
            var properties=Merge(game.AppProperties,("gshType","game"),("gshGame",gameId.ToString("N")),("gshSchema","13"));
            if(game.Name!=desired||!game.Parents.Contains(gamesId))game=await api.MoveAsync(game.Id,gamesId,desired,properties,ct);else if(properties.Any(pair=>game.AppProperties.GetValueOrDefault(pair.Key)!=pair.Value))game=await api.UpdateMetadataAsync(game.Id,properties,ct);
        }
        var information=await SectionAsync(api,game.Id,gameId,"Información","game-information",create,ct);
        var multimedia=await SectionAsync(api,game.Id,gameId,"Multimedia","game-media",create,ct);
        var saves=await SectionAsync(api,game.Id,gameId,"Partidas","game-saves",create,ct);
        if(information is null||multimedia is null||saves is null)return null;
        if(create)await MoveLegacySaveFoldersAsync(api,game.Id,saves.Id,gameId,ct);
        return new(game,information,multimedia,saves);
    }

    internal static async Task<GoogleDriveItem?> SingleAsync(IGoogleDriveApi api,string parent,IReadOnlyDictionary<string,string> identity,CancellationToken ct)
    {
        var values=await api.ListAsync(parent,identity,ct);if(values.Count>1)throw new InvalidDataException("Hay identidades remotas duplicadas; no se elegirá por nombre ni fecha.");return values.SingleOrDefault();
    }

    internal static async Task<GoogleDriveItem?> GetOrCreateCanonicalFolderAsync(IGoogleDriveApi api,string parent,string name,IReadOnlyDictionary<string,string> identity,IReadOnlyDictionary<string,string> desiredProperties,bool create,CancellationToken ct)
    {
        var key=parent+"|"+string.Join("|",identity.OrderBy(value=>value.Key,StringComparer.Ordinal).Select(value=>value.Key+"="+value.Value));
        var gate=FolderLocks.GetOrAdd(key,_=>new SemaphoreSlim(1,1));
        await gate.WaitAsync(ct);
        try
        {
            var existing=await CanonicalAsync(api,await api.ListAsync(parent,identity,ct),parent,name,ct);
            if(existing is not null)return existing;
            if(!create)return null;
            _=await api.CreateFolderAsync(parent,name,desiredProperties,ct);
            existing=await CanonicalAsync(api,await api.ListAsync(parent,identity,ct),parent,name,ct);
            if(existing is null)throw new InvalidDataException("Drive no devolvió la carpeta gestionada recién creada.");
            if(existing.MimeType!=FolderMime)throw new InvalidDataException("Un recurso gestionado esperado como carpeta fue manipulado.");
            return existing;
        }
        finally { gate.Release(); }
    }

    private static async Task<GoogleDriveItem?> SectionAsync(IGoogleDriveApi api,string parent,Guid gameId,string name,string type,bool create,CancellationToken ct)
    {
        var identity=new Dictionary<string,string>{{"gshType",type},{"gshGame",gameId.ToString("N")}};var item=await GetOrCreateCanonicalFolderAsync(api,parent,name,identity,new Dictionary<string,string>(identity){{"gshSchema","13"}},create,ct);
        if(item is null)return null;
        if(create&&(item.Name!=name||!item.Parents.Contains(parent)))item=await api.MoveAsync(item.Id,parent,name,Merge(item.AppProperties,("gshSchema","13")),ct);return item;
    }

    private static async Task<GoogleDriveItem?> CanonicalAsync(IGoogleDriveApi api,IEnumerable<GoogleDriveItem> items,string parent,string name,CancellationToken ct)
    {
        var candidates=items.Where(value=>!value.Trashed&&value.MimeType==FolderMime&&value.Parents.Contains(parent)).ToArray();
        if(candidates.Length<=1)return candidates.SingleOrDefault();
        var scored=new List<(GoogleDriveItem Item,IReadOnlyList<GoogleDriveItem> Children)>();
        foreach(var candidate in candidates)
        {
            var children=await api.ListAsync(candidate.Id,new Dictionary<string,string>(),ct);
            scored.Add((candidate,children));
        }
        var nonEmpty=scored.Where(value=>value.Children.Count>0).ToArray();
        if(nonEmpty.Length>1)throw new InvalidDataException("Conflicto remoto: hay varias carpetas equivalentes con contenido; se requiere reparación segura.");
        var exact=scored.FirstOrDefault(value=>value.Item.Name.Equals(name,StringComparison.OrdinalIgnoreCase)&&value.Children.Count==0).Item;
        if(nonEmpty.Length==1&&exact is not null&&nonEmpty[0].Item.Id!=exact.Id)
        {
            foreach(var child in nonEmpty[0].Children)await api.MoveAsync(child.Id,exact.Id,child.Name,child.AppProperties,ct);
            if((await api.ListAsync(nonEmpty[0].Item.Id,new Dictionary<string,string>(),ct)).Count==0)await api.DeleteAsync(nonEmpty[0].Item.Id,ct);
            return exact;
        }
        return scored.OrderByDescending(value=>value.Children.Count>0).ThenBy(value=>value.Item.Name.Equals(name,StringComparison.OrdinalIgnoreCase)?0:1).ThenBy(value=>value.Item.Id,StringComparer.Ordinal).First().Item;
    }

    private static async Task MoveLegacySaveFoldersAsync(IGoogleDriveApi api,string gameId,string savesId,Guid identity,CancellationToken ct)
    {
        foreach(var type in new[]{"data","state","conflicts","profile"})
        {
            var item=await SingleAsync(api,gameId,new Dictionary<string,string>{{"gshType",type}},ct);if(item is null)continue;
            await api.MoveAsync(item.Id,savesId,item.Name,Merge(item.AppProperties,("gshGame",identity.ToString("N")),("gshSchema","13")),ct);
        }
    }

    private static string? ReadableExistingName(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;var marker=value.LastIndexOf(" - ",StringComparison.Ordinal);return marker>0?value[..marker]:value.StartsWith("Juego ",StringComparison.OrdinalIgnoreCase)?null:value;
    }
    private static Dictionary<string,string> WithSchema(IReadOnlyDictionary<string,string> source)=>Merge(source,("gshSchema","13"));
    private static Dictionary<string,string> Merge(IReadOnlyDictionary<string,string> source,params (string Key,string Value)[] values){var result=new Dictionary<string,string>(source);foreach(var value in values)result[value.Key]=value.Value;return result;}
    internal sealed record GlobalFolders(GoogleDriveItem Games,GoogleDriveItem System);
    internal sealed record GameFolders(GoogleDriveItem Game,GoogleDriveItem Information,GoogleDriveItem Multimedia,GoogleDriveItem Saves);
}
