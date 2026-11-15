using System.Runtime.InteropServices;
using SynCore.Core;

namespace SynCore.App.Services;

public enum FocusedConsoleElement
{
    TopCloud,
    TopControllers,
    TopSettings,
    GameCarousel,
    ActionPlay,
    ActionMore,
    QuickMenu
}

public enum ConsoleActivation
{
    None,
    OpenCloud,
    OpenControlCenter,
    OpenSettings,
    Play,
    OpenGameActions,
    OpenQuickMenu
}

public enum ConsoleBackTarget { None,CloseOverlay,PreviousView }

public static class ConsoleBackPolicy
{
    public static ConsoleBackTarget Resolve(ConsoleView view,bool overlayOpen)=>overlayOpen?ConsoleBackTarget.CloseOverlay:view==ConsoleView.Library?ConsoleBackTarget.None:ConsoleBackTarget.PreviousView;
}

public static class ConsoleEscapePolicy
{
    public static bool RequestsExit(ConsoleView view,bool overlayOpen)=>view==ConsoleView.Library&&!overlayOpen;
}

internal enum ShellExitIntent { ExitConsoleMode,ShutdownApplication }
internal sealed record ShellExitDecision(bool ShowPendingDialog,string Title,string Message,string AcceptText,string CancelText);
internal static class ShellExitPolicy
{
    public static ShellExitDecision Decide(ShellExitIntent intent,bool inMemorySyncActive,IReadOnlyCollection<CloudSyncOperation> durableOperations)
    {
        if(intent==ShellExitIntent.ExitConsoleMode)return new(false,"Salir del modo consola","SYNCORE seguirá abierto en segundo plano.","Salir y minimizar","Cancelar");
        var pending=inMemorySyncActive||durableOperations.Count>0;
        return new(pending,"Operaciones pendientes","Todavía hay operaciones de sincronización pendientes.","Cerrar de todos modos","Esperar a que termine");
    }
}

internal enum ConsolePowerState { Idle,ConfirmingExit,ConfirmingShutdown,ExitingToTray,ShuttingDown }
internal enum ConsolePowerResult { Completed,Cancelled,Busy,Unsafe,Failed }

internal sealed class ConsoleExitCoordinator(Func<bool> confirm,Action exit)
{
    public bool RequestExit(){if(!confirm())return false;exit();return true;}
}

public interface ISystemShutdownService
{
    Task<bool> RequestShutdownAsync(CancellationToken ct=default);
}

internal sealed class WindowsSystemShutdownService : ISystemShutdownService
{
    public Task<bool> RequestShutdownAsync(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        const uint shutdown=0x00000001,powerOff=0x00000008,reasonMajorApplication=0x00040000,reasonMinorMaintenance=0x00000001;
        const uint adjustPrivileges=0x0020,query=0x0008,enabled=0x00000002;
        if(!OpenProcessToken(GetCurrentProcess(),adjustPrivileges|query,out var token))return Task.FromResult(false);
        try
        {
            if(!LookupPrivilegeValue(null,"SeShutdownPrivilege",out var luid))return Task.FromResult(false);
            var privileges=new TokenPrivileges{PrivilegeCount=1,Luid=luid,Attributes=enabled};
            if(!AdjustTokenPrivileges(token,false,ref privileges,0,IntPtr.Zero,IntPtr.Zero)||Marshal.GetLastWin32Error()==1300)return Task.FromResult(false);
            return Task.FromResult(ExitWindowsEx(shutdown|powerOff,reasonMajorApplication|reasonMinorMaintenance));
        }
        finally{CloseHandle(token);}
    }

