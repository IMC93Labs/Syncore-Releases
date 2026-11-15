using System.IO;
using System.IO.Pipes;
using System.Text;
using SynCore.ControllerVirtualization.Shared;
namespace SynCore.ControllerVirtualization;
internal static class CpuTemperatureRelay
{
    internal static int Run()
    {
        using var input=new StreamReader(Console.OpenStandardInput());using var output=new StreamWriter(Console.OpenStandardOutput()){AutoFlush=true};
        using var pipe=new NamedPipeClientStream(".",ControllerVirtualizationPrivilegePolicy.BrokerPipe,PipeDirection.InOut,PipeOptions.Asynchronous,System.Security.Principal.TokenImpersonationLevel.Impersonation);
        try
        {
            pipe.Connect(2000);using var reader=new BinaryReader(pipe,Encoding.UTF8,true);using var writer=new BinaryWriter(pipe,Encoding.UTF8,true);
            writer.Write(ControllerVirtualizationPrivilegePolicy.ProtocolMagic);writer.Write((byte)3);writer.Write(Guid.NewGuid().ToByteArray());writer.Flush();
            while(input.ReadLine()=="read"){writer.Write((byte)1);writer.Flush();if(reader.ReadByte()!=14)return 3;var json=reader.ReadString();if(json.Length>2048)return 3;output.WriteLine(json);}
            writer.Write((byte)0);writer.Flush();return 0;
        }
        catch(Exception ex)when(ex is IOException or TimeoutException or UnauthorizedAccessException){return 3;}
    }
}
