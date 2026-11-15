using System.Text.RegularExpressions;
using SynCore.Core;
namespace SynCore.Infrastructure;
public sealed record SavePathSuggestion(string Path,string PortableTemplate,string? Variant,string Source){public string DisplayText=>string.IsNullOrWhiteSpace(Variant)?Path:$"{Path} · Variante {Variant}";public override string ToString()=>DisplayText;}
public interface ISavePathKnowledgeBase{IReadOnlyList<SavePathDefinition> Definitions{get;}IReadOnlyList<SavePathSuggestion> FindExisting(Game game);string Expand(string portableTemplate);}
public sealed class LocalSavePathKnowledgeBase(Func<string,bool>? pathExists=null):ISavePathKnowledgeBase
{
 public IReadOnlyList<SavePathDefinition> Definitions{get;}=Seed();
 public IReadOnlyList<SavePathSuggestion> FindExisting(Game game){var ids=new[]{game.Name,game.SortName,game.LocalProductName,game.LocalFileDescription}.Where(v=>!string.IsNullOrWhiteSpace(v)).Select(Normalize).ToHashSet();return Definitions.Where(v=>new[]{v.GameName}.Concat(v.AlternativeNames).Any(a=>ids.Contains(Normalize(a)))).Select(v=>new SavePathSuggestion(Expand(v.PortablePathTemplate),v.PortablePathTemplate,v.PlatformOrEdition,v.Source)).Where(v=>(pathExists??Directory.Exists)(v.Path)).DistinctBy(v=>v.Path,StringComparer.OrdinalIgnoreCase).ToArray();}
 public string Expand(string template){var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){{"%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)},{"%LOCALAPPDATA%",local},{"%LOCALLOW%",Path.Combine(Directory.GetParent(local)?.FullName??local,"LocalLow")},{"%DOCUMENTS%",Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)},{"%USERPROFILE%",Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}};var result=template;foreach(var value in values)result=result.Replace(value.Key,value.Value,StringComparison.OrdinalIgnoreCase);return Path.GetFullPath(Environment.ExpandEnvironmentVariables(result));}
 private static string Normalize(string? value)=>Regex.Replace((value??"").Normalize().ToUpperInvariant(),"[^A-Z0-9]+","");
 private static SavePathDefinition Entry(string game,string path,string? variant=null,params string[] aliases)=>new(){GameName=game,AlternativeNames=[..aliases],PortablePathTemplate=path,PlatformOrEdition=variant,Source="1 Direcciones.txt",Confidence=variant is null?.9:.65,ValidationStatus="KnownPath"};
 private static IReadOnlyList<SavePathDefinition> Seed()=>[Entry("Red Dead Redemption 2",@"%APPDATA%\Goldberg SocialClub Emu Saves","Goldberg","RDR2"),Entry("Yet Another Zombie Survivors",@"%APPDATA%\Goldberg SteamEmu Saves\2163330","Goldberg"),Entry("Ratchet & Clank: Rift Apart",@"%DOCUMENTS%\Ratchet & Clank - Rift Apart",null,"Ratchet and Clank","Ratchet & Clank: Una dimensión aparte"),Entry("Starfield",@"%DOCUMENTS%\My Games\Starfield"),Entry("Metal Gear Solid V: The Phantom Pain",@"%DOCUMENTS%\CPY_SAVES\CPY\287700","CPY","Metal Gear V Phantom Pain","MGSV"),Entry("METAL GEAR SOLID Δ: SNAKE EATER",@"%LOCALAPPDATA%\MGSDelta",null,"Metal Gear Solid Delta Snake Eater","MGSDelta"),Entry("Project CARS 3",@"%LOCALAPPDATA%\Slightly Mad Studios",null,"Project Cars 3","pCARS3"),Entry("Hogwarts Legacy",@"%LOCALAPPDATA%\Phoenix",null,"Howarts Legacy"),Entry("The Precinct",@"%LOCALLOW%\Fallen Tree Games Ltd"),Entry("Aviassembly",@"%LOCALLOW%\Aviassembly"),Entry("Ready or Not",@"%LOCALAPPDATA%\ReadyOrNot",null,"Ready Or Not"),Entry("Ready or Not",@"%LOCALAPPDATA%\ReadyOrNot\Saved\SaveGames",null,"Ready Or Not")];
}

public static class PortableSavePath
{
 public sealed record WindowsRoots(string AppData,string LocalAppData,string LocalLow,string Documents,string UserProfile,string Public)
 {
  public static WindowsRoots Current()
  {
   var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
   var common=Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments);
   var publicRoot=Environment.GetEnvironmentVariable("PUBLIC");
   if(string.IsNullOrWhiteSpace(publicRoot)&&!string.IsNullOrWhiteSpace(common))publicRoot=Directory.GetParent(common)?.FullName;
   return new(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),local,Path.Combine(Directory.GetParent(local)?.FullName??local,"LocalLow"),Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),publicRoot??"");
  }
 }
 private static readonly string[] Tokens=["%APPDATA%","%LOCALAPPDATA%","%LOCALLOW%","%DOCUMENTS%","%USERPROFILE%","%PUBLIC%"];
 public static bool IsSafe(string? value)=>!string.IsNullOrWhiteSpace(value)&&Tokens.Any(token=>value.StartsWith(token+"\\",StringComparison.OrdinalIgnoreCase)||string.Equals(value,token,StringComparison.OrdinalIgnoreCase))&&!Path.IsPathFullyQualified(value)&&!value.StartsWith("\\\\",StringComparison.Ordinal);
 public static string? TryNormalize(string? value)=>TryNormalize(value,WindowsRoots.Current());
 public static string? TryNormalize(string? value,WindowsRoots roots)
 {
  if(string.IsNullOrWhiteSpace(value))return null;var input=CanonicalizeTemplate(value.Trim().Trim('"').Replace('/', '\\'));if(IsSafe(input))try{input=Expand(input,roots);}catch{return null;}
  string full;try{full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(input)));}catch{return null;}
  var mappings=new[]{(roots.LocalLow,"%LOCALLOW%"),(roots.AppData,"%APPDATA%"),(roots.LocalAppData,"%LOCALAPPDATA%"),(roots.Documents,"%DOCUMENTS%"),(roots.Public,"%PUBLIC%"),(roots.UserProfile,"%USERPROFILE%")} .Where(pair=>!string.IsNullOrWhiteSpace(pair.Item1)).OrderByDescending(pair=>pair.Item1.Length);
  foreach(var (root,token) in mappings){var basePath=Path.TrimEndingDirectorySeparator(root);if(string.Equals(full,basePath,StringComparison.OrdinalIgnoreCase))return token;if(full.StartsWith(basePath+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return token+full[basePath.Length..];}
 return null;
 }
 private static string CanonicalizeTemplate(string value)
 {
  value=Regex.Replace(value,@"\\+",@"\").TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
  var aliases=new[]{(@"%USERPROFILE%\AppData\Roaming","%APPDATA%"),(@"%USERPROFILE%\AppData\LocalLow","%LOCALLOW%"),(@"%USERPROFILE%\AppData\Local","%LOCALAPPDATA%")};
  foreach(var (alias,token) in aliases)if(string.Equals(value,alias,StringComparison.OrdinalIgnoreCase)||value.StartsWith(alias+"\\",StringComparison.OrdinalIgnoreCase))return token+value[alias.Length..];
  return value;
 }
 public static string? CanonicalPortable(string? value)=>TryNormalize(value);
 public static List<RemoteKnownSavePath> Deduplicate(IEnumerable<RemoteKnownSavePath> values)=>values.Select(value=>(Value:value,Path:CanonicalPortable(value.PortablePath))).Where(value=>value.Path is not null&&IsSafe(value.Path)).GroupBy(value=>value.Path!,StringComparer.OrdinalIgnoreCase).Select(group=>{var selected=group.OrderByDescending(value=>value.Value.UpdatedUtc).First().Value;selected.PortablePath=group.Key;return selected;}).OrderBy(value=>value.PortablePath,StringComparer.OrdinalIgnoreCase).ToList();
 public static string Expand(string portable)=>Expand(portable,WindowsRoots.Current());
 public static string Expand(string portable,WindowsRoots roots)
 {
  if(!IsSafe(portable))throw new ArgumentException("La ruta no es una plantilla portable segura.",nameof(portable));
  var values=new[]{("%APPDATA%",roots.AppData),("%LOCALAPPDATA%",roots.LocalAppData),("%LOCALLOW%",roots.LocalLow),("%DOCUMENTS%",roots.Documents),("%PUBLIC%",roots.Public),("%USERPROFILE%",roots.UserProfile)};
  var match=values.First(value=>portable.Equals(value.Item1,StringComparison.OrdinalIgnoreCase)||portable.StartsWith(value.Item1+"\\",StringComparison.OrdinalIgnoreCase));
  if(string.IsNullOrWhiteSpace(match.Item2))throw new DirectoryNotFoundException("La carpeta conocida no está disponible en este equipo.");
  var resolved=Path.GetFullPath(match.Item2+portable[match.Item1.Length..]);
  if(!resolved.Equals(Path.GetFullPath(match.Item2),StringComparison.OrdinalIgnoreCase)&&!resolved.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(match.Item2))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new ArgumentException("La plantilla sale de la carpeta conocida.",nameof(portable));
  return resolved;
 }
 public static bool Matches(Game game,SavePathDefinition definition)
 {
  static string N(string? text)=>Regex.Replace((text??"").Normalize().ToUpperInvariant(),"[^A-Z0-9]+","");var ids=new[]{game.Name,game.SortName,game.LocalProductName,game.LocalFileDescription}.Select(N).Where(value=>value.Length>0).ToHashSet();return new[]{definition.GameName}.Concat(definition.AlternativeNames).Select(N).Any(ids.Contains);
 }
 public static IReadOnlyList<SavePathSuggestion> FindExisting(Game game,IEnumerable<RemoteKnownSavePath> remote,Func<string,bool>? exists=null)
 {
  var seeded=new LocalSavePathKnowledgeBase(exists).FindExisting(game);var learned=Deduplicate(remote).Select(value=>new SavePathSuggestion(Expand(value.PortablePath),value.PortablePath,value.Variant,value.Source)).Where(value=>(exists??Directory.Exists)(value.Path));return seeded.Concat(learned).DistinctBy(value=>value.Path,StringComparer.OrdinalIgnoreCase).ToArray();
 }
}
