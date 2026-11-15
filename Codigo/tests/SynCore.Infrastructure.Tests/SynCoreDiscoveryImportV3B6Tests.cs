using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreDiscoveryImportV3B6Tests
{
    [Fact] public void DiscoveryAndImportPreserveCollectionsCommandsStatesAndWizardBoundary()
    {
        var root=AppRoot();var view=File.ReadAllText(Path.Combine(root,"MainWindow.xaml"));var code=File.ReadAllText(Path.Combine(root,"MainViewModel.cs"));var wizard=File.ReadAllText(Path.Combine(root,"AddGameWizardWindow.xaml"));
        foreach(var value in new[]{"x:Name=\"DiscoveryPage\"","ItemsSource=\"{Binding Candidates}\"","IsChecked=\"{Binding IsSelected}\"","IsAlreadyRegistered","ImportCandidatesCommand","CancelAnalysisCommand","DiscoveryProgress","DiscoveryEmptyState","x:Name=\"LegacyImportPage\"","ItemsSource=\"{Binding LegacyChoices}\"","ImportLegacyCommand","SynCore.DiscoveryItem"})Assert.Contains(value,view);
        foreach(var value in new[]{"discovery.AnalyzeAsync","library.ImportCandidatesAsync(reviewed)","legacy.ImportAsync(selected)","DuplicateResolution","GameId=game.Id"})Assert.Contains(value,code);
        Assert.Contains("x:Name=\"CandidatePage\"",wizard);Assert.Contains("SynCore.Card.Elevated",wizard);
    }

    [Fact] public void SyntheticCandidateKeepsIdentitySelectionAndExistingState()
    {
        var id=Guid.NewGuid();var candidate=new GameCandidate{Id=id,SuggestedName="Juego detectado",SourcePath="fixture://game",ResolvedTarget="fixture://game",DetectionSource="Fixture",Kind=LaunchTargetKind.Uri,Confidence=CandidateConfidence.High,IsAlreadyRegistered=true,DuplicateGameId=Guid.NewGuid()};candidate.IsSelected=true;
        Assert.Equal(id,candidate.Id);Assert.True(candidate.IsSelected);Assert.True(candidate.IsAlreadyRegistered);Assert.NotNull(candidate.DuplicateGameId);
    }

    [Fact] public void DiscoveryAndLegacyImportRenderOnSta()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;var model=new MainViewModel(true);var window=new MainWindow(model,true);window.Show();model.AddCandidate(new GameCandidate{SuggestedName="Juego sintético",SourcePath="fixture://game",ResolvedTarget="fixture://game",DetectionSource="Fixture",Kind=LaunchTargetKind.Uri,Confidence=CandidateConfidence.High,IsSelected=true,IsAlreadyRegistered=true,DuplicateGameId=Guid.NewGuid()});window.UpdateLayout();
        Assert.True(((StackPanel)window.FindName("DiscoveryPage")).IsVisible);var results=Assert.IsType<ItemsControl>(window.FindName("DiscoveryResults"));Assert.Single(results.Items);Assert.NotNull(((Button)window.FindName("ImportCandidatesButton")).GetBindingExpression(Button.CommandProperty));
        model.NavigateCommand.Execute("Import");window.UpdateLayout();Assert.True(((StackPanel)window.FindName("LegacyImportPage")).IsVisible);Assert.NotNull(((ItemsControl)window.FindName("LegacyChoiceList")).GetBindingExpression(ItemsControl.ItemsSourceProperty));Assert.NotNull(((Button)window.FindName("ImportLegacyButton")).GetBindingExpression(Button.CommandProperty));window.Close();
    });

    private static string AppRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
    private static void OnSta(Action action)=>WpfTestHost.Run(action);
}
