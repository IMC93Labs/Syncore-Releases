using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.ComponentModel;
using SynCore.App;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ConsoleChoiceInteractionTests
{
 [Fact] public void BrowsingAndCancelNeverApplyWhileConfirmationAppliesOnce()=>WpfTestHost.Run(()=>
 {
  var writes=new List<int>();var c=new ComboBox{ItemsSource=new[]{"Uno","Dos","Tres"},SelectedIndex=0};var window=new Window{Content=c,Width=400,Height=400,ShowActivated=false,ShowInTaskbar=false,Left=-10000};try{window.Show();var edit=ConsoleChoiceInteraction.Attach(c,writes.Add);edit.Open();edit.Move(-1);Assert.Equal(2,c.SelectedIndex);Assert.Empty(writes);edit.Move(1);Assert.Equal(0,c.SelectedIndex);edit.Move(1);edit.Cancel();Assert.Equal(0,c.SelectedIndex);Assert.Empty(writes);edit.Open();edit.Move(1);edit.Commit();Assert.Equal(new[]{1},writes);Assert.False(c.IsDropDownOpen);}finally{window.Close();}
 });
 [Fact] public void SettingsBindingPublishesOnlyOnConfirm()=>WpfTestHost.Run(()=>
 {
  var m=new ChoiceModel();var c=new ComboBox{ItemsSource=new[]{"Uno","Dos","Tres"},DataContext=m};c.SetBinding(ComboBox.SelectedItemProperty,new Binding(nameof(ChoiceModel.Value)){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.Explicit});var window=new Window{Content=c,Width=400,Height=400,ShowActivated=false,ShowInTaskbar=false,Left=-10000};try{window.Show();var edit=ConsoleChoiceInteraction.Attach(c);edit.Open();edit.Move(1);Assert.Equal("Uno",m.Value);edit.Cancel();Assert.Equal("Uno",m.Value);Assert.Equal("Uno",c.SelectedItem);edit.Open();edit.Move(1);edit.Commit();Assert.Equal("Dos",m.Value);Assert.Equal(1,m.Writes);}finally{window.Close();}
 });
 [Fact] public void SettingsAndPanelNavigationWrapBothWays()=>WpfTestHost.Run(()=>
 {
  var nav=new ConsoleFullNavigation();nav.Restore(ConsoleNavigationSurface.SettingsOptions,0);nav.Move(ConsoleAction.Up,3,4);Assert.Equal(3,nav.Index);nav.Move(ConsoleAction.Down,3,4);Assert.Equal(0,nav.Index);
  var v=new ControlCenterView();v.BeginNavigation();v.Navigate(ControlCenterNavigation.Up);Assert.Equal("section-3",v.FocusedQuickKey);v.Navigate(ControlCenterNavigation.Down);Assert.Equal("section-0",v.FocusedQuickKey);
 });
 private sealed class ChoiceModel{private string value="Uno";public int Writes;public string Value{get=>value;set{this.value=value;Writes++;}}}
}
