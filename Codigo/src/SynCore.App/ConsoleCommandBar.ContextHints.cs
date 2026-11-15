using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using SynCore.App.Services;

namespace SynCore.App;
public partial class ConsoleCommandBar
{
    // The wizard reuses the console capsules, glyphs and input-device bindings.
    internal void SetContextHints(params (ConsoleAction Action,string Label)[] commands)
    {
        Height=double.NaN;Margin=new(0,10,0,0);
        var frame=(Border)Content;var root=new Grid();frame.Child=root;
        foreach(var controller in new[]{false,true})
        {
            var panel=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center};
            var style=new Style(typeof(WrapPanel));style.Setters.Add(new Setter(VisibilityProperty,controller?Visibility.Collapsed:Visibility.Visible));
            var trigger=new DataTrigger{Binding=new Binding("IsControllerInput"),Value=true};trigger.Setters.Add(new Setter(VisibilityProperty,controller?Visibility.Visible:Visibility.Collapsed));style.Triggers.Add(trigger);panel.Style=style;root.Children.Add(panel);
            foreach(var (action,label) in commands)
            {
                var group=new StackPanel{Style=(Style)FindResource("LegendGroup")};var pair=action is ConsoleAction.PreviousPage or ConsoleAction.Home;
                var glyph=action==ConsoleAction.None?(controller?"D-PAD":"← ↑ ↓ →"):pair?(controller?(action==ConsoleAction.Home?"LT/RT":"LB/RB"):(action==ConsoleAction.Home?"HOME/END":"PGUP/PGDN")):controller?ConsoleInputBindings.ControllerGlyph(action,ConsoleControllerFamily.XboxXInput):ConsoleInputBindings.For(action).KeyboardGlyph;
                var key=new Border{Style=(Style)FindResource(controller?(pair||action is ConsoleAction.None or ConsoleAction.Menu?"XboxSystemCapsule":"XboxCapsule"):"KeyCapsule")};
                var text=new TextBlock{Text=glyph,FontSize=18,FontWeight=FontWeights.Bold,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};text.SetResourceReference(TextBlock.ForegroundProperty,"ConsoleVisualTextPrimaryBrush");
                var binding=action switch{ConsoleAction.Accept=>"ControllerAcceptGlyph",ConsoleAction.Back=>"ControllerBackGlyph",ConsoleAction.Copies=>"ControllerCopiesGlyph",ConsoleAction.Details=>"ControllerDetailsGlyph",ConsoleAction.Menu=>"ControllerMenuGlyph",_=>null};
                if(controller&&binding is not null)text.SetBinding(TextBlock.TextProperty,new Binding(binding){FallbackValue=glyph});
                if(controller&&action is ConsoleAction.Accept or ConsoleAction.Back or ConsoleAction.Copies)key.SetResourceReference(Border.BackgroundProperty,action==ConsoleAction.Accept?"ConsoleVisualSuccessBrush":action==ConsoleAction.Back?"ConsoleVisualDangerBrush":"ConsoleVisualFocusBrush");
                key.Child=text;group.Children.Add(key);group.Children.Add(new TextBlock{Text=label,FontSize=18,Style=(Style)FindResource("LegendText")});panel.Children.Add(group);
            }
        }
    }
}
