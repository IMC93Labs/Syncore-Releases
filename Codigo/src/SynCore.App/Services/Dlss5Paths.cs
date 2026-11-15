using System.IO;

namespace SynCore.App.Services;

internal static class Dlss5Paths
{
    internal static void RejectLinks(string path)
    {
        for(string? node=Path.GetFullPath(path);node is not null;node=Path.GetDirectoryName(node))
            if((File.Exists(node)||Directory.Exists(node))&&File.GetAttributes(node).HasFlag(FileAttributes.ReparsePoint))throw new IOException("No se modifican rutas enlazadas");
    }
}
