namespace SynCore.App.Services;

internal sealed class ControlCenterDirectionRepeat
{
    private uint previous;private long next;
    internal uint Poll(uint direction,long now,long frequency)
    {
        if(direction==0){previous=0;next=0;return 0;}
        if(direction!=previous){previous=direction;next=now+(long)(frequency*.24);return direction;}
        if(now<next)return 0;
        next=now+(long)(frequency*.075);return direction;
    }
}
