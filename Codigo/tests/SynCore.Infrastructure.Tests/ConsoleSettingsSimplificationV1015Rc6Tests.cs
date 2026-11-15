using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleSettingsSimplificationV1015Rc6Tests
{
    [Fact]
    public void ConsoleExposesNineCompactCategoriesIncludingOsd()
    {
        var viewModel=AppFile("ConsoleShellViewModel.cs");var categories=Slice(viewModel,"BuildCategories()=>[","private static ConsoleSettingsCategory");
        Assert.Equal(9,Count(categories,"Category(\""));
        foreach(var title in new[]{"GENERAL","APARIENCIA","OSD DE RENDIMIENTO","SONIDO","MANDOS","BIBLIOTECA Y PRESENTACIÓN","NUBE Y PARTIDAS","ACCESIBILIDAD","SISTEMA Y ACERCA DE"})Assert.Contains($"\"{title}\"",categories);
        foreach(var removed in new[]{"Category(\"Sound\"","Category(\"Controller\"","Category(\"Library\"","Category(\"Notifications\"","Category(\"Scraper\"","Category(\"System\"","Category(\"About\""})Assert.DoesNotContain(removed,categories);
    }

    [Fact]
    public void OnlyFunctionalSettingsRemainVisibleAndDuplicatesAreMerged()
    {
        var viewModel=AppFile("ConsoleShellViewModel.cs");var settings=Slice(viewModel,"private void BuildSettings()","private async Task CheckNowAsync()");
        foreach(var hidden in new[]{"Recordar última pantalla","Confirmar antes de cerrar","Minimizar al lanzar","Volver al cerrar el juego","Pantalla completa","Ventana sin bordes","Monitor preferido","Resolución automática","Áreas seguras para televisión","Alto contraste","Sonido de notificaciones","Iconos de mando","Vibración de interfaz","Intensidad de vibración","Mando preferido","Orden predeterminado","Mostrar recientes","Mostrar favoritos","Ocultar juegos sin instalación","Juegos visibles","Fondo predeterminado si falta imagen","Mostrar tiempo jugado","Mostrar última sesión","Mostrar estado de partida","Trabajar sin conexión","Duración","Avisar al terminar una sincronización","Avisar sin conexión","Avisar de conflictos","Avisar de partidas pendientes","No molestar durante los juegos","Texto grande","Reducir transparencias","Confirmaciones más largas","Paleta de color"})Assert.DoesNotContain($"\"{hidden}\"",settings);
        Assert.Equal(1,Count(settings,"\"Usar fondo del juego\""));Assert.Equal(1,Count(settings,"\"Reducir animaciones\""));Assert.Equal(1,Count(settings,"\"Mostrar ayuda de controles\""));
        Assert.DoesNotContain("\"Mostrar ayuda inferior\"",settings);Assert.DoesNotContain("\"Mantener ayuda visible\"",settings);Assert.DoesNotContain("Choice(\"Animaciones\"",settings);
    }

    [Fact]
    public void DirectRowsRemainGamepadActivatableWithoutAnAdvancedSubmenu()
    {
        var viewModel=AppFile("ConsoleShellViewModel.cs");var view=AppFile("ConsoleShellView.xaml");var viewCode=AppFile("ConsoleShellView.xaml.cs");
        Assert.DoesNotContain("Action(\"Avanzado\"",viewModel);Assert.DoesNotContain("expandedSettings",viewModel);
        Assert.Contains("Visibility=\"{Binding IsAction,Converter={StaticResource Visible}}\"",view);Assert.Contains("FindVisualChildren<Button>(container)",viewCode);Assert.Contains("FocusListItem(SettingsOptionsList",viewCode);
    }

    [Theory]
    [InlineData(false,true,false)]
    [InlineData(true,false,false)]
    [InlineData(true,true,true)]
    public async Task LegacyControlHelpValuesBecomeOneCanonicalPreference(bool lower,bool keep,bool expected)
    {
        var settings=new MemorySettings();await settings.SetAsync(ConsolePreferencesService.Key,$"{{\"SchemaVersion\":10,\"ShowCommandBar\":{lower.ToString().ToLowerInvariant()},\"KeepControlHelpVisible\":{keep.ToString().ToLowerInvariant()}}}");
        var value=await new ConsolePreferencesService(settings).LoadAsync();Assert.Equal(expected,value.ShowCommandBar);Assert.Equal(expected,value.KeepControlHelpVisible);Assert.Equal(14,value.SchemaVersion);
    }

    [Theory]
    [InlineData(false,"Desactivadas",true)]
    [InlineData(false,"Reducidas",true)]
    [InlineData(true,"Completas",true)]
    [InlineData(false,"Completas",false)]
    public async Task LegacyAnimationValuesBecomeOneCanonicalPreference(bool reduce,string animations,bool expected)
    {
        var settings=new MemorySettings();await settings.SetAsync(ConsolePreferencesService.Key,$"{{\"SchemaVersion\":10,\"ReduceAnimations\":{reduce.ToString().ToLowerInvariant()},\"Animations\":\"{animations}\"}}");
        var value=await new ConsolePreferencesService(settings).LoadAsync();Assert.Equal(expected,value.ReduceAnimations);Assert.Equal(expected?"Reducidas":"Completas",value.Animations);
    }

    [Fact]
    public async Task ResettingConsolePreferencesDoesNotDeleteProtectedProviderKeys()
    {
        var root=Path.Combine(Path.GetTempPath(),"gsh-rc6-settings-"+Guid.NewGuid().ToString("N"));try
        {
            var paths=new AppPaths(false,localAppDataOverride:root);var steamGrid=new SteamGridDbCredentialStore(paths);var gamesDb=new TheGamesDbCredentialStore(paths);
            await steamGrid.SaveAsync("steam-grid-secret");await gamesDb.SaveAsync("games-db-secret");await new ConsolePreferencesService(new MemorySettings()).ResetAsync();
            Assert.Equal("steam-grid-secret",await steamGrid.LoadAsync());Assert.Equal("games-db-secret",await gamesDb.LoadAsync());
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public void ProvidersAndResetRemainInTheirSafeScopes()
    {
        var xaml=AppFile("ConsoleShellView.xaml");var providers=AppFile("ScraperMultimediaSettingsView.xaml");var window=AppFile("ConsoleShellWindow.xaml.cs");
        Assert.Contains("Binding IsScraperSettings",xaml);Assert.Contains("TheGamesDB",providers);Assert.Contains("SteamGridDB",providers);Assert.Contains("PasswordBox",providers);
        var shell=AppFile("ConsoleShellWindow.xaml");Assert.DoesNotContain("Grid.Row=\"1\" Command=\"{Binding ResetPreferencesCommand}\"",xaml);Assert.Contains("ResetPreferencesConfirmationRequested",window);Assert.Contains("ResetPreferencesOverlay",shell);Assert.Contains("claves API protegidas",shell);
    }

    [Fact]
    public void Rc5PreferenceHydrationStillPrecedesTheFirstConsoleRender()
    {
        var service=AppFile(Path.Combine("Services","ConsoleShellService.cs"));var viewModel=AppFile("ConsoleShellViewModel.cs");
        Assert.Contains("Preferences=await preferences.LoadAsync(ct);initialized=true",service);Assert.Contains("await shell.EnterAsync()",viewModel);Assert.Contains("private Task? entryInitialization",viewModel);
    }

    private static int Count(string value,string token){var count=0;for(var index=0;(index=value.IndexOf(token,index,StringComparison.Ordinal))>=0;index+=token.Length)count++;return count;}
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string Slice(string value,string start,string end){var from=value.IndexOf(start,StringComparison.Ordinal);var to=value.IndexOf(end,from,StringComparison.Ordinal);Assert.True(from>=0&&to>from);return value[from..to];}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string> values=[];
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
    }
}
