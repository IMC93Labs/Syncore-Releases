using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record HidHideApplicationProvisioningPlan(string CurrentExecutable,IReadOnlyList<string> Add,IReadOnlyList<string> Remove);

public static class HidHideApplicationProvisioning
{
    public static HidHideApplicationProvisioningPlan Plan(string releaseDirectory,string? previouslyManagedExecutable,IEnumerable<string> registeredApplications)
    {
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(releaseDirectory));
        var current=Path.GetFullPath(Path.Combine(root,ProductIdentity.ExecutableFileName));
        if(!current.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||Path.GetFileName(current)!=ProductIdentity.ExecutableFileName)throw new InvalidOperationException("Ruta de SynCore.exe inválida.");
        var registered=new HashSet<string>(registeredApplications.Select(Path.GetFullPath),StringComparer.OrdinalIgnoreCase);
        var add=registered.Contains(current)?Array.Empty<string>():[current];
        var remove=Array.Empty<string>();
        if(!string.IsNullOrWhiteSpace(previouslyManagedExecutable))
        {
            var previous=Path.GetFullPath(previouslyManagedExecutable);
            if(!IsManagedExecutable(previous))throw new InvalidOperationException("La entrada administrada anterior no pertenece a SYNCORE.");
            if(!string.Equals(previous,current,StringComparison.OrdinalIgnoreCase)&&registered.Contains(previous))remove=[previous];
        }
        return new(current,add,remove);
    }

    public static IReadOnlyList<string> Cleanup(string? managedExecutable,IEnumerable<string> registeredApplications)
    {
        if(string.IsNullOrWhiteSpace(managedExecutable))return [];
        var path=Path.GetFullPath(managedExecutable);
        if(!IsManagedExecutable(path))throw new InvalidOperationException("La entrada administrada no pertenece a SYNCORE.");
        return registeredApplications.Select(Path.GetFullPath).Contains(path,StringComparer.OrdinalIgnoreCase)?[path]:[];
    }

    private static bool IsManagedExecutable(string path)=>Path.GetFileName(path) is var name&&
        (name.Equals(ProductIdentity.ExecutableFileName,StringComparison.OrdinalIgnoreCase)||
         name.Equals(LegacyGameSyncHubCompatibility.LegacyExecutableFileName,StringComparison.OrdinalIgnoreCase));
}
