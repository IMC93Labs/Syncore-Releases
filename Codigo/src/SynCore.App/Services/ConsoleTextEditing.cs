namespace SynCore.App.Services;

public sealed record ConsoleTextEditResult(string Text,int SelectionStart,int SelectionLength=0);

public static class ConsoleTextEditing
{
    public static ConsoleTextEditResult Insert(string text,int selectionStart,int selectionLength,string value)
    {
        var start=Math.Clamp(selectionStart,0,text.Length);var length=Math.Clamp(selectionLength,0,text.Length-start);var updated=text.Remove(start,length).Insert(start,value);return new(updated,start+value.Length);
    }

    public static ConsoleTextEditResult DeletePrevious(string text,int selectionStart,int selectionLength)
    {
        var start=Math.Clamp(selectionStart,0,text.Length);var length=Math.Clamp(selectionLength,0,text.Length-start);
        if(length>0)return new(text.Remove(start,length),start);
        return start>0?new(text.Remove(start-1,1),start-1):new(text,start);
    }
}
