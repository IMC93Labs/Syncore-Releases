using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Core.Tests;

public sealed class PathSafetyTests
{
    private readonly PathSafetyService service = new();
    [Fact] public void BlocksDriveRoot() { var root=Path.GetPathRoot(Environment.SystemDirectory)!; Assert.Equal(PathSafetyLevel.Blocked,service.Evaluate(root).Level); }
    [Fact] public void BlocksUserProfile() => Assert.Equal(PathSafetyLevel.Blocked,service.Evaluate(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).Level);
    [Theory]
    [InlineData(Environment.SpecialFolder.ApplicationData)][InlineData(Environment.SpecialFolder.LocalApplicationData)][InlineData(Environment.SpecialFolder.MyDocuments)][InlineData(Environment.SpecialFolder.DesktopDirectory)][InlineData(Environment.SpecialFolder.Windows)][InlineData(Environment.SpecialFolder.ProgramFiles)]
    public void BlocksCriticalFolders(Environment.SpecialFolder folder) { var path=Environment.GetFolderPath(folder); if(!string.IsNullOrEmpty(path))Assert.Equal(PathSafetyLevel.Blocked,service.Evaluate(path).Level); }
    [Fact] public void MarksSharedContainerSuspicious(){var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString(),"My Games");Assert.Equal(PathSafetyLevel.Suspicious,service.Evaluate(path).Level);}
    [Fact] public void MarksCommunityResultSuspicious(){var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString(),"GameA");Assert.Equal(PathSafetyLevel.Suspicious,service.Evaluate(path,true).Level);}
    [Fact] public void AllowsSpecificNonexistentGameFolder(){var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString(),"GameA","Save");Assert.Equal(PathSafetyLevel.Allowed,service.Evaluate(path).Level);}
    [Fact] public void ExpandsAndNormalizesVariables(){var result=service.Evaluate("%LOCALAPPDATA%\\Vendor\\Game\\..\\Game\\Save");Assert.NotNull(result.NormalizedPath);Assert.DoesNotContain("..",result.NormalizedPath);}
    [Fact] public void ConvertsPersonalPathToTemplate(){var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Vendor","Game");Assert.StartsWith("%APPDATA%",service.ToPortableTemplate(path),StringComparison.OrdinalIgnoreCase);}
    [Fact] public void BlocksParentOfCriticalFolder(){var user=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);var parent=Directory.GetParent(user)?.FullName;if(parent is not null)Assert.Equal(PathSafetyLevel.Blocked,service.Evaluate(parent).Level);}
    [Fact] public void DriveRootsNeverThrowWhenDirectoryParentIsNull(){foreach(var root in new[]{Path.GetPathRoot(Environment.SystemDirectory)!,"Z:\\"}){var exception=Record.Exception(()=>service.Evaluate(root));Assert.Null(exception);Assert.Equal(PathSafetyLevel.Blocked,service.Evaluate(root).Level);}}
    [Fact] public void DocumentsAppDataAndRoamingAreBlocked(){var roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);foreach(var path in new[]{Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),Path.GetDirectoryName(roaming)!,roaming}){var result=service.Evaluate(path);Assert.True(result.Level==PathSafetyLevel.Blocked,$"Ruta no bloqueada: {path} ({result.Level})");}}
    [Fact] public void MyGamesIsSuspiciousAndSpecificNonexistentPathIsAllowed(){var myGames=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"My Games");Assert.Equal(PathSafetyLevel.Suspicious,service.Evaluate(myGames).Level);var missing=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"),"Game","Saves");Assert.False(Directory.Exists(missing));Assert.Equal(PathSafetyLevel.Allowed,service.Evaluate(missing).Level);}
    [Fact] public void UnauthorizedUncPathIsBlockedWithoutAccess(){var result=service.Evaluate(@"\\untrusted.invalid\share\Game\Saves");Assert.Equal(PathSafetyLevel.Blocked,result.Level);Assert.Contains(result.Reasons,value=>value.Contains("UNC",StringComparison.OrdinalIgnoreCase));}
}
