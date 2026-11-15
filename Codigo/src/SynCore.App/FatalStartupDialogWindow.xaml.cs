using System.Windows;

namespace SynCore.App;

public partial class FatalStartupDialogWindow:Window
{
    internal FatalStartupDialogWindow(Exception exception)
    {
        InitializeComponent();Title="SYNCORE — Error de inicio";TitleText.Text=Title;MessageText.Text=$"SYNCORE no pudo iniciar.\n\n{exception.Message}";
    }
    private void Close_Click(object sender,RoutedEventArgs e)=>Close();
    internal static FatalStartupDialogWindow Create(Exception exception)=>new(exception);
    public static void ShowFailure(Exception exception)=>new FatalStartupDialogWindow(exception).ShowDialog();
}
