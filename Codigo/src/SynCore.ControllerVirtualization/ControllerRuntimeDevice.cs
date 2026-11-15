using System.IO;
using System.IO.Pipes;
using System.Text;
using SynCore.ControllerVirtualization.Shared;
using HIDMaestro;

namespace SynCore.ControllerVirtualization;

// The normal helper keeps the original profile, state mapping, forwarding and rumble code.
// The broker owns only the SDK device and its privileged PnP lifetime.
internal sealed class RuntimeControllerContext(string? sessionId=null):IDisposable
{
    private readonly HMContext profiles=new();private RuntimeController? controller;
    private readonly Guid session=Guid.TryParse(sessionId,out var parsed)?parsed:Guid.NewGuid();
    public bool IsDriverInstalled=>profiles.IsDriverInstalled;
    public void LoadDefaultProfiles()=>profiles.LoadDefaultProfiles();
    public HMProfile? GetProfile(string id)=>profiles.GetProfile(id);
    public RuntimeController CreateController(HMProfile profile)
    {
        if(profile.Id!="xbox-360-wired"||controller is not null)throw new InvalidOperationException("El broker admite un único dispositivo Xbox 360 por sesión.");
        return controller=new RuntimeController(profile,session);
    }
    public void Dispose(){controller?.Dispose();profiles.Dispose();}
}

internal sealed class RuntimeController:IDisposable
{
    private readonly NamedPipeClientStream pipe;
    private readonly BinaryReader reader;private readonly BinaryWriter writer;
    private readonly object outputGate=new();private readonly ManualResetEventSlim accepted=new(false),closed=new(false);
    private readonly Thread feedback;private int sequence,acknowledged;private Exception? failure;private int disposed;
    public HMProfile Profile{get;}
    public event Action<RuntimeController,HMOutputPacket>? OutputReceived;
    public event Action? Disconnected;
    public RuntimeController(HMProfile profile,Guid session,string? pipeName=null)
    {
        Profile=profile;pipe=Open(1,session,pipeName);reader=new(new BufferedStream(pipe,4096),Encoding.UTF8,true);writer=new(new BufferedStream(pipe,4096),Encoding.UTF8,true);
        try{byte result=reader.ReadByte();if(result!=10)throw new InvalidOperationException(result==255?reader.ReadString():"Respuesta de broker no válida.");}
        catch{pipe.Dispose();throw;}
        feedback=new Thread(ReadFeedback){IsBackground=true,Name="GSH controller broker feedback"};feedback.Start();
    }
    private static NamedPipeClientStream Open(byte operation,Guid session,string? pipeName=null)
    {
        var pipe=new NamedPipeClientStream(".",pipeName??ControllerVirtualizationPrivilegePolicy.BrokerPipe,PipeDirection.InOut,PipeOptions.Asynchronous,System.Security.Principal.TokenImpersonationLevel.Impersonation);
        try{pipe.Connect(3000);using var writer=new BinaryWriter(pipe,Encoding.UTF8,true);writer.Write(ControllerVirtualizationPrivilegePolicy.ProtocolMagic);writer.Write(operation);writer.Write(session.ToByteArray());writer.Flush();return pipe;}
        catch(Exception ex){pipe.Dispose();throw new InvalidOperationException("No se pudo conectar con Controller Device Broker ("+ex.GetType().Name+"). No se ha solicitado elevación al abrir el juego.",ex);}
    }
    public void SubmitState(in HMGamepadState state)
    {
        lock(outputGate)
        {
            ThrowIfUnavailable();var axes=state.Axes??new Dictionary<HMAxis,float>();int current=++sequence;accepted.Reset();writer.Write((byte)3);writer.Write(current);writer.Write((ulong)state.Buttons);writer.Write((int)state.Hat);writer.Write(axes.Count);
            foreach(var axis in axes){writer.Write((int)axis.Key);writer.Write(axis.Value);}writer.Flush();
            if(!accepted.Wait(TimeSpan.FromSeconds(2))||Volatile.Read(ref acknowledged)!=current)throw new IOException("El broker no confirmó el estado virtual.",failure);
            ThrowIfUnavailable();
        }
    }
    private void ReadFeedback()
    {
        try
        {
            while(true)
            {
                switch(reader.ReadByte())
                {
                    case 11:Volatile.Write(ref acknowledged,reader.ReadInt32());accepted.Set();break;
                    case 12:
                        var source=(HMOutputSource)reader.ReadByte();byte id=reader.ReadByte();uint sequence=reader.ReadUInt32();int length=reader.ReadInt32();if(length<0||length>64)throw new InvalidDataException("Feedback inválido.");var bytes=reader.ReadBytes(length);if(bytes.Length!=length)throw new EndOfStreamException();OutputReceived?.Invoke(this,new(source,id,bytes,sequence));break;
                    case 13:closed.Set();return;
                    case 255:throw new IOException(reader.ReadString());
                    default:throw new InvalidDataException("Respuesta de broker no válida.");
                }
            }
        }
        catch(Exception ex){failure=ex;accepted.Set();closed.Set();if(Volatile.Read(ref disposed)==0)Disconnected?.Invoke();}
    }
    private void ThrowIfUnavailable(){if(Volatile.Read(ref disposed)!=0)throw new ObjectDisposedException(nameof(RuntimeController));if(failure is not null)throw new IOException("El broker del dispositivo no está disponible.",failure);}
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        try{lock(outputGate){if(pipe.IsConnected&&failure is null){writer.Write((byte)4);writer.Flush();}}if(!closed.Wait(TimeSpan.FromSeconds(30))||failure is not null)throw new IOException("El broker no confirmó la retirada del dispositivo virtual.",failure);}
        finally{pipe.Dispose();if(Thread.CurrentThread!=feedback)feedback.Join(TimeSpan.FromSeconds(2));reader.Dispose();try{writer.Dispose();}catch(ObjectDisposedException){}}
    }
    internal static void Recover(Guid session)
    {
        using var pipe=Open(2,session);using var reader=new BinaryReader(pipe,Encoding.UTF8,true);byte result=reader.ReadByte();if(result!=13)throw new IOException(result==255?reader.ReadString():"Recuperación del broker no confirmada.");
    }
}
