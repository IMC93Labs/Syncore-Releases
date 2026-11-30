using System.Text.Json;
using System.IO;
using SynCore.Core;

namespace SynCore.App.Services;

public sealed record GameEditorValidationResult(bool Success,string Title,string Message)
{
    public static readonly GameEditorValidationResult Valid=new(true,"","");
}

public static class GameEditorWorkflow
{
    public static T Clone<T>(T value)=>JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))??throw new InvalidOperationException("No se pudo clonar el registro.");

    public static GameEditorValidationResult ValidateProcess(Game game)
    {
        var process=game.MainProcessName;
        if(!string.IsNullOrWhiteSpace(process)&&(process.IndexOfAny(['\\','/','*','?','\"','\''])>=0||process.Any(char.IsWhiteSpace)))return new(false,"Proceso principal inválido","Usa solo el nombre del proceso, sin ruta, argumentos, espacios ni comodines.");
        return GameEditorValidationResult.Valid;
    }

    public static void NormalizeLaunch(Game game,GameInstallation installation)
    {
        var process=game.MainProcessName;
        installation.GameId=game.Id;installation.ExecutablePath=installation.ResolvedExecutablePath??game.ExecutablePath;installation.ResolvedExecutablePath=installation.ExecutablePath;game.ExecutablePath=installation.ExecutablePath;installation.ShortcutPath=installation.LaunchPath?.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)==true?installation.LaunchPath:null;game.ShortcutPath=installation.ShortcutPath;installation.Arguments=game.Arguments;installation.WorkingDirectory=game.WorkingDirectory;installation.MainProcessName=string.IsNullOrWhiteSpace(process)?null:Path.GetFileNameWithoutExtension(process);
    }

    public static void ApplyResolvedExecutable(Game game,GameInstallation installation,string path)
    {
        installation.ResolvedExecutablePath=path;installation.ExecutablePath=path;game.ExecutablePath=path;game.WorkingDirectory??=Path.GetDirectoryName(path);installation.WorkingDirectory??=game.WorkingDirectory;game.MainProcessName=Path.GetFileNameWithoutExtension(path);installation.MainProcessName=game.MainProcessName;
    }

    public static async Task ApplyLauncherAsync(Game game,GameInstallation installation,string file,ILaunchTargetResolver? launchTargets)
    {
        var resolved=launchTargets is null?null:await launchTargets.ResolveAsync(file);
        installation.LaunchPath=file;installation.ShortcutPath=Path.GetExtension(file).Equals(".lnk",StringComparison.OrdinalIgnoreCase)?file:null;
        if(resolved?.Success==true&&!string.IsNullOrWhiteSpace(resolved.ResolvedExecutablePath)){ApplyResolvedExecutable(game,installation,resolved.ResolvedExecutablePath);installation.Arguments=resolved.Arguments??installation.Arguments;installation.WorkingDirectory=resolved.WorkingDirectory??installation.WorkingDirectory;}
        else if(Path.GetExtension(file).Equals(".exe",StringComparison.OrdinalIgnoreCase))ApplyResolvedExecutable(game,installation,file);
        installation.IsInstalled=true;
    }

    public static GameEditorValidationResult ValidateAndPrepare(GameEditorModel model)
    {
        if(string.IsNullOrWhiteSpace(model.Game.Name))return new(false,"Nombre obligatorio","Introduce un nombre para el juego.");
        var check=ValidateProcess(model.Game);if(!check.Success)return check;
        model.Apply();model.CaptureManualEdits();NormalizeLaunch(model.Game,model.Installation);return GameEditorValidationResult.Valid;
    }
}
