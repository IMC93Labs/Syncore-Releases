using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ThemedDialogLayoutTests
{
    private sealed class NoTheme:IWindowThemeService{public void Attach(Window window){}}

    [Theory]
    [InlineData(ThemedDialogWindow.ThreeChoiceWidth,"Seleccionar EXE/LNK","No está instalado todavía","Cancelar")]
    [InlineData(520d,"Una acción principal bastante larga","Otra alternativa también larga","Cancelar sin hacer cambios")]
    public void EveryActionStaysInsideTheDialog(double width,string accept,string cancel,string extra)=>WpfTestHost.Run(()=>
    {
        var constructor=typeof(ThemedDialogWindow).GetConstructors(BindingFlags.NonPublic|BindingFlags.Instance).Single();
        var arguments=constructor.GetParameters().Select((_,index)=>index switch{0=>(object)"Configurar en este equipo",1=>"Texto de prueba",2=>true,3=>new NoTheme(),4=>accept,5=>cancel,6=>true,_=>false}).ToArray();
        var window=(ThemedDialogWindow)constructor.Invoke(arguments);
        var third=(Button)window.FindName("ExtraButton");third.Content=extra;third.Visibility=Visibility.Visible;
        window.Width=width;window.Left=-10000;window.ShowActivated=false;
        try
        {
            window.Show();window.UpdateLayout();
            foreach(var name in new[]{"ExtraButton","CancelButton","AcceptButton"})
            {
                var button=(Button)window.FindName(name);var at=button.TransformToAncestor(window).Transform(new Point());
                Assert.True(at.X>=0&&at.X+button.ActualWidth<=window.ActualWidth,$"{name} fuera: {at.X:0}+{button.ActualWidth:0} de {window.ActualWidth:0}");
                Assert.True(at.Y+button.ActualHeight<=window.ActualHeight,$"{name} recortado por abajo");
            }
        }
        finally{window.Close();}
    });
}
