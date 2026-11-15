using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Data;
namespace SynCore.App.Services;
// A selection is provisional until the user confirms; opening never writes preferences.
internal sealed class ConsoleChoiceInteraction
{
 private static readonly ConditionalWeakTable<ComboBox,ConsoleChoiceInteraction> instances=new();
 private readonly ComboBox combo;private readonly Action<int> commit;private int original;private bool cancel,ending,active;
 private ConsoleChoiceInteraction(ComboBox combo,Action<int> commit){this.combo=combo;this.commit=commit;combo.DropDownOpened+=(_,_)=>{if(!active){original=combo.SelectedIndex;cancel=false;active=true;}};combo.DropDownClosed+=(_,_)=>Finish();combo.PreviewKeyDown+=(_,e)=>{if(!combo.IsDropDownOpen)return;if(e.Key is Key.Escape){Cancel();e.Handled=true;}else if(e.Key is Key.Enter or Key.Space){Commit();e.Handled=true;}else if(e.Key is Key.Up or Key.Down){Move(e.Key==Key.Up?-1:1);e.Handled=true;}};combo.Unloaded+=(_,_)=>Cancel();}
 internal static ConsoleChoiceInteraction Attach(ComboBox combo,Action<int>? commit=null)=>instances.GetValue(combo,c=>new(c,commit??(_=>c.GetBindingExpression(ComboBox.SelectedItemProperty)?.UpdateSource())));
 internal void Open(){if(combo.IsEnabled&&combo.Items.Count>0){original=combo.SelectedIndex;cancel=false;active=true;combo.IsDropDownOpen=true;}}
 internal void Move(int delta){if(combo.Items.Count>0){combo.SelectedIndex=(Math.Max(0,combo.SelectedIndex)+delta+combo.Items.Count)%combo.Items.Count;if(combo.ItemContainerGenerator.ContainerFromIndex(combo.SelectedIndex) is ComboBoxItem item)item.BringIntoView();}}
 internal void Commit(){if(!active)return;combo.IsDropDownOpen=false;Finish();}
 internal void Cancel(){if(!active)return;cancel=true;combo.SelectedIndex=original;combo.IsDropDownOpen=false;Finish();}
 private void Finish(){if(ending||!active)return;ending=true;active=false;try{if(!cancel&&combo.SelectedIndex>=0)commit(combo.SelectedIndex);}finally{ending=false;}}
}
