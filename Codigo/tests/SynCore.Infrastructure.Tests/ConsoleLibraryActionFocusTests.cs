using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SynCore.App;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ConsoleLibraryActionFocusTests
{
    [Theory][InlineData(false)][InlineData(true)] public void BooleanControllerFocusHighlightsAndClearsTheActualChrome(bool more)=>WpfTestHost.Run(()=>
    {
        var details=new ConsoleGameDetails();
        var button=more?details.MoreAction:details.PlayAction;
        button.Tag=false;
        button.Resources["ConsoleVisualFocusBrush"]=new SolidColorBrush(Colors.Lime);
        button.ApplyTemplate();
        var chrome=(Border)button.Template.FindName("ActionChrome",button);
        var idle=((SolidColorBrush)chrome.Background).Color;
        button.Tag=true;
        Assert.Equal(Color.FromArgb(240,55,85,47),((SolidColorBrush)chrome.Background).Color);
        Assert.Equal(Colors.Lime,((SolidColorBrush)chrome.BorderBrush).Color);
        Assert.Equal(Color.FromRgb(244,248,245),((SolidColorBrush)button.Foreground).Color);
        button.Tag=false;
        Assert.Equal(idle,((SolidColorBrush)chrome.Background).Color);
    });
}
