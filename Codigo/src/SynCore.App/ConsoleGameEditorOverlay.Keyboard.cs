using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SynCore.App;

// The on-screen keyboard also answers to the mouse.
public partial class ConsoleGameEditorOverlay
{
    private bool typedOnPhysicalKeyboard;
    private ListBoxItem? pressedKey;

    private void AllowMouseTyping()
    {
        KeyboardKeys.PreviewMouseLeftButtonDown+=(_,e)=>pressedKey=KeyAt(e.OriginalSource as DependencyObject);
        // A key is typed when the click starts and ends on it, so the click that opened the keyboard types nothing.
        KeyboardKeys.PreviewMouseLeftButtonUp+=(_,e)=>
        {
            var key=KeyAt(e.OriginalSource as DependencyObject);var pressed=pressedKey;pressedKey=null;
            if(key is not null&&ReferenceEquals(key,pressed))ClickKeyboardKey(key.Content?.ToString());
        };
    }

    internal void ClickKeyboardKey(string? key)
    {
        if(!IsKeyboardOpen||key is null)return;
        typedOnPhysicalKeyboard=false;KeyboardKeys.SelectedItem=key;PressKeyboardKey(key);
    }

    private static ListBoxItem? KeyAt(DependencyObject? node)
    {
        while(node is not null and not ListBoxItem)node=node is Visual?VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node);
        return node as ListBoxItem;
    }

    /// <summary>Gives the keyboard its highlighted key back after the window was left and entered again.</summary>
    internal void RestoreKeyboardFocus(){if(IsKeyboardOpen&&!KeyboardKeys.IsKeyboardFocusWithin&&!KeyboardText.IsKeyboardFocusWithin)FocusKeyboard();}
}
