using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SaveVersionSelectionUiTests
{
    [Theory]
    [InlineData(2,1,false)]
    [InlineData(3,2,false)]
    [InlineData(12,11,false)]
    [InlineData(3,0,true)]
    public void AllVersionsAreDirectlySelectableAndBackCancels(int count,int index,bool cancel)=>WpfTestHost.Run(()=>
    {
        var theme=typeof(SynCore.App.App).GetProperty("WindowTheme",BindingFlags.Static|BindingFlags.NonPublic)!;
        var previous=theme.GetValue(null);theme.SetValue(null,new TestTheme());
        var owner=new Window{Width=1280,Height=900,Left=-10000,ShowInTaskbar=false};owner.Show();
        var options=Enumerable.Range(0,count).Select(i=>new ThemedDialogWindow.VersionOption("version-"+i,"PC "+i,"Fecha y contenido verificados\nSHA-256: "+new string('A',64))).ToArray();
        Exception? failure=null;
        owner.Dispatcher.BeginInvoke(()=>
        {
            var dialog=Application.Current.Windows.OfType<ThemedDialogWindow>().Single();
            try
            {
                var rows=(StackPanel)dialog.FindName("VersionOptions");Assert.Equal(count,rows.Children.Count);
                ((Button)dialog.FindName("CancelButton")).Focus();
                var handle=typeof(ThemedDialogWindow).GetMethod("HandleConsoleAction",BindingFlags.Instance|BindingFlags.NonPublic)!;
                void Send(ConsoleAction action)=>handle.Invoke(dialog,new object[]{action});
                if(cancel){Send(ConsoleAction.Back);return;}
                for(var i=0;i<=index;i++)Send(ConsoleAction.Down);
                Assert.True(((Button)rows.Children[index]).IsKeyboardFocused);
                Send(ConsoleAction.Accept);
            }
            catch(Exception ex){failure=ex;dialog.Close();}
        },DispatcherPriority.ApplicationIdle);
        try
        {
            var selected=ThemedDialogWindow.ShowVersionChoice("Versiones","Elige una partida",options,owner);
            if(failure is not null)throw failure;
            Assert.Equal(cancel?null:options[index].Id,selected);
        }
        finally{theme.SetValue(null,previous);owner.Close();}
    });

    [Fact]
    public void RepairActionIsReachableAndReturnsToTheSelectedProblem()
    {
        var navigation=new ConsoleFullNavigation();navigation.Restore(ConsoleNavigationSurface.CopiesList,1);
        navigation.Move(ConsoleAction.Right,2,3,tertiaryCount:3);
        navigation.Move(ConsoleAction.Down,2,3,tertiaryCount:3);
        Assert.Equal(ConsoleNavigationSurface.CopiesDetails,navigation.Surface);Assert.Equal(1,navigation.Index);
        navigation.Move(ConsoleAction.Left,2,3,tertiaryCount:3);
        Assert.Equal(ConsoleNavigationSurface.CopiesList,navigation.Surface);Assert.Equal(1,navigation.Index);
    }
    private sealed class TestTheme:IWindowThemeService{public void Attach(Window window){} }
}
