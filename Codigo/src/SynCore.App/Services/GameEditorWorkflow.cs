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

    public static GameEditorValidationResult ValidateAndPrepare(GameEditorModel model)
    {
        if(string.IsNullOrWhiteSpace(model.Game.Name))return new(false,"Nombre obligatorio","Introduce un nombre para el juego.");
        var process=model.Game.MainProcessName;
        if(!string.IsNullOrWhiteSpace(process)&&(process.IndexOfAny(['\\','/','*','?','\"','\''])>=0||process.Any(char.IsWhiteSpace)))return new(false,"Proceso principal inválido","Usa solo el nombre del proceso, sin ruta, argumentos, espacios ni comodines.");
        model.Apply();model.CaptureManualEdits();model.Installation.GameId=model.Game.Id;model.Installation.ExecutablePath=model.Installation.ResolvedExecutablePath??model.Game.ExecutablePath;model.Installation.ResolvedExecutablePath=model.Installation.ExecutablePath;model.Game.ExecutablePath=model.Installation.ExecutablePath;model.Installation.ShortcutPath=model.Installation.LaunchPath?.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)==true?model.Installation.LaunchPath:null;model.Game.ShortcutPath=model.Installation.ShortcutPath;model.Installation.Arguments=model.Game.Arguments;model.Installation.WorkingDirectory=model.Game.WorkingDirectory;model.Installation.MainProcessName=string.IsNullOrWhiteSpace(process)?null:Path.GetFileNameWithoutExtension(process);return GameEditorValidationResult.Valid;
    }
}
