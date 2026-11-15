using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class StartupSaveHealthV109Tests
{
    [Fact] public void StartupRefreshesLibraryBeforeApplyingNonDestructiveSaveHealthResults()
    {
        var root=FindCodigo();var viewModel=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainViewModel.cs"));
        Assert.Contains("initialPresentationReady=InitializeAfterFirstFrameAsync()",viewModel);Assert.Contains("private async Task InitializeLibraryAsync(){await EnsureInitialRefreshAsync();try{await PerformSaveHealthCheckAsync(false);}",viewModel);
        Assert.True(viewModel.IndexOf("await EnsureInitialRefreshAsync();try{await PerformSaveHealthCheckAsync(false)",StringComparison.Ordinal)>=0);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
