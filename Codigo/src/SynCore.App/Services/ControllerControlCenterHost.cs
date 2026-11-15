using SynCore.Infrastructure;
namespace SynCore.App.Services;
internal interface IControllerControlCenterHost
{
    event EventHandler? GuidePressed;
    event Action<GuideButtonState>? GuideStateChanged {add{} remove{}}
    Task CloseControlCenterAsync()=>Task.CompletedTask;
    event Action<ControlCenterQuickCommand>? QuickCommandReceived {add{} remove{}}
    void SetQuickState(ControlCenterQuickSnapshot state){}
    void SetControllerInventory(IReadOnlyList<ControllerControlCenterItem> items);
}
