using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using HIDMaestro;
using SynCore.ControllerVirtualization.Shared;

namespace SynCore.ControllerBroker;

internal static class SdkSessionWorker
{
    internal static int Run(string name,int parentPid)
    {
        if(!WindowsIdentity.GetCurrent().IsSystem||!name.StartsWith("GameSyncHub.SDK.",StringComparison.Ordinal)||!Guid.TryParseExact(name[16..],"N",out _)||parentPid<=0)return 3;
        using var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);
        HMContext? context=null;HMController? controller=null;bool clean=false;int result=0;
        using var ownerStop=new CancellationTokenSource();
        using var reader=new BinaryReader(new BufferedStream(pipe,4096),Encoding.UTF8,true);using var writer=new BinaryWriter(new BufferedStream(pipe,4096),Encoding.UTF8,true);var gate=new object();
        try
        {
            pipe.Connect(5000);
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(),out uint actual)||actual!=parentPid)throw new UnauthorizedAccessException("Broker no autorizado.");
            using var parent=Process.GetProcessById(parentPid);
            _ = WatchParentAsync(parent,pipe,ownerStop.Token);
            if(reader.ReadInt32()!=SdkWorkerSession.Magic)throw new InvalidDataException("Protocolo del worker incompatible.");
            context=new();context.LoadDefaultProfiles();if(!context.IsDriverInstalled)throw new InvalidOperationException("El driver debe estar instalado previamente.");
            var before=Native.Instances();controller=context.CreateController(context.GetProfile("xbox-360-wired")??throw new InvalidOperationException("Perfil ausente."));
            var instances=Native.Instances().Except(before,StringComparer.OrdinalIgnoreCase).Where(ControllerVirtualizationPrivilegePolicy.IsFixedXbox360Instance).ToArray();
            if(instances.Length==0)throw new InvalidOperationException("Inventario virtual ausente.");
            var axes=HMGamepadStateHelpers.StandardAxes(controller.Profile).Keys.ToHashSet();
            lock(gate){writer.Write((byte)14);writer.Write(SdkWorkerSession.Magic);writer.Write(instances.Length);foreach(string instance in instances)writer.Write(instance);writer.Write(axes.Count);foreach(var axis in axes)writer.Write((int)axis);writer.Flush();}
            if(reader.ReadByte()!=14)throw new InvalidDataException("Diario no confirmado.");
            lock(gate){writer.Write((byte)10);writer.Flush();}
            controller.OutputReceived+=(_,packet)=>
            {
                if(packet.Source!=HMOutputSource.XInput||packet.Data.Length>64)return;
                try{lock(gate){writer.Write((byte)12);writer.Write((byte)packet.Source);writer.Write(packet.ReportId);writer.Write(packet.SeqNo);writer.Write(packet.Data.Length);writer.Write(packet.Data.Span);writer.Flush();}}catch(IOException){}catch(ObjectDisposedException){}
            };
            while(true)
            {
                byte operation=reader.ReadByte();if(operation==4){clean=true;break;}if(operation!=3)throw new InvalidDataException("Operación no permitida.");
                var frame=BrokerFrame.Read(reader,axes);var state=frame.State;controller.SubmitState(in state);
                lock(gate){writer.Write((byte)11);writer.Write(frame.Sequence);writer.Flush();}
            }
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){result=1;try{lock(gate){writer.Write((byte)255);writer.Write(ex.Message.Length>512?ex.Message[..512]:ex.Message);writer.Flush();}}catch{}}
        finally
        {
            ownerStop.Cancel();
            try{controller?.Dispose();context?.Dispose();if(clean){lock(gate){writer.Write((byte)13);writer.Flush();}}}catch{result=1;}
        }
        return result;
    }
    private static async Task WatchParentAsync(Process parent,Stream pipe,CancellationToken ct){try{await parent.WaitForExitAsync(ct);pipe.Dispose();}catch(OperationCanceledException){}catch(InvalidOperationException){pipe.Dispose();}}
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetNamedPipeServerProcessId(nint pipe,out uint pid);
}
