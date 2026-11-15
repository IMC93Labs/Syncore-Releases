using SynCore.Core;
using SynCore.Infrastructure;
using System.IO;

namespace SynCore.App.Services;

public sealed record VisualAssetPickerChange(VisualAssetLogicalType Type,AutomaticVisualAssetSelection? RemoteSelection=null,string? LocalSourcePath=null,bool RestoreAutomatic=false);

public static class GameMultimediaSelectionService
{
    public static bool TryValidateLocal(string path,VisualAssetLogicalType type,out SteamImageInfo? info,out string? warning)
    {
        info=null;warning=null;try{if(!File.Exists(path)){warning="El archivo no existe.";return false;}if(!SteamArtworkQuality.TryInspect(File.ReadAllBytes(path),out var detected)){warning="El archivo no es una imagen válida o usa un formato no compatible.";return false;}info=detected;if(type==VisualAssetLogicalType.Cover&&!SteamArtworkQuality.IsValidCover(detected))warning="La portada no tiene una proporción vertical recomendada; se conservará sin deformarla.";return true;}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){warning="No se pudo leer la imagen seleccionada.";return false;}
    }

    public static async Task ApplyAsync(Game game,IEnumerable<VisualAssetPickerChange> changes,IUnifiedVisualAssetSelector selector,ILibraryAssetService assets,CancellationToken ct=default)
    {
        foreach(var change in changes)
        {
            ct.ThrowIfCancellationRequested();var field=Field(change.Type);
            if(change.RestoreAutomatic){game.UserEditedMetadataFields.Remove(field);await selector.RestoreAutomaticAsync(game,change.Type,ct);continue;}
            if(change.RemoteSelection is not null){await selector.ApplyPreparedManualAsync(game,change.Type,change.RemoteSelection,ct);continue;}
            if(string.IsNullOrWhiteSpace(change.LocalSourcePath))continue;var path=await assets.CopyAsync(game.Id,change.LocalSourcePath,Kind(change.Type),ct);ApplyLocal(game,change.Type,path);game.UserEditedMetadataFields.Add(field);
        }
    }

    public static void CleanupDraft(Guid gameId,AppPaths paths,IUnifiedVisualAssetSelector selector)
    {
        selector.CleanupUncommitted(gameId);var directory=Path.Combine(paths.LibraryAssetsDirectory,gameId.ToString("N"));if(Directory.Exists(directory))try{Directory.Delete(directory,true);}catch(IOException){}catch(UnauthorizedAccessException){}
    }

    public static string Field(VisualAssetLogicalType type)=>type switch{VisualAssetLogicalType.Cover=>nameof(Game.CoverPath),VisualAssetLogicalType.FullscreenBackground=>nameof(Game.BackgroundPath),VisualAssetLogicalType.Logo=>nameof(Game.LogoPath),_=>nameof(Game.IconPath)};
    private static string Kind(VisualAssetLogicalType type)=>type switch{VisualAssetLogicalType.Cover=>"cover",VisualAssetLogicalType.FullscreenBackground=>"background",VisualAssetLogicalType.Logo=>"logo",_=>"icon"};
    private static void ApplyLocal(Game game,VisualAssetLogicalType type,string path){switch(type){case VisualAssetLogicalType.Cover:game.CoverPath=path;break;case VisualAssetLogicalType.FullscreenBackground:game.BackgroundPath=path;game.FullscreenBackgroundPath=null;break;case VisualAssetLogicalType.Logo:game.LogoPath=path;break;default:game.IconPath=path;break;}}
}
