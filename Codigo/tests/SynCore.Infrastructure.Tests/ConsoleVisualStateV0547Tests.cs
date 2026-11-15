using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleVisualStateV0547Tests
{
    [Fact]
    public void ConsoleSyncNotificationUsesTimedCompletionMessage()
    {
        var code=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","ConsoleShellViewModel.cs"));
        Assert.Contains("SetNotification(CloudStatus,TimeSpan.FromSeconds(4))",code);
        Assert.Contains("notificationDelay",code);
    }

    

    

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
}
