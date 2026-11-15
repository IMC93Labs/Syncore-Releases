using System.IO;
using HIDMaestro;

namespace SynCore.ControllerBroker;

internal sealed record BrokerFrame(int Sequence,HMGamepadState State)
{
    internal void Write(BinaryWriter writer)
    {
        writer.Write(Sequence);writer.Write((ulong)State.Buttons);writer.Write((int)State.Hat);var axes=State.Axes??new Dictionary<HMAxis,float>();writer.Write(axes.Count);
        foreach(var axis in axes){writer.Write((int)axis.Key);writer.Write(axis.Value);}
    }
    internal static BrokerFrame Read(BinaryReader reader,IReadOnlySet<HMAxis> allowedAxes)
    {
        int sequence=reader.ReadInt32();ulong buttons=reader.ReadUInt64();int hat=reader.ReadInt32(),count=reader.ReadInt32();
        ulong knownButtons=Enum.GetValues<HMButton>().Aggregate(0UL,(mask,value)=>mask|(ulong)value);
        if((buttons&~knownButtons)!=0||count<0||count>allowedAxes.Count||hat!=(int)(HMHat)hat||!Enum.IsDefined((HMHat)hat))throw new InvalidDataException("Estado inválido.");
        var axes=new Dictionary<HMAxis,float>();
        for(int index=0;index<count;index++)
        {
            int rawAxis=reader.ReadInt32();var axis=(HMAxis)rawAxis;float value=reader.ReadSingle();
            if(rawAxis!=(int)axis||!allowedAxes.Contains(axis)||!float.IsFinite(value)||value<0||value>1||!axes.TryAdd(axis,value))throw new InvalidDataException("Eje inválido.");
        }
        return new(sequence,new HMGamepadState{Buttons=(HMButton)buttons,Hat=(HMHat)hat,Axes=axes});
    }
}
