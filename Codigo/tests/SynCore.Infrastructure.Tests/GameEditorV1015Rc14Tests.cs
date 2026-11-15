using System.Windows.Media.Imaging;
using SynCore.App.Services;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GameEditorV1015Rc14Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact]
    public async Task PreviewCacheReusesTheDecodedBitmapAndBoundsItsResolution()
    {
        var source=Path.Combine(Codigo,"Assets","Console","Backgrounds","console-default.png");var root=Path.Combine(Path.GetTempPath(),"GameSyncHub-Rc14-"+Guid.NewGuid().ToString("N"));var request=new VisualPreviewCacheRequest(Guid.NewGuid(),VisualAssetLogicalType.Cover,"rc14",source,source);
        try{var cache=new PersistentVisualPreviewStore(root,(uri,ct)=>throw new InvalidOperationException());var first=await cache.LoadAsync(request,VisualPreviewVariant.Preview);var second=await cache.LoadAsync(request,VisualPreviewVariant.Preview);Assert.NotNull(first);Assert.Same(first,second);var bitmap=Assert.IsAssignableFrom<BitmapSource>(first);Assert.True(bitmap.IsFrozen);Assert.True(bitmap.PixelWidth<=VisualPreviewImageCache.DecodePixelWidth);Assert.Equal(48,VisualPreviewImageCache.MaxMemoryEntries);Assert.True(VisualPreviewImageCache.MaxMemoryBytes<=128L*1024*1024);}finally{try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
    }

    [Fact]
    public void ConsoleAndDesktopSelectorsShareAsyncPreloadAndCacheHits()
    {
        foreach(var name in new[]{"ConsoleGameEditorOverlay.xaml.cs","VisualCandidatePickerWindow.xaml.cs"})
        {
            var source=AppFile(name);Assert.Contains("VisualPreviewImageCache.PreloadAsync",source);Assert.Contains("VisualPreviewImageCache.TryGet",source);Assert.Contains("VisualPreviewImageCache.LoadAsync",source);Assert.Contains("Cargando vista previa",source);
        }
        var cache=AppFile(Path.Combine("Services","VisualPreviewImageCache.cs"));Assert.Contains("MaxDegreeOfParallelism=4",cache);Assert.Contains("DecodePixelWidth=1200",cache);Assert.Contains("ProductIdentity.InternalProductKey,\"Cache\",\"Visuals\"",cache);Assert.Contains("MaxMemoryEntries",cache);Assert.Contains("Prune()",cache);
    }

    [Fact]
    public void DesktopEditorUsesThreeStableTabsOverOneSharedModel()
    {
        var xaml=AppFile("GameEditorWindow.xaml");var code=AppFile("GameEditorWindow.xaml.cs");
        Assert.Contains("x:Name=\"EditorTabHost\"",xaml);Assert.Contains("Content=\"INFORMACIÓN\"",xaml);Assert.Contains("Content=\"MULTIMEDIA\"",xaml);Assert.Contains("Content=\"OPCIONES\"",xaml);Assert.Contains("Width=\"880\" Height=\"804\"",xaml);Assert.DoesNotContain("SizeToContent",xaml);
        Assert.Equal(1,Count(xaml,"Content=\"Cancelar\""));Assert.Equal(1,Count(xaml,"Content=\"Guardar\""));Assert.Contains("DataContext=model",code);Assert.Equal(1,Count(code,"model=new(game,installation)"));
    }

    [Fact]
    public void DesktopTabsKeepExistingFieldsMultimediaAndOptions()
    {
        var xaml=AppFile("GameEditorWindow.xaml");var information=Between(xaml,"x:Name=\"InformationTabContent\"","x:Name=\"MultimediaTabContent\"");var multimedia=Between(xaml,"x:Name=\"MultimediaTabContent\"","x:Name=\"OptionsTabContent\"");var options=xaml[xaml.IndexOf("x:Name=\"OptionsTabContent\"",StringComparison.Ordinal)..];
        foreach(var label in new[]{"Nombre *","Launcher","Ejecutable detectado","URI / protocolo","Argumentos","Descripción","Desarrollador","Editor"})Assert.Contains($"Text=\"{label}\"",information);
        foreach(var label in new[]{"Portada","Fondo","Logo","Icono"})Assert.Contains($"Text=\"{label}\"",multimedia);Assert.Contains("SearchNewImagesButton",multimedia);
        Assert.Contains("Content=\"Favorito\"",options);Assert.Contains("Content=\"Instalado en este equipo\"",options);Assert.Contains("Content=\"Forzar Anti-UAC si Windows no lo detecta\"",options);
    }

    private static int Count(string value,string token){var count=0;var index=0;while((index=value.IndexOf(token,index,StringComparison.Ordinal))>=0){count++;index+=token.Length;}return count;}
    private static string Between(string value,string start,string end){var first=value.IndexOf(start,StringComparison.Ordinal);var last=value.IndexOf(end,first+start.Length,StringComparison.Ordinal);Assert.True(first>=0&&last>first);return value[first..last];}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
