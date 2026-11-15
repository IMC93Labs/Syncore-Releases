using SynCore.Core;using SynCore.Infrastructure;using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class SavePathKnowledgeBaseV0516Tests
{
 [Theory]
 [InlineData(@"C:\Users\Alice\AppData\Roaming\Studio\Game",@"%APPDATA%\Studio\Game",@"D:\Users\Bob\AppData\Roaming\Studio\Game")]
 [InlineData(@"C:\Users\Alice\AppData\Local\Studio\Game",@"%LOCALAPPDATA%\Studio\Game",@"D:\Users\Bob\AppData\Local\Studio\Game")]
 [InlineData(@"C:\Users\Alice\Documents\Studio\Game",@"%DOCUMENTS%\Studio\Game",@"D:\Users\Bob\Documents\Studio\Game")]
 [InlineData(@"C:\Users\Public\Documents\Steam\RUNE\2163330",@"%PUBLIC%\Documents\Steam\RUNE\2163330",@"D:\Users\Public\Documents\Steam\RUNE\2163330")]
 public void ConfirmedPathResolvesForAnotherUserAndDrive(string original,string portable,string expected)
 {
  var first=new PortableSavePath.WindowsRoots(@"C:\Users\Alice\AppData\Roaming",@"C:\Users\Alice\AppData\Local",@"C:\Users\Alice\AppData\LocalLow",@"C:\Users\Alice\Documents",@"C:\Users\Alice",@"C:\Users\Public");
  var second=new PortableSavePath.WindowsRoots(@"D:\Users\Bob\AppData\Roaming",@"D:\Users\Bob\AppData\Local",@"D:\Users\Bob\AppData\LocalLow",@"D:\Users\Bob\Documents",@"D:\Users\Bob",@"D:\Users\Public");
  Assert.Equal(portable,PortableSavePath.TryNormalize(original,first));
  Assert.Equal(expected,PortableSavePath.Expand(portable,second));
 }

 [Fact]public void UnrelatedDrivePathHasNoInventedPortableEquivalent()
 {
  var roots=new PortableSavePath.WindowsRoots(@"C:\Users\Alice\AppData\Roaming",@"C:\Users\Alice\AppData\Local",@"C:\Users\Alice\AppData\LocalLow",@"C:\Users\Alice\Documents",@"C:\Users\Alice",@"C:\Users\Public");
  Assert.Null(PortableSavePath.TryNormalize(@"E:\Games\SaveData",roots));
 }
 [Fact]public void SeedIsPortableAndContainsExpectedGames(){var value=new LocalSavePathKnowledgeBase();Assert.True(value.Definitions.Count>=11);Assert.Contains(value.Definitions,v=>v.GameName=="Project CARS 3");Assert.Contains(value.Definitions,v=>v.GameName.Contains("SNAKE EATER"));Assert.All(value.Definitions,v=>{Assert.StartsWith("%",v.PortablePathTemplate);Assert.DoesNotContain(@"C:\Users\",v.PortablePathTemplate,StringComparison.OrdinalIgnoreCase);});}
 [Fact]public void VariablesExpandForCurrentUserWithoutStoredUsername(){var value=new LocalSavePathKnowledgeBase();var local=value.Expand(@"%LOCALAPPDATA%\MGSDelta");var low=value.Expand(@"%LOCALLOW%\Fallen Tree Games Ltd");var documents=value.Expand(@"%DOCUMENTS%\My Games\Starfield");Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),local,StringComparison.OrdinalIgnoreCase);Assert.Contains("LocalLow",low);Assert.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),documents,StringComparison.OrdinalIgnoreCase);}
 [Fact]public void OnlyExistingCandidatesAreReturnedAndMultipleRemainSelectable(){var all=new LocalSavePathKnowledgeBase(_=>true).FindExisting(new Game{Name="Ready Or Not"});Assert.Equal(2,all.Count);var one=new LocalSavePathKnowledgeBase(path=>path.EndsWith("SaveGames",StringComparison.OrdinalIgnoreCase)).FindExisting(new Game{Name="Ready Or Not"});Assert.Single(one);Assert.Empty(new LocalSavePathKnowledgeBase(_=>false).FindExisting(new Game{Name="Ready Or Not"}));}
 [Fact]public void SpecificVariantsAreNotUniversal(){var value=new LocalSavePathKnowledgeBase(_=>true);var rdr=Assert.Single(value.FindExisting(new Game{Name="RDR2"}));Assert.Equal("Goldberg",rdr.Variant);Assert.True(value.Definitions.Single(v=>v.GameName=="Red Dead Redemption 2").Confidence<.9);}
 [Fact]public void YetAnotherZombieSurvivorsTargetsOnlyItsExclusiveSteamIdFolder(){var value=new LocalSavePathKnowledgeBase(_=>true);var yazs=Assert.Single(value.FindExisting(new Game{Name="Yet Another Zombie Survivors"}));Assert.EndsWith(Path.Combine("Goldberg SteamEmu Saves","2163330"),yazs.Path,StringComparison.OrdinalIgnoreCase);}
 [Fact]public void UiKeepsManualFallbackAndNeverCreatesKnownPath(){var root=FindCodigo();var xaml=File.ReadAllText(Path.Combine(root,"src","SynCore.App","AddGameWizardWindow.xaml"));var code=File.ReadAllText(Path.Combine(root,"src","SynCore.App","AddGameWizardWindow.xaml.cs"));Assert.DoesNotContain("SaveSuggestionBox",xaml);Assert.Contains("Cambiar carpeta",xaml);Assert.Contains("Directory.Exists",File.ReadAllText(Path.Combine(root,"src","SynCore.Infrastructure","SavePathKnowledgeBase.cs")));Assert.DoesNotContain("Directory.CreateDirectory",code);}
 [Fact]public void SavePathRemainsLocalPerDevice(){var game=Guid.NewGuid();var pc1=new SaveProfile{GameId=game,DeviceId=Guid.NewGuid(),NormalizedPath=@"C:\PC1\Saves"};var pc2=new SaveProfile{GameId=game,DeviceId=Guid.NewGuid(),NormalizedPath=@"D:\PC2\Saves"};Assert.NotEqual(pc1.DeviceId,pc2.DeviceId);Assert.NotEqual(pc1.NormalizedPath,pc2.NormalizedPath);var remote=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.Infrastructure","RemoteLibraryServices.cs"));Assert.Contains("value.HasValidLocalCopy&&value.PathMigrationOperationId is null&&value.State==CloudEngineState.Synced",remote);}
 private static string FindCodigo(){var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!File.Exists(Path.Combine(d.FullName,"VERSION")))d=d.Parent;return d!.FullName;}
}
