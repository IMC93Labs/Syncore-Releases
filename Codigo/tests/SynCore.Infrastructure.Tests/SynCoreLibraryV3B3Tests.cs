using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreLibraryV3B3Tests
{
    [Fact] public void LibraryPreservesCollectionSearchFiltersSortAndActions()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
        var xaml=File.ReadAllText(Path.Combine(root,"MainWindow.xaml"));
        foreach(var binding in new[]{"ItemsSource=\"{Binding LibraryGames}\"","SearchText,UpdateSourceTrigger=PropertyChanged","ItemsSource=\"{Binding LibraryFilterOptions}\"","SelectedItem=\"{Binding LibraryFilter,Mode=TwoWay}\"","SelectedValue=\"{Binding LibrarySort,Mode=TwoWay}\"","Tag=\"Modificados\"","Tag=\"Creados\"","ImagePath","VisualOpacity","PrimaryActionText","CanPlay","IsLaunchIdle","SaveHealthRepairText","HasRemoteRepairPending"})Assert.Contains(binding,xaml);
        foreach(var action in new[]{"PlayGame_Click","GameCopies_Click","ViewGame_Click","EditGame_Click","LocateExecutable_Click","CreateProtectedShortcut_Click","RemoveGame_Click","RepairSynchronization_Click","RepairSaveHealthCommand","CheckSaveHealthCommand","RepairAllSafeSaveHealthCommand","AddManualFile_Click"})Assert.Contains(action,xaml);
        Assert.Contains("CommandParameter=\"Library\"",xaml);
        Assert.Contains("<ListBox.ItemContainerStyle><Style TargetType=\"ListBoxItem\" BasedOn=\"{StaticResource SynCore.LibraryItem}\"",xaml);
        Assert.Contains("IsSaveHealthNotificationVisible",xaml);
        Assert.Contains("Content=\"Corregir problemas\"",xaml);
        Assert.Contains("ShowSaveHealthNotification(showFeedback)",File.ReadAllText(Path.Combine(root,"MainViewModel.cs")));
    }

    
}
