using System.Windows.Controls;

namespace SynCore.App;
public partial class ConsoleTopBar : UserControl
{
    public ConsoleTopBar()=>InitializeComponent();
    public Button CloudButton=>TopCloudButton;
    public Button ControllersButton=>TopControllersButton;
    public Button SettingsButton=>TopSettingsButton;
}
