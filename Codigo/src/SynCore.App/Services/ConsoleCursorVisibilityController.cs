using System.Windows;
namespace SynCore.App;
internal sealed class ConsoleCursorVisibilityController
{
    private Point? pointerPosition;
    public bool IsHidden{get;private set;}
    public void SetPointerPosition(Point position)=>pointerPosition=position;
    public void RegisterKeyboardInput(bool isRepeat=false){if(!isRepeat)IsHidden=true;}
    public void RegisterControllerInput()=>IsHidden=true;
    public bool RegisterPointerMove(Point position)
    {
        var moved=pointerPosition is null||Math.Abs(position.X-pointerPosition.Value.X)>.5||Math.Abs(position.Y-pointerPosition.Value.Y)>.5;pointerPosition=position;if(moved)IsHidden=false;return moved;
    }
    public void RegisterPointerAction()=>IsHidden=false;
    public void Restore()=>IsHidden=false;
}
