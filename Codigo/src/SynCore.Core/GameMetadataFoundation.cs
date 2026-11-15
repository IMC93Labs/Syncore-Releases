using System.Globalization;
using System.Text.RegularExpressions;

namespace SynCore.Core;

public static partial class GameNameNormalizer
{
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "win32","win64","x86","x64","shipping","release","retail","launcher","binaries","binary"
    };

    public static string Normalize(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return "Juego";
        var name=Path.GetFileNameWithoutExtension(value.Trim());
        name=NoiseSuffix().Replace(name,"");
        name=LetterDigitBoundary().Replace(name,"$1 $2");
        name=DigitLetterBoundary().Replace(name,"$1 $2");
        name=LowerUpperBoundary().Replace(name,"$1 $2");
        name=Separators().Replace(name," ");
        var words=name.Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Where(word=>!Noise.Contains(word)).ToArray();
        if(words.Length==0)return Path.GetFileNameWithoutExtension(value);
        var result=string.Join(' ',words);
        return result.All(ch=>!char.IsLetter(ch)||char.IsLower(ch)||char.IsUpper(ch))&&
               (result==result.ToLowerInvariant()||result==result.ToUpperInvariant())
            ? CultureInfo.CurrentCulture.TextInfo.ToTitleCase(result.ToLower(CultureInfo.CurrentCulture))
            : result;
    }

    public static IReadOnlyList<string> Candidates(params string?[] values)=>values
        .Where(value=>!string.IsNullOrWhiteSpace(value)).Select(Normalize)
        .Where(value=>value.Length>1).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    [GeneratedRegex("([A-Za-z])([0-9])")]
    private static partial Regex LetterDigitBoundary();
    [GeneratedRegex("([0-9])([A-Za-z])")]
    private static partial Regex DigitLetterBoundary();
    [GeneratedRegex("([a-z])([A-Z])")]
    private static partial Regex LowerUpperBoundary();
    [GeneratedRegex("[-_.]+|\\s+")]
    private static partial Regex Separators();
    [GeneratedRegex("(?i)(?:[-_. ]+(?:win32|win64|x86|x64|shipping|release|retail|launcher|binaries|binary))+$")]
    private static partial Regex NoiseSuffix();
}

public static class GameMetadataMerger
{
    public static void Apply(Game game,GameMetadata metadata)=>Apply(game,metadata,true);
    public static void ApplyWithoutVisualAssets(Game game,GameMetadata metadata)=>Apply(game,metadata,false);
    private static void Apply(Game game,GameMetadata metadata,bool includeVisualAssets)
    {
        void Set(string field,Action action){if(!game.UserEditedMetadataFields.Contains(field))action();}
        if(!string.IsNullOrWhiteSpace(metadata.OfficialTitle))Set(nameof(Game.Name),()=>{game.Name=metadata.OfficialTitle;game.SortName=metadata.OfficialTitle;});
        if(metadata.AlternativeTitles.Count>0)Set(nameof(Game.AlternativeNames),()=>game.AlternativeNames=metadata.AlternativeTitles.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        if(!string.IsNullOrWhiteSpace(metadata.Description))Set(nameof(Game.Description),()=>game.Description=metadata.Description);
        if(!string.IsNullOrWhiteSpace(metadata.Developer))Set(nameof(Game.Developer),()=>game.Developer=metadata.Developer);
        if(!string.IsNullOrWhiteSpace(metadata.Publisher))Set(nameof(Game.Publisher),()=>game.Publisher=metadata.Publisher);
        if(metadata.ReleaseDate.HasValue)Set(nameof(Game.ReleaseDate),()=>game.ReleaseDate=metadata.ReleaseDate);
        if(metadata.Genres.Count>0)Set(nameof(Game.Genres),()=>game.Genres=metadata.Genres.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        if(metadata.Platforms.Count>0)Set(nameof(Game.Platforms),()=>game.Platforms=metadata.Platforms.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        if(includeVisualAssets&& !string.IsNullOrWhiteSpace(metadata.CoverPath))Set(nameof(Game.CoverPath),()=>game.CoverPath=metadata.CoverPath);
        if(includeVisualAssets&& !string.IsNullOrWhiteSpace(metadata.BackgroundPath))Set(nameof(Game.BackgroundPath),()=>game.BackgroundPath=metadata.BackgroundPath);
        if(includeVisualAssets&& !string.IsNullOrWhiteSpace(metadata.LogoPath))Set(nameof(Game.LogoPath),()=>game.LogoPath=metadata.LogoPath);
        if(includeVisualAssets&& !string.IsNullOrWhiteSpace(metadata.IconPath))Set(nameof(Game.IconPath),()=>game.IconPath=metadata.IconPath);
        game.MetadataProviderId=metadata.ProviderId;game.MetadataExternalId=metadata.ExternalId;game.MetadataUpdatedUtc=metadata.UpdatedUtc;
    }
}
