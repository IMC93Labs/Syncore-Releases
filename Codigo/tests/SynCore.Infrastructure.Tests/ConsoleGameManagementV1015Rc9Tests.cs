using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleGameManagementV1015Rc9Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact]
    public void MenuIsIntegratedAndContainsOnlyTheThreeRequestedActions()
    {
        var xaml=AppFile("ConsoleShellView.xaml");var menu=Slice(xaml,"x:Name=\"GameActionsOverlay\"","x:Name=\"CloudPanel\"");
        Assert.Contains("Editar",menu);Assert.Contains("HideRestoreGameText",menu);Assert.Contains("Eliminar de SYNCORE",menu);
        var viewModel=AppFile("ConsoleShellViewModel.cs");Assert.Contains("IsDisplayedGameHidden?\"Volver a mostrar\":\"Ocultar juego\"",viewModel);
        foreach(var removed in new[]{"Detalles","Copias","Localizar ejecutable","Quitar de la biblioteca"})Assert.DoesNotContain($"Content=\"{removed}\"",menu);
        Assert.DoesNotContain("<Rectangle Fill=\"{DynamicResource ConsoleThemeOverlayBrush}\"",menu);Assert.Contains("Width=\"660\" Height=\"330\"",menu);
    }

    [Fact]
    public async Task HiddenGamesPersistLocallyAndAreFilteredUnlessAdvancedSettingIsEnabled()
    {
        var hiddenId=Guid.NewGuid();var visibleId=Guid.NewGuid();var settings=new MemorySettings();var service=new ConsolePreferencesService(settings);var preferences=new ConsolePreferences{HiddenGameIds=[hiddenId],ShowHiddenGames=false};await service.SaveAsync(preferences);
        var restored=await service.LoadAsync();var games=new[]{Item(hiddenId,"Oculto"),Item(visibleId,"Visible")};
        Assert.Equal(14,restored.SchemaVersion);Assert.Contains(hiddenId,restored.HiddenGameIds);Assert.Single(ConsoleShellViewModel.VisibleGames(games,restored.HiddenGameIds,false));Assert.Equal(2,ConsoleShellViewModel.VisibleGames(games,restored.HiddenGameIds,true).Count());
    }

    [Fact]
    public void HideAndRemoveAreDifferentStatesAndHiddenBadgeIsVisibleOnlyWhenRequested()
    {
        var game=new Game{Id=Guid.NewGuid(),Name="Juego"};var item=new ConsoleCarouselItem(new LibraryGameItem(game,null),false,false,true);
        Assert.True(item.IsHidden);Assert.False(game.IsRemovedFromLibrary);
        var card=AppFile("ConsoleGameCard.xaml");Assert.Contains("IsHidden",card);Assert.Contains("Text=\"Oculto\"",card);
    }

    [Fact]
    public void RemovalUsesLibraryOnlyPathAndNativeSafeConfirmation()
    {
        var main=AppFile("MainViewModel.cs");var safe=Slice(main,"internal Task RemoveFromLibraryOnlyAsync","public Task<Game?> FindRestorableGameAsync");var window=AppFile("ConsoleShellWindow.xaml.cs");var xaml=AppFile("ConsoleShellWindow.xaml");
        Assert.Contains("RemoveNormallyAsync(gameId)",safe);Assert.DoesNotContain("remoteGameDeletion",safe);Assert.DoesNotContain("antiUac",safe);
        Assert.Contains("RemoveFromLibraryWithOptionsAsync(item,this)",window);Assert.Contains("RemoveGameCancelButton.Focus()",window);Assert.Contains("RemoveFromLibraryOnlyAsync",window);Assert.Contains("action==ConsoleAction.Back",Slice(window,"private void HandleRemoveGameOverlayAction","private async void Source_SessionCompleted"));Assert.DoesNotContain("source.RemoveFromLibraryCommand.Execute(item)",window);Assert.DoesNotContain("Task.Delay(250)",window);
        Assert.Contains("El juego seguirá instalado en tu PC y sus partidas no se eliminarán",xaml);Assert.Contains("Content=\"Cancelar\"",xaml);Assert.Contains("Content=\"Eliminar de GSH\"",xaml);
    }

    [Fact]
    public void EmptyCarouselAndNearestSelectionAreHandledWithoutSyntheticEntries()
    {
        var viewModel=AppFile("ConsoleShellViewModel.cs");var restore=Slice(viewModel,"private void RestoreCarouselSelection","private void ApplyHiddenVisibility");
        Assert.Contains("CarouselItems.Count==0?null",restore);Assert.Contains("Math.Clamp(previousIndex,0,CarouselItems.Count-1)",restore);Assert.DoesNotContain("new ConsoleCarouselItem(null",viewModel);
    }

    private static LibraryGameItem Item(Guid id,string name)=>new(new Game{Id=id,Name=name},null);
    private static string Slice(string value,string start,string end){var a=value.IndexOf(start,StringComparison.Ordinal);var b=value.IndexOf(end,a+start.Length,StringComparison.Ordinal);Assert.True(a>=0&&b>a);return value[a..b];}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string? value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
    }
}
