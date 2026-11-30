using SynCore.Infrastructure;
using System.IO;

namespace SynCore.App.Services;

/// <summary>
/// Keeps a copy of everything artwork searches and selections write for one game, so cancelling an edit of an
/// existing card leaves its images as they were. A new draft is simply deleted instead.
/// </summary>
internal sealed class MediaEditSnapshot : IDisposable
{
    private readonly (string Directory,string Pattern,string Backup)[] scopes;
    private readonly string root;

    private MediaEditSnapshot(Guid gameId,AppPaths paths)
    {
        root=Path.Combine(paths.TempDirectory,"media-edit-"+Guid.NewGuid().ToString("N"));
        scopes=
        [
            (Path.Combine(paths.LibraryAssetsDirectory,gameId.ToString("N")),"*",Path.Combine(root,"assets")),
            (Path.Combine(paths.LibraryAssetsDirectory,"SelectedVisuals"),$"{gameId:N}-*",Path.Combine(root,"selected")),
            (Path.Combine(paths.MetadataCacheDirectory,"VisualSelections"),$"{gameId:N}-*",Path.Combine(root,"selections"))
        ];
    }

    /// <summary>Throws when the copy cannot be made; the caller must not let the card be changed in that case.</summary>
    internal static MediaEditSnapshot Capture(Guid gameId,AppPaths paths)
    {
        var snapshot=new MediaEditSnapshot(gameId,paths);
        foreach(var (directory,pattern,backup) in snapshot.scopes)
        {
            if(!Directory.Exists(directory))continue;
            foreach(var file in Directory.EnumerateFiles(directory,pattern,SearchOption.TopDirectoryOnly))
            {
                Directory.CreateDirectory(backup);File.Copy(file,Path.Combine(backup,Path.GetFileName(file)),true);
            }
        }
        return snapshot;
    }

    /// <summary>Puts the original files back first and only then removes what the edit added.</summary>
    internal bool Restore()
    {
        var complete=true;
        foreach(var (directory,pattern,backup) in scopes)
        {
            var originals=Directory.Exists(backup)?Directory.GetFiles(backup):[];
            var names=originals.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach(var original in originals)complete&=Try(()=>
            {
                var target=Path.Combine(directory,Path.GetFileName(original));
                if(File.Exists(target)&&File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(original)))return;
                Directory.CreateDirectory(directory);File.Copy(original,target,true);
            });
            if(!Directory.Exists(directory))continue;
            foreach(var added in Directory.GetFiles(directory,pattern,SearchOption.TopDirectoryOnly).Where(file=>!names.Contains(Path.GetFileName(file))))
                complete&=Try(()=>File.Delete(added));
        }
        // The backup is kept when something could not be put back.
        if(complete)Dispose();
        return complete;
    }

    public void Dispose()=>Try(()=>{if(Directory.Exists(root))Directory.Delete(root,true);});

    private static bool Try(Action action)
    {
        try{action();return true;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Media edit snapshot: {ex.Message}");return false;
        }
    }
}
