using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class PcCloudDetailsLayoutTests
{
    [Theory]
    [InlineData(960,640,1.0)]
    [InlineData(1180,760,1.25)]
    [InlineData(1440,900,1.5)]
    public void DetailsCanScrollToLastGameAndIndicatorHasOneFittedBorder(double width,double height,double scale)=>WpfTestHost.Run(()=>
    {
        var vm=new MainViewModel(true);vm.CloudGames.Clear();
        for(var i=0;i<18;i++)vm.CloudGames.Add(new(Guid.NewGuid(),$"Juego ficticio {i+1}","Falta vincular el ejecutable","Partida local protegida","Nube resiliente activa","Motor resiliente activo","Falta localizar el juego",false,true,false,false,null,null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.ResilientActive){StatusDetails="Juego no vinculado en este equipo; no es un error de transferencia."});
        var window=new MainWindow(vm,true){Width=width,Height=height};
        try
        {
            ((FrameworkElement)window.Content).LayoutTransform=new ScaleTransform(scale,scale);
            vm.CurrentPage="Sync";window.Show();window.UpdateLayout();
            var scroll=Assert.IsType<ScrollViewer>(window.FindName("SyncContentScroll"));
            Assert.Equal(ScrollBarVisibility.Auto,scroll.VerticalScrollBarVisibility);
            Assert.True(scroll.ViewportHeight>0);Assert.True(scroll.ScrollableHeight>0);
            scroll.ScrollToBottom();window.UpdateLayout();Assert.True(scroll.VerticalOffset>0);
            Assert.InRange(scroll.ScrollableHeight-scroll.VerticalOffset,0,1);
            var button=Assert.IsType<Button>(window.FindName("PcCloudDetailsButton"));
            Assert.Null(button.FocusVisualStyle);Assert.Equal(new Thickness(1),button.BorderThickness);
            Assert.Equal(HorizontalAlignment.Stretch,button.HorizontalAlignment);
            var chrome=Assert.IsType<Border>(button.Template.FindName("StatusChrome",button));
            Assert.Equal(new CornerRadius(10),chrome.CornerRadius);
            var label=Assert.IsType<TextBlock>(window.FindName("PcCloudSummary"));
            var point=label.TranslatePoint(new Point(),chrome);
            Assert.True(point.Y>=button.Padding.Top);
            Assert.True(point.Y+label.ActualHeight<=chrome.ActualHeight-button.Padding.Bottom+1);
            vm.CurrentPage="Library";window.UpdateLayout();Assert.Equal(Visibility.Collapsed,scroll.Visibility);
        }
        finally{window.Close();}
    });
    [Theory] [InlineData(1100,1d)] [InlineData(1500,1.5d)]
    public void ConnectedAccountIsVisibleInCloudAndSettings(double width,double scale)=>WpfTestHost.Run(()=>
    {
        var vm=new MainViewModel(true);
        typeof(MainViewModel).GetProperty(nameof(MainViewModel.GoogleDriveStatus))!.SetValue(vm,new GoogleDriveAccountStatus(GoogleDriveConnectionState.Connected,"Raíz verificada",EmailAddress:"cuenta.ficticia@example.test"));
        var window=new MainWindow(vm,true){Width=width,Height=900};
        try
        {
            ((FrameworkElement)window.Content).LayoutTransform=new ScaleTransform(scale,scale);window.Show();
            var storage=Assert.IsType<TextBlock>(window.FindName("PcStorageAccount"));
            Assert.Equal("cuenta.ficticia@example.test",storage.Text);Assert.Equal(Visibility.Visible,storage.Visibility);
            Assert.Equal(TextWrapping.Wrap,storage.TextWrapping);Assert.NotNull(storage.GetBindingExpression(TextBlock.TextProperty));
            foreach(var page in new[]{"Sync","Settings"})
            {
                vm.CurrentPage=page;window.UpdateLayout();
                var label=Assert.IsType<TextBlock>(window.FindName(page=="Sync"?"SyncDriveAccount":"SettingsDriveAccount"));
                Assert.Contains("cuenta.ficticia@example.test",label.Text);Assert.Equal(TextWrapping.Wrap,label.TextWrapping);
                Assert.NotNull(label.GetBindingExpression(TextBlock.TextProperty));
            }
        }
        finally{window.Close();}
    });

}