    [DllImport("user32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool ExitWindowsEx(uint flags,uint reason);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("advapi32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool LookupPrivilegeValue(string? systemName,string name,out Luid luid);
    [DllImport("advapi32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool AdjustTokenPrivileges(IntPtr token,[MarshalAs(UnmanagedType.Bool)] bool disableAll,ref TokenPrivileges newState,uint bufferLength,IntPtr previousState,IntPtr returnLength);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
    [StructLayout(LayoutKind.Sequential)] private struct Luid { public uint LowPart;public int HighPart; }
    [StructLayout(LayoutKind.Sequential)] private struct TokenPrivileges { public uint PrivilegeCount;public Luid Luid;public uint Attributes; }
}

internal sealed class ConsolePowerCoordinator
{
    private readonly object gate=new();
    private readonly Func<bool> hasCriticalOperation;
    private readonly Func<CancellationToken,Task<bool>> powerOffController;
    private readonly ISystemShutdownService shutdown;
    private ConsolePowerState state;

    public ConsolePowerCoordinator(Func<bool> hasCriticalOperation,Func<CancellationToken,Task<bool>> powerOffController,ISystemShutdownService shutdown)
    {this.hasCriticalOperation=hasCriticalOperation;this.powerOffController=powerOffController;this.shutdown=shutdown;}

    public ConsolePowerState State { get { lock(gate)return state; } }
    public bool TryBeginExitConfirmation()=>TryTransition(ConsolePowerState.Idle,ConsolePowerState.ConfirmingExit);
    public bool TryBeginShutdownConfirmation()=>TryTransition(ConsolePowerState.Idle,ConsolePowerState.ConfirmingShutdown);
    public void CancelConfirmation(){lock(gate)if(state is ConsolePowerState.ConfirmingExit or ConsolePowerState.ConfirmingShutdown)state=ConsolePowerState.Idle;}

    public async Task<ConsolePowerResult> ConfirmExitAsync(CancellationToken ct=default)
    {
        if(!TryTransition(ConsolePowerState.ConfirmingExit,ConsolePowerState.ExitingToTray))return ConsolePowerResult.Busy;
        await TryPowerOffControllerAsync(ct);return ConsolePowerResult.Completed;
    }

    public async Task<ConsolePowerResult> ConfirmShutdownAsync(CancellationToken ct=default)
    {
        lock(gate)
        {
            if(state!=ConsolePowerState.ConfirmingShutdown)return ConsolePowerResult.Busy;
            if(hasCriticalOperation()){state=ConsolePowerState.Idle;return ConsolePowerResult.Unsafe;}
            state=ConsolePowerState.ShuttingDown;
        }
        await TryPowerOffControllerAsync(ct);
        try
        {
            if(await shutdown.RequestShutdownAsync(ct))return ConsolePowerResult.Completed;
        }
        catch(OperationCanceledException){lock(gate)state=ConsolePowerState.Idle;return ConsolePowerResult.Cancelled;}
        catch(Exception){}
        lock(gate)state=ConsolePowerState.Idle;return ConsolePowerResult.Failed;
    }

    private bool TryTransition(ConsolePowerState expected,ConsolePowerState next){lock(gate){if(state!=expected)return false;state=next;return true;}}
    private async Task TryPowerOffControllerAsync(CancellationToken ct){try{await powerOffController(ct);}catch(OperationCanceledException)when(!ct.IsCancellationRequested){}catch(Exception){}}
}

public sealed class ConsoleFocusNavigator
{
    public FocusedConsoleElement FocusedElement { get; private set; }=FocusedConsoleElement.GameCarousel;
    public bool IsGameCardExpanded=>FocusedElement==FocusedConsoleElement.GameCarousel;
    public event EventHandler<FocusedConsoleElement>? FocusChanged;

    public bool Move(ConsoleAction action)
    {
        var next=(FocusedElement,action) switch
        {
            (FocusedConsoleElement.GameCarousel,ConsoleAction.Up)=>FocusedConsoleElement.TopCloud,
            (FocusedConsoleElement.GameCarousel,ConsoleAction.Down)=>FocusedConsoleElement.ActionPlay,
            (FocusedConsoleElement.TopCloud,ConsoleAction.Left)=>FocusedConsoleElement.TopSettings,
            (FocusedConsoleElement.TopCloud,ConsoleAction.Right)=>FocusedConsoleElement.TopControllers,
            (FocusedConsoleElement.TopCloud,ConsoleAction.Down)=>FocusedConsoleElement.GameCarousel,
            (FocusedConsoleElement.TopControllers,ConsoleAction.Left)=>FocusedConsoleElement.TopCloud,
            (FocusedConsoleElement.TopControllers,ConsoleAction.Right)=>FocusedConsoleElement.TopSettings,
            (FocusedConsoleElement.TopControllers,ConsoleAction.Down)=>FocusedConsoleElement.GameCarousel,
            (FocusedConsoleElement.TopSettings,ConsoleAction.Left)=>FocusedConsoleElement.TopControllers,
            (FocusedConsoleElement.TopSettings,ConsoleAction.Right)=>FocusedConsoleElement.TopCloud,
            (FocusedConsoleElement.TopSettings,ConsoleAction.Down)=>FocusedConsoleElement.GameCarousel,
            (FocusedConsoleElement.ActionPlay,ConsoleAction.Left or ConsoleAction.Right)=>FocusedConsoleElement.ActionMore,
            (FocusedConsoleElement.ActionPlay,ConsoleAction.Up)=>FocusedConsoleElement.GameCarousel,
            (FocusedConsoleElement.ActionMore,ConsoleAction.Left or ConsoleAction.Right)=>FocusedConsoleElement.ActionPlay,
            (FocusedConsoleElement.ActionMore,ConsoleAction.Up)=>FocusedConsoleElement.GameCarousel,
            _=>FocusedElement
        };
        return Set(next);
    }

    public bool Set(FocusedConsoleElement value)
    {
        if(FocusedElement==value)return false;
        FocusedElement=value;FocusChanged?.Invoke(this,value);return true;
    }

    public ConsoleActivation Activate()=>FocusedElement switch
    {
        FocusedConsoleElement.TopCloud=>ConsoleActivation.OpenCloud,
        FocusedConsoleElement.TopControllers=>ConsoleActivation.OpenControlCenter,
        FocusedConsoleElement.TopSettings=>ConsoleActivation.OpenSettings,
        FocusedConsoleElement.GameCarousel or FocusedConsoleElement.ActionPlay=>ConsoleActivation.Play,
        FocusedConsoleElement.ActionMore=>ConsoleActivation.OpenGameActions,
        FocusedConsoleElement.QuickMenu=>ConsoleActivation.OpenQuickMenu,
        _=>ConsoleActivation.None
    };
}

public enum ConsoleInputDevice { Keyboard,Controller }

public sealed class ConsoleInputDeviceTracker
{
    public ConsoleInputDevice ActiveDevice { get; private set; }=ConsoleInputDevice.Keyboard;
    public bool IsKeyboard=>ActiveDevice==ConsoleInputDevice.Keyboard;
    public bool IsController=>ActiveDevice==ConsoleInputDevice.Controller;
    public bool UseKeyboard(){if(IsKeyboard)return false;ActiveDevice=ConsoleInputDevice.Keyboard;return true;}
    public bool UseController(bool connected){if(!connected||IsController)return false;ActiveDevice=ConsoleInputDevice.Controller;return true;}
}

public enum SystemBatteryState { Unknown,NoBattery,Discharging,Charging,PluggedInNotCharging }

public readonly record struct SystemPowerStatus(SystemBatteryState State,int? Percent,bool ExternalPowerConfirmed=false)
{
    public SystemPowerStatus(bool hasBattery,int? percent,bool isCharging):this(!hasBattery?SystemBatteryState.NoBattery:isCharging?SystemBatteryState.Charging:SystemBatteryState.Discharging,percent){}
    public bool HasBattery=>State is SystemBatteryState.Discharging or SystemBatteryState.Charging or SystemBatteryState.PluggedInNotCharging;
    public bool IsCharging=>State==SystemBatteryState.Charging;
    public bool HasExternalPower=>ExternalPowerConfirmed||State is SystemBatteryState.Charging or SystemBatteryState.PluggedInNotCharging;
}

internal readonly record struct ConsolePowerPresentation(bool IsVisible,int? Percent,bool IsCharging,bool ShowPowerGlyph)
{
    public static ConsolePowerPresentation From(SystemPowerStatus status)=>new(status.HasBattery&&status.Percent.HasValue,status.Percent,status.HasBattery&&status.Percent.HasValue&&status.IsCharging,status.HasBattery&&status.Percent.HasValue&&status.HasExternalPower);
}

internal readonly record struct NativeBatteryState(bool Available,bool AcOnline,bool BatteryPresent,bool Charging,bool Discharging);

public interface ISystemPowerStatusProvider
{
    SystemPowerStatus Read();
}

public sealed class WindowsSystemPowerStatusProvider : ISystemPowerStatusProvider
{
    public SystemPowerStatus Read()
    {
        var basicAvailable=GetSystemPowerStatus(out var status);var detailed=ReadDetailedState();
        if(!basicAvailable&&!detailed.Available)return default;
        return basicAvailable?FromNative(status.ACLineStatus,status.BatteryFlag,status.BatteryLifePercent,detailed):FromNative(255,255,255,detailed);
    }

    internal static SystemPowerStatus FromNative(byte acLineStatus,byte batteryFlag,byte batteryLifePercent,NativeBatteryState detailed=default)
    {
        var hasBattery=batteryFlag is not 128 and not 255;var percent=hasBattery&&batteryLifePercent<=100?(int?)batteryLifePercent:null;
        if(detailed.Available)
        {
            if(!detailed.BatteryPresent)return new(SystemBatteryState.NoBattery,null,detailed.AcOnline||acLineStatus==1);
            var state=detailed.Charging&&detailed.AcOnline?SystemBatteryState.Charging:detailed.Discharging?SystemBatteryState.Discharging:detailed.AcOnline?SystemBatteryState.PluggedInNotCharging:SystemBatteryState.Unknown;
            return new(state,percent);
        }
        if(!hasBattery)return new(SystemBatteryState.NoBattery,null,acLineStatus==1);
        var fallback=(batteryFlag&8)!=0&&acLineStatus==1?SystemBatteryState.Charging:acLineStatus==0?SystemBatteryState.Discharging:acLineStatus==1?SystemBatteryState.PluggedInNotCharging:SystemBatteryState.Unknown;
        return new(fallback,percent);
    }

    private static NativeBatteryState ReadDetailedState()
    {
        try
        {
            var size=(uint)Marshal.SizeOf<NativeSystemBatteryState>();
            if(CallNtPowerInformation(5,IntPtr.Zero,0,out var state,size)!=0)return default;
            return new(true,state.AcOnLine!=0,state.BatteryPresent!=0,state.Charging!=0,state.Discharging!=0);
        }
        catch(DllNotFoundException){return default;}catch(EntryPointNotFoundException){return default;}
    }

    [DllImport("kernel32.dll")]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out NativePowerStatus status);
    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int informationLevel,IntPtr inputBuffer,uint inputBufferLength,out NativeSystemBatteryState outputBuffer,uint outputBufferLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSystemBatteryState
    {
        public byte AcOnLine;
        public byte BatteryPresent;
        public byte Charging;
        public byte Discharging;
        public byte Spare1;
        public byte Spare2;
        public byte Spare3;
        public byte Spare4;
        public uint MaxCapacity;
        public uint RemainingCapacity;
        public int Rate;
        public uint EstimatedTime;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
    }
}

public sealed class SimulatedSystemPowerStatusProvider(SystemPowerStatus value) : ISystemPowerStatusProvider
{
    public SystemPowerStatus Value { get; set; }=value;
    public SystemPowerStatus Read()=>Value;
}
