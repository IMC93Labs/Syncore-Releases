using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace SynCore.ControllerBroker;

internal static class BrokerAuthorization
{
    internal static PipeSecurity PipeAcl(string sid)
    {
        var acl=new PipeSecurity();acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new(new SecurityIdentifier(sid),PipeAccessRights.ReadWrite,AccessControlType.Allow));return acl;
    }
    // Must run after the first read so the pipe has the client's impersonation context.
    internal static int ValidateClient(NamedPipeServerStream pipe,string sid,string expectedImage)
    {
        string? actualSid=null;pipe.RunAsClient(()=>actualSid=WindowsIdentity.GetCurrent().User?.Value);
        if(actualSid!=sid||!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(),out uint pid))throw new UnauthorizedAccessException("Cliente del broker no autorizado.");
        nint process=OpenProcess(0x1000,false,pid);
        if(process==0)throw new UnauthorizedAccessException("No se pudo verificar el cliente.");
        try
        {
            var image=new StringBuilder(32768);uint length=(uint)image.Capacity;
            if(!QueryFullProcessImageName(process,0,image,ref length)||!string.Equals(image.ToString(),expectedImage,StringComparison.OrdinalIgnoreCase))throw new UnauthorizedAccessException("El cliente no es el helper protegido de GSH.");
            if(!OpenProcessToken(process,8,out nint token))throw new UnauthorizedAccessException("Token del cliente no verificable.");
            try{if(!GetTokenInformation(token,20,out int elevated,4,out _)||elevated!=0)throw new UnauthorizedAccessException("El helper debe ejecutarse sin elevación.");}
            finally{CloseHandle(token);}
            return checked((int)pid);
        }
        finally{CloseHandle(process);}
    }
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetNamedPipeClientProcessId(nint pipe,out uint processId);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern nint OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool QueryFullProcessImageName(nint process,uint flags,StringBuilder image,ref uint length);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool OpenProcessToken(nint process,uint access,out nint token);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool GetTokenInformation(nint token,int information,out int value,int length,out int returned);
    [DllImport("kernel32.dll")]private static extern bool CloseHandle(nint handle);
}
