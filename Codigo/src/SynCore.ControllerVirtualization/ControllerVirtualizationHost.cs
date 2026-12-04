using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HIDMaestro;
using HMContext = SynCore.ControllerVirtualization.RuntimeControllerContext;
using SynCore.ControllerVirtualization.Shared;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Infrastructure;

namespace SynCore.ControllerVirtualization;

internal sealed record ControllerVirtualizationHelperStatus(bool Ready,string Message,string? PhysicalControllerId=null,string? VirtualControllerId=null,string State="VirtualizationActive");
internal sealed record ForwardingResumeRegressionResult(bool Passed,bool SmallDrift,bool MovedStick,bool HeldA,bool NoNewReading,int Cycles,int CyclePasses,bool ForwardingInvariant,bool GuideExcluded);

internal static class ControllerVirtualizationHost
{
    internal const string HidHideCliPath=@"C:\Program Files\Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe";

    public static async Task<int> RunHelperAsync(IReadOnlyList<string> args)
    {
        var options=HelperOptions.Parse(args);using var log=new ControllerVirtualizationLog(options.LogFile);using var ready=EventWaitHandle.OpenExisting(options.ReadyEvent);using var activate=EventWaitHandle.OpenExisting(options.ActivateEvent);using var activated=EventWaitHandle.OpenExisting(options.ActivatedEvent);using var deactivate=EventWaitHandle.OpenExisting(options.DeactivateEvent);using var deactivated=EventWaitHandle.OpenExisting(options.DeactivatedEvent);using var stop=EventWaitHandle.OpenExisting(options.StopEvent);
        EventWaitHandle? homeGuide=null;try{homeGuide=EventWaitHandle.OpenExisting($"Local\\GSH.ControllerVirtualization.Guide.{options.SessionId}");}catch(WaitHandleCannotBeOpenedException){}ResidentGuideObserver? residentGuide=null;var nextGuideAttempt=DateTime.UtcNow;
        using var closeOverlay=new EventWaitHandle(false,EventResetMode.AutoReset,$@"Local\GSH.ControllerVirtualization.CloseOverlay.{options.SessionId}");using var overlayClosed=new EventWaitHandle(false,EventResetMode.ManualReset,$@"Local\GSH.ControllerVirtualization.OverlayClosed.{options.SessionId}");ControlCenterTestWindow? activeOverlay=null;
        var closeRegistration=ThreadPool.RegisterWaitForSingleObject(closeOverlay,(_,_)=>{var view=Volatile.Read(ref activeOverlay);if(view is null){try{overlayClosed.Set();}catch(ObjectDisposedException){}return;}try{view.Dispatcher.BeginInvoke(()=>{view.CloseForConsoleExit();try{overlayClosed.Set();}catch(ObjectDisposedException){}});}catch(Exception ex){log.Write("Overlay close dispatch failed: "+ex.Message);}},null,Timeout.Infinite,false);
        var lifecycle=new ControllerHostLifecycleStateMachine();EventWaitHandle? sessionStop=null;Task<int>? activeTask=null;
        try
        {
            log.Write("HelperHostStarting");log.Write($"HelperAssembly Location={typeof(ControllerVirtualizationHost).Assembly.Location} SHA256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(typeof(ControllerVirtualizationHost).Assembly.Location)))}");StartWatchdog(options,log);lifecycle.Start();
            WriteJson(options.StatusFile,new ControllerVirtualizationHelperStatus(true,"Host de mando disponible.",State:"HostReady"));ready.Set();log.Write("HostReady");
            while(IsAlive(options.ParentPid))
            {
                if(activeTask?.IsCompleted==true)
                {
                    int result=await activeTask;activeTask=null;sessionStop?.Dispose();sessionStop=null;lifecycle.Deactivate();var status=ReadStatus(options.StatusFile);
                    if(status?.State=="Stopping")return 3;
                    if(status?.State=="VirtualizationActive")WriteJson(options.StatusFile,new ControllerVirtualizationHelperStatus(false,"El backend de mando terminó inesperadamente.",State:"HostReady"));
                    log.Write($"ActiveSessionEnded ExitCode={result}");
                }
                if(activeTask is null&&homeGuide is not null&&DateTime.UtcNow>=nextGuideAttempt){nextGuideAttempt=DateTime.UtcNow.AddSeconds(2);if(residentGuide is not null&&!residentGuide.Connected){residentGuide.Dispose();residentGuide=null;}if(residentGuide is null)try{residentGuide=new(state=>{File.AppendAllText(options.StatusFile+".guide.events",JsonSerializer.Serialize(state)+"\n",new UTF8Encoding(false));homeGuide.Set();},log.Write);}catch(Exception ex){log.Write("ResidentGuideUnavailable "+ex.Message);}}
                int command=await Task.Run(()=>WaitHandle.WaitAny([stop,activate,deactivate],100));
                if(command==0)break;
                if(command==1)
                {
                    if(activeTask is not null)
                    {
                        WriteJson(options.StatusFile,new ControllerVirtualizationHelperStatus(true,"La virtualización ya está activa.",State:"VirtualizationActive"));activated.Set();continue;
                    }
                    residentGuide?.Dispose();residentGuide=null;
                    sessionStop=new(false,EventResetMode.ManualReset);activeTask=RunActiveSessionAsync(options,sessionStop,activated,log,view=>Volatile.Write(ref activeOverlay,view));
                    if(!activeTask.IsCompleted)lifecycle.Activate();
                    else{_ = await activeTask;activeTask=null;sessionStop.Dispose();sessionStop=null;if(ReadStatus(options.StatusFile)?.State=="Stopping")return 3;}
                }
                else if(command==2)
                {
                    if(activeTask is not null){sessionStop!.Set();_ = await activeTask;activeTask=null;sessionStop.Dispose();sessionStop=null;lifecycle.Deactivate();if(ReadStatus(options.StatusFile)?.State=="Stopping")return 3;}
                    WriteJson(options.StatusFile,new ControllerVirtualizationHelperStatus(true,"Host de mando disponible.",State:"HostReady"));deactivated.Set();log.Write("HostReady");
                }
            }
            return 0;
        }
        catch(Exception ex){log.Write($"HelperHostFailed {ex.GetType().Name}: {ex.Message}");return 2;}
        finally
        {
            closeRegistration.Unregister(null);residentGuide?.Dispose();homeGuide?.Dispose();lifecycle.BeginStop();
            if(activeTask is not null){sessionStop!.Set();try{_ = await activeTask;}catch(Exception ex){log.Write("ActiveSessionStopFailed "+ex.Message);}}
            sessionStop?.Dispose();lifecycle.CompleteStop();log.Write("HelperHostStopped");
        }
    }

    private static async Task<int> RunActiveSessionAsync(HelperOptions options,EventWaitHandle stop,EventWaitHandle activated,ControllerVirtualizationLog log,Action<ControlCenterTestWindow?>? overlayChanged=null)
    {
        HidHideClient? hidHide=null;HidHideMutationPlan? mutation=null;RollbackJournal? journal=null;HMContext? context=null;GameInputController? physical=null;HidMaestroControllerSink? virtualController=null;ControllerForwardingEngine? forwarding=null;ControllerRumbleService? rumble=null;ControlCenterTestWindow? overlay=null;ControllerFailSafeGuard? safety=null;GuideInputRouting? guideRouting=null;Action<bool,ulong>? gameInputGuide=null,sdlGuide=null;GuideInputSource guideSource=GuideInputSource.GameInput;int physicalHidden=0;bool hidHideRestored=false,activationSucceeded=false;string? activationFailure=null;
        try
        {
            log.Write("HelperStarting");
            var physicalGate=new object();var rumbleGate=new object();int inputLost=0;var recoveryClock=Stopwatch.StartNew();TimeSpan nextSdlAttempt=TimeSpan.Zero;
            hidHide=new(HidHideCliPath,log.Write);hidHide.EnsureUsable();
            physical=GameInputController.Open(log.Write);
            var physicalId=hidHide.ResolvePhysicalController(physical.VendorId,physical.ProductId);
            guideSource=GuideInputSourcePolicy.Select(physicalId);
            log.Write($"GUIDE PHYSICAL DEVICE: {physicalId.InstancePath} GameInputHandle={physical.PhysicalDeviceHandle}");
            // IPC belongs to the resident host; the broker lease belongs to this activation only.
            string activationId=Guid.NewGuid().ToString("N");
            log.Write($"BROKER ACTIVATION Host={options.SessionId} Lease={activationId}");
            context=new HMContext(activationId);context.LoadDefaultProfiles();if(!context.IsDriverInstalled)throw new InvalidOperationException("HIDMaestro está presente como SDK pero su controlador no está utilizable.");
            var profile=context.GetProfile("xbox-360-wired")??throw new InvalidOperationException("HIDMaestro no contiene el perfil xbox-360-wired.");
            string[] pnpBefore=HidMaestroPnp.ListInstanceStrings();int[] slotsBefore=XInputApi.ConnectedSlots();
            var controller=context.CreateController(profile);controller.Disconnected+=()=>stop.Set();int slot=XInputApi.WaitForNewSlot(slotsBefore,TimeSpan.FromSeconds(8));
            string[] virtualInstances=WaitForNewVirtualDevices(pnpBefore,TimeSpan.FromSeconds(5));
            if(virtualInstances.Length==0){controller.Dispose();throw new InvalidOperationException("No se pudo identificar de forma exclusiva el dispositivo virtual creado; aislamiento cancelado.");}
            virtualController=new(controller,slot);
            forwarding=new(virtualController,()=>XInputApi.TryGetState((uint)slot,out var state)?state.PacketNumber:0,(before,timestamp)=>{lock(physicalGate)return physical.ObserveXInput(slot,before,timestamp);},log.Write);
            void PublishPhysical(ControllerSample sample){if(Volatile.Read(ref inputLost)!=0)return;forwarding.Publish(sample);overlay?.HandlePhysicalInput(sample.State);}
            physical.Start(PublishPhysical);
            var guideRegistration=new GameInputGuideRegistration(physical.GuideRegistrationHResult,physical.GuideRegistrationToken,physicalId.InstancePath,virtualController.Id);if(!guideRegistration.IsValid)throw new InvalidOperationException("Guide no quedó registrado exclusivamente contra el mando físico.");
            log.Write($"GUIDE ROUTING PhysicalControllerId={physicalId.InstancePath} VirtualControllerId={virtualController.Id} Source={guideSource}");
            log.Write($"FORWARDING ACTIVE Physical={physicalId.InstancePath} Virtual={virtualController.Id} Slot={slot}");

            // Bind SDL to the identified physical device before cloak changes enumeration.
            // GameInput retains its independent device-bound Guide callback throughout.
            rumble=ControllerRumbleService.TryCreate(controller,physicalId,virtualController.Id,log.Write);

            string helperExe=Environment.ProcessPath??throw new InvalidOperationException("Helper executable desconocido.");var snapshot=hidHide.Snapshot(options.MainExe,helperExe,physicalId.InstancePath);mutation=HidHideMutationPlan.From(snapshot);
            journal=new(activationId,physicalId.InstancePath,virtualInstances,snapshot.PriorCloak,[..mutation.ApplicationsToAdd],mutation.HidePhysical,false);
            WriteJson(options.JournalFile,journal);
            log.Write($"WATCHDOG ACTIVE ParentPid={Environment.ProcessId}");
            hidHide.Apply(mutation,physicalId.InstancePath);
            hidHide.VerifyIsolated(options.MainExe,helperExe,physicalId.InstancePath);
            Volatile.Write(ref physicalHidden,1);
            log.Write($"PHYSICAL HIDDEN: PASS Device={physicalId.InstancePath}");
            log.Write($"PHYSICAL AFTER CLOAK GameInputConnected={physical.IsConnected} Handle={physical.PhysicalDeviceHandle} SDLAvailable={rumble?.IsGuideAvailable==true}");

            if(guideSource==GuideInputSource.Sdl&&rumble is null)log.Write("GUIDE SDL unavailable; physical GameInput callback retained");

            safety=new ControllerFailSafeGuard(()=>forwarding.IsAlive,()=>Volatile.Read(ref physicalHidden)!=0,reason=>{log.Write($"ROLLBACK IMMEDIATE Reason={reason}");hidHide.Restore(mutation,physicalId.InstancePath);Volatile.Write(ref physicalHidden,0);hidHideRestored=true;},log.Write);
            bool SetOverlayState(bool value){if(value){lock(rumbleGate)rumble?.SetSuppressed(true);}else forwarding.SuppressHeldButtonsUntilRelease();bool changed=forwarding.SetNeutralized(value);if(!value&&changed){lock(rumbleGate)rumble?.SetSuppressed(false);}return changed;}
            overlay=new ControlCenterTestWindow(SetOverlayState,stop,log.Write,()=>physical.IsGuideCallbackRegistered||rumble?.IsGuideAvailable==true,()=>forwarding.IsAlive,()=>Volatile.Read(ref physicalHidden)!=0,()=>forwarding.IsNeutralized,inventory:()=>ReadControllerInventory(options.StatusFile+".controllers.json"),quickSnapshot:()=>ReadQuickSnapshot(options.StatusFile+".quick.json"),quickApply:command=>SendQuickCommand(options,command),openingControllerIdentity:physical.Identity);
            guideRouting=new(()=>rumble?.IsGuideAvailable==true,overlay.HandleGuideState,()=>overlay.Dispatcher.BeginInvoke(overlay.CancelGuideFeedback),log.Write);
            gameInputGuide=(down,time)=>{if(Volatile.Read(ref inputLost)==0)guideRouting.Observe(GuideInputSource.GameInput,down,time);};sdlGuide=(down,time)=>{if(Volatile.Read(ref inputLost)==0)guideRouting.Observe(GuideInputSource.Sdl,down,time);};
            physical.GuideChanged+=gameInputGuide;if(rumble is not null)rumble.GuideChanged+=sdlGuide;
            string expectedIdentity=physical.Identity;
            var recovery=new ControllerInputRecovery(()=>physical.IsConnected,()=>
            {
                Volatile.Write(ref inputLost,1);guideRouting.Reset();forwarding.Publish(new(default,physical.Timestamp()));
                _=overlay.Dispatcher.BeginInvoke(overlay.CloseForConsoleExit);
                log.Write($"ACTIVE PHYSICAL LOST Identity={expectedIdentity} Handle={physical.PhysicalDeviceHandle}; neutral output, exact-identity recovery pending");
            },()=>
            {
                GameInputController? replacement=null;
                try
                {
                    replacement=GameInputController.Open(log.Write,expectedIdentity);var candidate=replacement;
                    candidate.Start(sample=>{if(ReferenceEquals(physical,candidate))PublishPhysical(sample);});
                    if(!candidate.IsConnected)throw new InvalidOperationException("El mando dejó de estar conectado durante el registro.");
                    lock(physicalGate)
                    {
                        physical.GuideChanged-=gameInputGuide;physical.Dispose();physical=candidate;replacement=null;
                        physical.GuideChanged+=gameInputGuide;Volatile.Write(ref inputLost,0);
                    }
                    log.Write($"ACTIVE PHYSICAL REBOUND Identity={physical.Identity} Handle={physical.PhysicalDeviceHandle}; Guide and readings registered");return true;
                }
                catch(Exception ex){replacement?.Dispose();log.Write("ACTIVE PHYSICAL RECOVERY pending: "+ex.Message);return false;}
            },()=>recoveryClock.Elapsed);
            overlayChanged?.Invoke(overlay);overlay.IsVisibleChanged+=(_,_)=>{if(!overlay.IsVisible){lock(rumbleGate)rumble?.SetSuppressed(false);}};
            _=new WindowInteropHelper(overlay).EnsureHandle();overlay.Hide();
            WriteJson(options.StatusFile,new ControllerVirtualizationHelperStatus(true,"Virtualización preparada; aislamiento físico verificado.",physicalId.InstancePath,virtualController.Id));activationSucceeded=true;activated.Set();
            log.Write($"Ready Physical={physicalId.InstancePath} Virtual={virtualController.Id} PnP={string.Join(',',virtualInstances)}");
            if(options.CrashAfterReady){await Task.Delay(200);Environment.FailFast("GSH RC2 controlled rollback validation");}
            await Task.Run(()=>{while(!stop.WaitOne(100))
            {
                overlay.EnforceFailSafeInvariant();recovery.Poll();
                if(Volatile.Read(ref inputLost)==0&&physical.IsConnected&&rumble?.Enabled!=true&&recoveryClock.Elapsed>=nextSdlAttempt)
                {
                    nextSdlAttempt=recoveryClock.Elapsed+ControllerInputRecovery.RetryInterval;
                    if(guideRouting.Selected==GuideInputSource.Sdl)guideRouting.Reset();
                    lock(rumbleGate)
                    {
                        if(rumble is not null){rumble.GuideChanged-=sdlGuide;rumble.Dispose();}
                        rumble=ControllerRumbleService.TryCreate(controller,physicalId,virtualController.Id,log.Write);
                        if(rumble is not null){rumble.GuideChanged+=sdlGuide;rumble.SetSuppressed(forwarding.IsNeutralized);log.Write("ACTIVE SDL REBOUND to identified physical controller");}
                    }
                }
                if(!safety.Check("forwarding watchdog"))break;if(!IsAlive(options.ParentPid)){log.Write("ParentExited");break;}
            }});
            if(!forwarding.IsAlive)overlay.LogExternalState("forwarding exit");overlay.LogExternalState("helper exit");
            return 0;
        }
        catch(Exception ex)
        {
            log.Write($"HelperFailed {ex.GetType().Name}: {ex.Message}");
            activationFailure=ex.Message;return 2;
        }
        finally
        {
            overlayChanged?.Invoke(null);bool cleanupSucceeded=true;
            try{if(physical is not null&&gameInputGuide is not null)physical.GuideChanged-=gameInputGuide;if(rumble is not null&&sdlGuide is not null)rumble.GuideChanged-=sdlGuide;guideRouting?.Reset();overlay?.CloseForSessionEnd();}catch(Exception ex){cleanupSucceeded=false;log.Write("OverlayCloseFailed "+ex.Message);}
            try{rumble?.Dispose();}catch(Exception ex){log.Write("RumbleStopFailed "+ex.Message);}
            try{if(hidHide is not null&&mutation is not null&&!hidHideRestored){hidHide.Restore(mutation,mutation.PhysicalInstancePath??journal?.PhysicalInstancePath??"");Volatile.Write(ref physicalHidden,0);hidHideRestored=true;log.Write("PHYSICAL RESTORED BEFORE FORWARDING STOP");}}catch(Exception ex){cleanupSucceeded=false;log.Write("HidHideRestoreFailed "+ex.Message);}
            try{forwarding?.Dispose();}catch(Exception ex){cleanupSucceeded=false;log.Write("ForwardingStopFailed "+ex.Message);}
            try{physical?.Dispose();}catch(Exception ex){cleanupSucceeded=false;log.Write("PhysicalDisposeFailed "+ex.Message);}
            try{virtualController?.Dispose();}catch(Exception ex){cleanupSucceeded=false;log.Write("VirtualDisposeFailed "+ex.Message);}
            try{context?.Dispose();}catch(Exception ex){cleanupSucceeded=false;log.Write("ContextDisposeFailed "+ex.Message);}
            if(journal is not null){journal=journal with{Completed=cleanupSucceeded};try{WriteJson(options.JournalFile,journal);}catch(Exception ex){log.Write("JournalCompleteFailed "+ex.Message);}}
            if(!activationSucceeded||!cleanupSucceeded)try{WriteJson(options.StatusFile,new ControllerVirtualizationHelperStatus(false,cleanupSucceeded?activationFailure??"La activación no se completó.":"El rollback local no terminó; el watchdog completará la restauración.",State:cleanupSucceeded?"HostReady":"Stopping"));if(!activationSucceeded)activated.Set();}catch(Exception ex){log.Write("StatusRollbackFailed "+ex.Message);}
            log.Write("ActiveSessionStopped");
        }
    }

    public static async Task<int> RunWatchdogAsync(IReadOnlyList<string> args)
    {
        var options=WatchdogOptions.Parse(args);using var log=new ControllerVirtualizationLog(options.LogFile);
        try{using var process=Process.GetProcessById(options.WatchPid);await process.WaitForExitAsync();}catch(ArgumentException){}
        try
        {
            if(!File.Exists(options.JournalFile)){log.Write("WatchdogNoJournal");return 0;}
            var journal=JsonSerializer.Deserialize<RollbackJournal>(File.ReadAllText(options.JournalFile));if(journal is null||journal.Completed){log.Write("WatchdogNoRollbackNeeded");return 0;}
            var hidHide=new HidHideClient(HidHideCliPath,log.Write);
            if(journal.HidePhysical)hidHide.TryRun("--dev-unhide",journal.PhysicalInstancePath);
            foreach(string app in journal.ApplicationsAdded)hidHide.TryRun("--app-unreg",app);
            hidHide.TryRun(journal.PriorCloak?"--cloak-on":"--cloak-off");
            RuntimeController.Recover(Guid.Parse(journal.SessionId));
            hidHide.VerifyRestored(journal);
            var remaining=HidMaestroPnp.ListInstanceStrings().Intersect(journal.VirtualInstanceIds,StringComparer.OrdinalIgnoreCase).ToArray();if(remaining.Length>0)throw new InvalidOperationException("Persisten virtuales GSH: "+string.Join(',',remaining));
            WriteJson(options.JournalFile,journal with{Completed=true});log.Write("WatchdogRollbackComplete");return 0;
        }
        catch(Exception ex){log.Write($"WatchdogRollbackFailed {ex.GetType().Name}: {ex.Message}");return 3;}
    }

    public static async Task<int> RunBenchmarkAsync(IReadOnlyList<string> args)
    {
        string report=Argument(args,"--report")??Path.Combine(Path.GetTempPath(),"gsh-controller-virtualization-benchmark.json");using var log=new ControllerVirtualizationLog(Path.ChangeExtension(report,".log"));
        HMContext? context=null;HidMaestroControllerSink? sink=null;ControllerForwardingEngine? engine=null;
        try
        {
            context=new HMContext();context.LoadDefaultProfiles();if(!context.IsDriverInstalled)throw new InvalidOperationException("HIDMaestro no utilizable.");var profile=context.GetProfile("xbox-360-wired")??throw new InvalidOperationException("Perfil virtual ausente.");
            int[] before=XInputApi.ConnectedSlots();var controller=context.CreateController(profile);int slot=XInputApi.WaitForNewSlot(before,TimeSpan.FromSeconds(8));sink=new(controller,slot);
            static ulong NowUs()=>(ulong)(Stopwatch.GetTimestamp()*1_000_000d/Stopwatch.Frequency);
            double Observe(uint packet,ulong timestamp){ulong deadline=NowUs()+3000;do{if(XInputApi.TryGetState((uint)slot,out var state)&&state.PacketNumber!=packet)return(Math.Max(NowUs(),timestamp)-timestamp)/1000d;Thread.SpinWait(8);}while(NowUs()<deadline);return double.NaN;}
            engine=new(sink,()=>XInputApi.TryGetState((uint)slot,out var state)?state.PacketNumber:0,Observe,log.Write);
            int violations=0;for(int cycle=0;cycle<30;cycle++)
            {
                long previous=engine.ForwardedSamples;engine.Publish(new(new(4,0,0,.25f,0,0,0),NowUs()));SpinWait.SpinUntil(()=>engine.ForwardedSamples>previous,100);
                if(!engine.SetNeutralized(true)||!WaitNeutral(slot,TimeSpan.FromMilliseconds(100)))violations++;
                if(!engine.SetNeutralized(false))violations++;
                engine.Publish(new(default,NowUs()));Thread.SpinWait(100);
            }
            long target=engine.ForwardedSamples+10_251;int sequence=0;
            while(engine.ForwardedSamples<target)
            {
                uint buttons=(sequence++&1)==0?4u:8u;float axis=(sequence%101-50)/50f;long expected=engine.ForwardedSamples+1;engine.Publish(new(new(buttons,(sequence%255)/255f,0,axis,-axis,axis/2,-axis/2),NowUs()));
                if(!SpinWait.SpinUntil(()=>engine.ForwardedSamples>=expected,100))throw new TimeoutException("El forwarding integrado dejó de consumir muestras.");
            }
            var metrics=engine.Snapshot();var result=new{Passed=violations==0&&metrics.Samples>=10_000&&metrics.P99<2&&metrics.CpuPercent<1,OverlayCycles=30,OverlayViolations=violations,metrics.Samples,metrics.Mean,metrics.P50,metrics.P95,metrics.P99,metrics.Max,metrics.Jitter,metrics.CpuPercent,metrics.Missed,VirtualSlot=slot};WriteJson(report,result);log.Write("Benchmark "+JsonSerializer.Serialize(result));return result.Passed?0:4;
        }
        catch(Exception ex){WriteJson(report,new{Passed=false,Error=ex.Message});log.Write($"BenchmarkFailed {ex.GetType().Name}: {ex.Message}");return 5;}
        finally{try{engine?.SetNeutralized(true);engine?.Dispose();}catch{}try{sink?.Dispose();}catch{}try{context?.Dispose();}catch{}await Task.CompletedTask;}
    }

    public static async Task<int> RunGuideIntegrationTestAsync(IReadOnlyList<string> args)
    {
        string report=Argument(args,"--report")??Path.Combine(Path.GetTempPath(),"gsh-guide-integration-test.json");using var log=new ControllerVirtualizationLog(Path.ChangeExtension(report,".log"));using var stop=new EventWaitHandle(false,EventResetMode.ManualReset);ControlCenterTestWindow? overlay=null;Window? game=null;GameInputGuideCallbackProbe? guide=null;
        try
        {
            guide=GameInputGuideCallbackProbe.Register(log.Write);ulong callbackToken=guide.Token;bool neutral=false;int orderViolations=0;
            overlay=new(value=>{if(value&&overlay!.IsNativeVisible)orderViolations++;if(!value&&!overlay!.IsNativeVisible)orderViolations++;neutral=value;return true;},stop,log.Write,()=>guide.IsRegistered,()=>true,()=>true,()=>neutral);nint originalHandle=new WindowInteropHelper(overlay).EnsureHandle();overlay.Hide();
            async Task Press(long timestamp){overlay.ToggleFromGuideAt(timestamp,1000);await overlay.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);overlay.EnforceFailSafeInvariant();}

            await Press(1000);bool openedBeforeGame=overlay.IsOperational&&neutral;bool cursorHidden=overlay.ForceCursor&&overlay.Cursor==System.Windows.Input.Cursors.None;var quickVisited=new HashSet<string>{overlay.FocusedQuickKeyForTest};
            async Task QuickPress(uint buttons){overlay.HandlePhysicalInput(default);overlay.HandlePhysicalInput(new(buttons,0,0,0,0,0,0));await overlay.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);overlay.HandlePhysicalInput(default);}
            for(int i=1;i<overlay.QuickControlCountForTest;i++){await QuickPress(0x80);quickVisited.Add(overlay.FocusedQuickKeyForTest);}
            bool quickNavigation=quickVisited.Count==overlay.QuickControlCountForTest;for(int i=1;i<overlay.QuickControlCountForTest;i++)await QuickPress(0x40);quickNavigation&=overlay.FocusedQuickKeyForTest=="section-0";overlay.HandlePointerMove(OverlayNativeWindow.PointerPosition()+new Vector(12,12));bool pointerShows=overlay.Cursor==System.Windows.Input.Cursors.Arrow;overlay.HandlePhysicalInput(default);await overlay.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);bool idleDoesNotHide=overlay.Cursor==System.Windows.Input.Cursors.Arrow;overlay.HandlePhysicalInput(new(4,0,0,0,0,0,0));await overlay.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);bool controllerHides=overlay.Cursor==System.Windows.Input.Cursors.None;await Press(1300);bool closedBeforeGame=!overlay.IsNativeVisible&&!neutral;
            game=new Window{Title="RDR2 LIFECYCLE TEST SURROGATE",Width=800,Height=450,Topmost=true,ShowInTaskbar=false,WindowStyle=WindowStyle.None};_=new WindowInteropHelper(game).EnsureHandle();game.Show();game.Activate();
            await Press(1600);bool reopenedAfterGameLaunch=overlay.IsOperational&&neutral&&overlay.NativeHandle==originalHandle;await Press(1900);bool closedAfterGameLaunch=!overlay.IsNativeVisible&&!neutral;game.Close();game=null;

            int openingBaseline=overlay.ShowCount,closingBaseline=overlay.HideCount,openPass=0,closePass=0;var handles=new HashSet<nint>();long timestamp=2200;
            for(int cycle=0;cycle<100;cycle++)
            {
                await Press(timestamp);timestamp+=300;handles.Add(overlay.NativeHandle);if(overlay.IsOperational&&neutral&&guide.IsRegistered&&overlay.Cursor==System.Windows.Input.Cursors.None&&overlay.ForceCursor)openPass++;
                await Press(timestamp);timestamp+=300;handles.Add(overlay.NativeHandle);if(!overlay.IsNativeVisible&&!neutral&&guide.IsRegistered)closePass++;
            }
            bool callbackStillRegistered=guide.IsRegistered&&guide.Token==callbackToken;int openings=overlay.ShowCount-openingBaseline,closings=overlay.HideCount-closingBaseline;int normalInvalidOperations=overlay.InvalidOperationCount,normalInvariantViolations=overlay.InvariantViolationCount;bool controllerSection=overlay.HasControllerSection;
            await Press(timestamp);overlay.HandlePhysicalInput(new(8,0,0,0,0,0,0));await overlay.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);bool backCloses=!overlay.IsNativeVisible&&!neutral;
            overlay.CloseForSessionEnd();overlay=null;

            var faultResults=new Dictionary<string,bool>();foreach(OverlayFaultPoint fault in Enum.GetValues<OverlayFaultPoint>())faultResults[fault.ToString()]=await VerifyOverlayFaultAsync(fault,stop,log.Write);
            bool unexpectedHide=await VerifyUnexpectedOverlayLossAsync(false,stop,log.Write),hwndDestroyed=await VerifyUnexpectedOverlayLossAsync(true,stop,log.Write),helperExit=await VerifyHelperExitAsync(stop,log.Write),forwardingFailure=VerifyForwardingFailureRollback(log.Write);var resumeRegression=VerifyForwardingResume(log.Write);var transitionTests=await VerifyTransitionInvariantAsync(stop,log.Write);
            var gestureTests=await VerifyGuideGesturesAsync(stop,log.Write);bool closingRelease=VerifyClosingButtonRelease(log.Write);bool passed=gestureTests.Values.All(value=>value)&&quickNavigation&&cursorHidden&&pointerShows&&idleDoesNotHide&&controllerHides&&backCloses&&closingRelease&&transitionTests.Values.All(value=>value)&&controllerSection&&openedBeforeGame&&closedBeforeGame&&reopenedAfterGameLaunch&&closedAfterGameLaunch&&openPass==100&&closePass==100&&openings==100&&closings==100&&callbackStillRegistered&&normalInvalidOperations==0&&normalInvariantViolations==0&&handles.Count==1&&orderViolations==0&&faultResults.Values.All(value=>value)&&unexpectedHide&&hwndDestroyed&&helperExit&&forwardingFailure&&resumeRegression.Passed;
            WriteJson(report,new{Passed=passed,GuideGestures=gestureTests,QuickNavigation=quickNavigation,QuickRowsVisited=quickVisited.Count,CursorHiddenOnGuide=cursorHidden,PointerMovementShowsCursor=pointerShows,IdleControllerKeepsPointerVisible=idleDoesNotHide,ControllerInputHidesCursor=controllerHides,BackCloses=backCloses,ClosingButtonsReleased=closingRelease,FeatureFlag="--controller-virtualization-test",ControllerSection=controllerSection,TransitionInvariant=transitionTests,NativeCallbackRegistered=callbackStillRegistered,CallbackToken=callbackToken,OpenedBeforeGame=openedBeforeGame,ClosedBeforeGame=closedBeforeGame,ReopenedAfterGameLaunch=reopenedAfterGameLaunch,ClosedAfterGameLaunch=closedAfterGameLaunch,Cycles=100,OpenPass=openPass,ClosePass=closePass,ActualShowCalls=openings,ActualHideCalls=closings,InvalidOperationExceptions=normalInvalidOperations,InvariantViolations=normalInvariantViolations,DistinctOverlayHandles=handles.Count,OrderViolations=orderViolations,NeutralBeforeShow=orderViolations==0,ForwardingBeforeHide=orderViolations==0,FaultInjection=faultResults,UnexpectedOverlayHideRestored=unexpectedHide,HwndDestroyedRestored=hwndDestroyed,HelperExitRestored=helperExit,ForwardingFailureRollback=forwardingFailure,ForwardingResume=resumeRegression,Title="CONTROL CENTER TEST"});return passed?0:5;
        }
        catch(Exception ex){WriteJson(report,new{Passed=false,Error=ex.Message});log.Write($"GuideIntegrationTestFailed {ex.GetType().Name}: {ex.Message}");return 5;}
        finally{game?.Close();overlay?.CloseForSessionEnd();guide?.Dispose();}
    }

    private static async Task<Dictionary<string,bool>> VerifyGuideGesturesAsync(EventWaitHandle stop,Action<string> log)
    {
        bool neutral=false;var result=new Dictionary<string,bool>();var view=new ControlCenterTestWindow(value=>{neutral=value;return true;},stop,log,()=>true,()=>true,()=>true,()=>neutral,openingControllerIdentity:"physical-one");
        try
        {
            _=new WindowInteropHelper(view).EnsureHandle();view.Hide();async Task Flush()=>await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);
            view.HandleGuideState(true,0);await Flush();result["NoOpenOnDown"]=!view.IsNativeVisible&&!neutral;await Task.Delay(80);view.HandleGuideState(false,0);await Flush();result["ShortReleaseOpens"]=view.IsOperational&&neutral;
            await Task.Delay(260);view.HandleGuideState(true,0);await Task.Delay(80);view.HandleGuideState(false,0);await Flush();result["ShortReleaseCloses"]=!view.IsNativeVisible&&!neutral;
            view.HandleGuideState(true,0);await Task.Delay(750);await Flush();result["HoldDoesNotOpen"]=!view.IsNativeVisible&&!neutral&&view.GuideFeedbackVisibleForTest;
            view.HandleGuideState(false,0);await Flush();result["HoldCancellation"]=!view.GuideFeedbackVisibleForTest&&!view.IsNativeVisible&&!neutral;
            view.HandleGuideState(true,0);await Task.Delay(80);view.HandleGuideState(false,0);await Flush();view.CloseForConsoleExit();result["ExitReleasesInput"]=!view.IsNativeVisible&&!neutral&&!view.GuideFeedbackVisibleForTest;
            await Task.Delay(260);view.HandleGuideState(true,0);await Task.Delay(80);view.HandleGuideState(false,0);await Flush();result["ReopenAfterExitClose"]=view.IsOperational&&neutral;
            return result;
        }
        finally{view.CloseForSessionEnd();}
    }
    public static Task<int> RunRumbleIntegrationTestAsync(IReadOnlyList<string> args)
    {
        string report=Argument(args,"--report")??Path.Combine(Path.GetTempPath(),"gsh-rumble-integration-test.json");try{object result=ControllerRumbleIntegrationTests.Run();WriteJson(report,result);bool passed=(bool)(result.GetType().GetProperty("Passed")?.GetValue(result)??false);return Task.FromResult(passed?0:6);}catch(Exception ex){WriteJson(report,new{Passed=false,Error=ex.ToString()});return Task.FromResult(6);}
    }

    private static async Task<bool> VerifyOverlayFaultAsync(OverlayFaultPoint fault,EventWaitHandle stop,Action<string> log)
    {
        bool neutral=false;ControlCenterTestWindow? window=null;try{window=new(value=>{neutral=value;return true;},stop,log,()=>true,()=>true,()=>true,()=>neutral,point=>point==fault);_=new WindowInteropHelper(window).EnsureHandle();window.Hide();window.ToggleFromGuideAt(1000,1000);await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);return !neutral&&!window.IsNativeVisible;}finally{window?.CloseForSessionEnd();}
    }

    private static async Task<bool> VerifyUnexpectedOverlayLossAsync(bool destroy,EventWaitHandle stop,Action<string> log)
    {
        bool neutral=false;ControlCenterTestWindow? window=null;try{window=new(value=>{neutral=value;return true;},stop,log,()=>true,()=>true,()=>true,()=>neutral);_=new WindowInteropHelper(window).EnsureHandle();window.Hide();window.ToggleFromGuideAt(1000,1000);await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);if(!neutral)return false;if(destroy)window.DestroyUnexpectedlyForTest();else window.HideUnexpectedlyForTest();await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);return !neutral;}finally{window?.CloseForSessionEnd();}
    }

    private static async Task<Dictionary<string,bool>> VerifyTransitionInvariantAsync(EventWaitHandle stop,Action<string> log)
    {
        bool neutral=false,checkedDuringTransition=false;int resumes=0;ControlCenterTestWindow? window=null;
        try
        {
            window=new(value=>{neutral=value;if(!value)resumes++;if(value){checkedDuringTransition=true;window!.EnforceFailSafeInvariant();}return true;},stop,log,()=>true,()=>true,()=>true,()=>neutral);_=new WindowInteropHelper(window).EnsureHandle();window.Hide();
            window.ToggleFromGuideAt(1000,1000);await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);bool firstOpen=window.IsOperational&&neutral&&resumes==0;
            window.ToggleFromGuideAt(1300,1000);await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);bool close=!window.IsNativeVisible&&!neutral&&resumes==1;
            window.ToggleFromGuideAt(1600,1000);await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);bool reopen=window.IsOperational&&neutral&&resumes==1;
            window.CloseForSessionEnd();window=null;
            bool stableNeutral=true;int stableResumes=0;var stable=new ControlCenterTestWindow(value=>{stableNeutral=value;if(!value)stableResumes++;return true;},stop,log,()=>true,()=>true,()=>true,()=>stableNeutral);_=new WindowInteropHelper(stable).EnsureHandle();stable.Hide();stable.EnforceFailSafeInvariant();bool stableFailSafe=!stableNeutral&&stableResumes==1;
            int before=stableResumes;stable.EnforceFailSafeInvariant();bool stableNoRegression=stableResumes==before;stable.CloseForSessionEnd();
            return new(){["TransitionIgnored"]=checkedDuringTransition&&resumes>=1,["StableInvisibleNeutralResumed"]=stableFailSafe,["SlowFirstOpenCompletes"]=firstOpen,["CloseResumesForwarding"]=close,["NextOpenCompletes"]=reopen,["StableWatchdogUnchanged"]=stableNoRegression};
        }
        finally{window?.CloseForSessionEnd();}
    }

    private static async Task<bool> VerifyHelperExitAsync(EventWaitHandle stop,Action<string> log)
    {
        bool neutral=false;ControlCenterTestWindow? window=null;try{window=new(value=>{neutral=value;return true;},stop,log,()=>true,()=>true,()=>true,()=>neutral);_=new WindowInteropHelper(window).EnsureHandle();window.Hide();window.ToggleFromGuideAt(1000,1000);await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);window.CloseForSessionEnd();return !neutral;}finally{window?.CloseForSessionEnd();}
    }

    private static bool VerifyForwardingFailureRollback(Action<string> log)
    {
        bool hidden=true,rollback=false;using var sink=new TestVirtualControllerSink();using var engine=new ControllerForwardingEngine(sink,log:log);var guard=new ControllerFailSafeGuard(()=>engine.IsAlive,()=>hidden,_=>{hidden=false;rollback=true;},log);engine.InjectFailureForTest(new InvalidOperationException("Injected forwarding worker exception"));if(!SpinWait.SpinUntil(()=>!engine.IsAlive,1000))return false;guard.Check("integrated forwarding fault");return rollback&&!hidden;
    }

    private static ForwardingResumeRegressionResult VerifyForwardingResume(Action<string> log)
    {
        using var sink=new TestVirtualControllerSink();using var engine=new ControllerForwardingEngine(sink,log:log);var random=new Random(110);int passes=0;bool smallDrift=false,movedStick=false,heldA=false,noNewReading=true;
        for(int cycle=0;cycle<100;cycle++)
        {
            ControllerState state=cycle switch
            {
                0=>new(0,0,0,.08f,0,0,-.07f),
                1=>new(0,0,0,.5f,0,0,0),
                2=>new(0x4,0,0,0,0,0,0),
                _=>new((cycle%4)==0?0x4u:0,(float)random.NextDouble(),(float)random.NextDouble(),(float)(random.NextDouble()*2-1),(float)(random.NextDouble()*2-1),(float)(random.NextDouble()*2-1),(float)(random.NextDouble()*2-1))
            };
            long beforePublish=engine.ForwardedSamples;engine.Publish(new(state,(ulong)Stopwatch.GetTimestamp()));bool prepared=SpinWait.SpinUntil(()=>engine.ForwardedSamples>beforePublish,1000)&&sink.LastState==state;
            bool neutralized=engine.SetNeutralized(true)&&sink.IsNeutral;long beforeResume=engine.ForwardedSamples;long submissionsBeforeResume=sink.StateSubmissions;bool resumed=engine.SetNeutralized(false);bool immediate=resumed&&engine.ForwardedSamples>beforeResume&&sink.StateSubmissions>submissionsBeforeResume&&sink.LastState==state;
            bool passed=prepared&&neutralized&&immediate;if(passed)passes++;if(cycle==0)smallDrift=passed;if(cycle==1)movedStick=passed;if(cycle==2)heldA=passed;noNewReading&=immediate;
        }
        bool invariant=passes==100&&engine.IsAlive&&!engine.IsNeutralized;bool guideExcluded=ControllerVirtualizationInputPolicy.ForwardGameplayButtons(0x2FFF,1)==0x2FFF;var result=new ForwardingResumeRegressionResult(smallDrift&&movedStick&&heldA&&noNewReading&&invariant&&guideExcluded,smallDrift,movedStick,heldA,noNewReading,100,passes,invariant,guideExcluded);log($"ForwardingResumeRegression {JsonSerializer.Serialize(result)}");return result;
    }

    private static bool VerifyClosingButtonRelease(Action<string> log)
    {
        using var sink=new TestVirtualControllerSink();using var engine=new ControllerForwardingEngine(sink,log:log);
        engine.SetNeutralized(true);engine.Publish(new(new(8,0,0,0,0,0,0),1));engine.SuppressHeldButtonsUntilRelease();
        if(!engine.SetNeutralized(false)||sink.LastState.Buttons!=0)return false;
        long before=engine.ForwardedSamples;engine.Publish(new(default,2));if(!SpinWait.SpinUntil(()=>engine.ForwardedSamples>before,1000))return false;
        before=engine.ForwardedSamples;engine.Publish(new(new(8,0,0,0,0,0,0),3));return SpinWait.SpinUntil(()=>engine.ForwardedSamples>before,1000)&&sink.LastState.Buttons==8;
    }
    private static bool WaitNeutral(int slot,TimeSpan timeout){var watch=Stopwatch.StartNew();do{if(XInputApi.TryGetState((uint)slot,out var state)&&XInputApi.IsNeutral(state.Gamepad))return true;Thread.SpinWait(32);}while(watch.Elapsed<timeout);return false;}
    private static string[] WaitForNewVirtualDevices(IReadOnlyCollection<string> before,TimeSpan timeout)
    {
        var watch=Stopwatch.StartNew();do{var current=HidMaestroPnp.ListInstanceStrings();var added=current.Where(value=>!before.Contains(value,StringComparer.OrdinalIgnoreCase)).ToArray();if(added.Length>0)return added;Thread.Sleep(50);}while(watch.Elapsed<timeout);return [];
    }
    private static bool IsAlive(int pid){try{using var process=Process.GetProcessById(pid);return !process.HasExited;}catch(ArgumentException){return false;}}
    private static IReadOnlyList<ControllerControlCenterItem> ReadControllerInventory(string path){try{return JsonSerializer.Deserialize<ControllerControlCenterItem[]>(File.ReadAllText(path))??[];}catch(IOException){return [];}catch(JsonException){return [];}}
    private static ControlCenterQuickSnapshot? ReadQuickSnapshot(string path){try{return JsonSerializer.Deserialize<ControlCenterQuickSnapshot>(File.ReadAllText(path));}catch(Exception ex)when(ex is IOException or JsonException){return null;}}
    private static async Task SendQuickCommand(HelperOptions options,ControlCenterQuickCommand command)
    {
        var requireAcknowledgment=command.RequestId is not null&&ReadQuickSnapshot(options.StatusFile+".quick.json")?.CommandProtocolVersion>=1;
        File.AppendAllText(options.StatusFile+".quick.commands",JsonSerializer.Serialize(requireAcknowledgment?command:command with{RequestId=null})+"\n",new UTF8Encoding(false));using var signal=EventWaitHandle.OpenExisting($"Local\\GSH.ControllerVirtualization.Quick.{options.SessionId}");signal.Set();
        if(!requireAcknowledgment)return;
        var started=Stopwatch.StartNew();
        var limit=ControlCenterQuickCommandLimits.Acknowledgment(command.Key);
        while(started.Elapsed<limit)
        {
            var state=ReadQuickSnapshot(options.StatusFile+".quick.json");
            if(state is{} completed&&completed.CompletedCommandId==command.RequestId){if(completed.PerformanceError is{} error)throw new InvalidOperationException(error);return;}
            await Task.Delay(50);
        }
        throw new InvalidOperationException("SYNCORE no confirmó la aplicación del ajuste.");
    }
    private static void StartWatchdog(HelperOptions options,ControllerVirtualizationLog log)
    {
        string executable=Environment.ProcessPath??throw new InvalidOperationException("Host del helper no disponible para watchdog.");var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true};
        if(Path.GetFileName(executable).Equals("dotnet.exe",StringComparison.OrdinalIgnoreCase)){string assembly=Assembly.GetEntryAssembly()?.Location??throw new InvalidOperationException("Assembly del helper no disponible.");info.ArgumentList.Add(assembly);}
        Add(info,ControllerVirtualizationFeature.WatchdogArgument,"--watch-pid",Environment.ProcessId.ToString(),"--journal-file",options.JournalFile,"--log-file",options.LogFile+".watchdog");
        _=Process.Start(info)??throw new InvalidOperationException("No se inició el watchdog de rollback.");log.Write("WatchdogStarted");
    }
    private static void Add(ProcessStartInfo info,params string[] values){foreach(string value in values)info.ArgumentList.Add(value);}
    private static string? Argument(IReadOnlyList<string> args,string name){for(int i=0;i+1<args.Count;i++)if(args[i].Equals(name,StringComparison.OrdinalIgnoreCase))return args[i+1];return null;}
    private static ControllerVirtualizationHelperStatus? ReadStatus(string path){try{return File.Exists(path)?JsonSerializer.Deserialize<ControllerVirtualizationHelperStatus>(File.ReadAllText(path)):null;}catch{return null;}}
    private static void WriteJson<T>(string path,T value){Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);string temporary=path+".tmp";File.WriteAllText(temporary,JsonSerializer.Serialize(value),new UTF8Encoding(false));File.Move(temporary,path,true);}

    private sealed record HelperOptions(string SessionId,int ParentPid,string ReadyEvent,string ActivateEvent,string ActivatedEvent,string DeactivateEvent,string DeactivatedEvent,string StopEvent,string StatusFile,string JournalFile,string LogFile,string MainExe,bool CrashAfterReady)
    {
        public static HelperOptions Parse(IReadOnlyList<string> args)=>new(Required(args,"--session-id"),int.Parse(Required(args,"--parent-pid")),Required(args,"--ready-event"),Required(args,"--activate-event"),Required(args,"--activated-event"),Required(args,"--deactivate-event"),Required(args,"--deactivated-event"),Required(args,"--stop-event"),Required(args,"--status-file"),Required(args,"--journal-file"),Required(args,"--log-file"),Required(args,"--main-exe"),args.Any(value=>value.Equals("--crash-after-ready",StringComparison.OrdinalIgnoreCase)));
    }
    private sealed record WatchdogOptions(int WatchPid,string JournalFile,string LogFile){public static WatchdogOptions Parse(IReadOnlyList<string> args)=>new(int.Parse(Required(args,"--watch-pid")),Required(args,"--journal-file"),Required(args,"--log-file"));}
    private static string Required(IReadOnlyList<string> args,string name)=>Argument(args,name)??throw new InvalidDataException($"Falta {name}.");
}

internal sealed record PhysicalControllerId(string InstancePath,string ContainerPath,ushort VendorId,ushort ProductId);
internal sealed class HidHideClient(string executable,Action<string>? log=null)
{
    public void EnsureUsable(){if(!File.Exists(executable))throw new FileNotFoundException("HidHide no está instalado.",executable);_ = Run("--cloak-state");_ = Run("--dev-gaming");}
    public HidHideSnapshot Snapshot(string mainApp,string helperApp,string physical){string apps=Run("--app-list");return new(IsCloakOn(),Contains(apps,mainApp),Contains(apps,helperApp),Contains(Run("--dev-list"),physical),mainApp,helperApp,physical);}
    public PhysicalControllerId ResolvePhysicalController(ushort vendorId,ushort productId)
    {
        using var document=JsonDocument.Parse(Run("--dev-gaming"));var candidates=new List<PhysicalControllerId>();
        foreach(var group in document.RootElement.EnumerateArray())foreach(var device in group.GetProperty("devices").EnumerateArray())
        {
            if(device.TryGetProperty("present",out var present)&&!present.GetBoolean())continue;if(device.TryGetProperty("gamingDevice",out var gaming)&&!gaming.GetBoolean())continue;
            string instance=device.GetProperty("deviceInstancePath").GetString()??"",container=device.GetProperty("baseContainerDeviceInstancePath").GetString()??"";
            if(instance.StartsWith("HIDMAESTRO\\",StringComparison.OrdinalIgnoreCase)||container.StartsWith("HIDMAESTRO\\",StringComparison.OrdinalIgnoreCase))continue;
            if(HidHidePhysicalControllerResolver.TryReadVidPid(instance,container,out ushort candidateVendorId,out ushort candidateProductId))candidates.Add(new(instance,container,candidateVendorId,candidateProductId));
        }
        var selected=HidHidePhysicalControllerResolver.Resolve(vendorId,productId,candidates.Select(value=>new HidHidePhysicalEndpoint(value.InstancePath,value.ContainerPath,value.VendorId,value.ProductId)).ToArray());
        return new(selected.InstancePath,selected.ContainerPath,selected.VendorId,selected.ProductId);
    }
    public void Apply(HidHideMutationPlan plan,string physical){foreach(string app in plan.ApplicationsToAdd)Ensure("--app-reg",app);if(plan.HidePhysical)Ensure("--dev-hide",physical);if(plan.EnableCloak)Ensure("--cloak-on");}
    public void VerifyIsolated(string mainApp,string helperApp,string physical){string apps=Run("--app-list");if(!IsCloakOn()||!Contains(apps,mainApp)||!Contains(apps,helperApp)||!Contains(Run("--dev-list"),physical))throw new InvalidOperationException("HidHide no confirmó aislamiento físico.");}
    public void Restore(HidHideMutationPlan plan,string physical){if(plan.HidePhysical)Ensure("--dev-unhide",physical);foreach(string app in plan.ApplicationsToAdd)Ensure("--app-unreg",app);if(plan.EnableCloak)Ensure("--cloak-off");}
    public void VerifyRestored(RollbackJournal journal)
    {
        bool cloak=IsCloakOn();string apps=Run("--app-list"),devices=Run("--dev-list");if(cloak!=journal.PriorCloak)throw new InvalidOperationException("El estado cloak previo no fue restaurado.");
        if(journal.HidePhysical&&Contains(devices,journal.PhysicalInstancePath))throw new InvalidOperationException("El mando físico continúa oculto.");foreach(string app in journal.ApplicationsAdded)if(Contains(apps,app))throw new InvalidOperationException("Persistió una aplicación temporal en HidHide: "+app);
    }
    public void TryRun(params string[] args){try{_ = Run(args);}catch(Exception ex){log?.Invoke($"HidHide rollback {args[0]} failed: {ex.Message}");}}
    private bool IsCloakOn()=>Run("--cloak-state").Contains("--cloak-on",StringComparison.OrdinalIgnoreCase);
    private string Run(params string[] args)
    {
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(string arg in args)info.ArgumentList.Add(arg);
        using var process=Process.Start(info)??throw new InvalidOperationException("No se inició HidHideCLI.");string output=process.StandardOutput.ReadToEnd(),error=process.StandardError.ReadToEnd();if(!process.WaitForExit(10_000)||process.ExitCode!=0)throw new InvalidOperationException($"HidHideCLI {args[0]} falló ({process.ExitCode}): {output} {error}".Trim());return output.Trim();
    }
    private void Ensure(params string[] args)=>_ = Run(args);
    private static bool Contains(string output,string value)=>output.Contains(value,StringComparison.OrdinalIgnoreCase);
}

internal static class HidMaestroPnp
{
    private const uint FilterEnumerator=0x00000100;
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]private static extern int CM_Get_Device_ID_List_SizeW(out uint length,string filter,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]private static extern int CM_Get_Device_ID_ListW(string filter,char[] buffer,uint length,uint flags);
    public static string[] ListInstanceStrings()
    {
        if(CM_Get_Device_ID_List_SizeW(out uint length,"HIDMaestro",FilterEnumerator)!=0||length<=1)return [];var buffer=new char[length];if(CM_Get_Device_ID_ListW("HIDMaestro",buffer,length,FilterEnumerator)!=0)return [];
        return new string(buffer).Split('\0',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
    }

}

internal sealed class ControllerFailSafeGuard(Func<bool> forwardingAlive,Func<bool> physicalHidden,Action<string> rollback,Action<string>? log=null)
{
    public bool Check(string reason)
    {
        if(!physicalHidden()||forwardingAlive())return true;
        log?.Invoke($"INVARIANT VIOLATION PhysicalHidden=true ForwardingAlive=false Reason={reason}");
        try{rollback(reason);log?.Invoke("HIDHIDE ROLLBACK COMPLETED BY FORWARDING WATCHDOG");}
        catch(Exception ex){log?.Invoke($"HIDHIDE ROLLBACK FAILED {ex.GetType().Name}: {ex.Message}");}
        return false;
    }
}

internal sealed class TestVirtualControllerSink:IVirtualControllerSink
{
    private readonly object sync=new();private ControllerState lastState;private long stateSubmissions;private bool neutral=true;
    public string Id=>"TEST:VIRTUAL";public int XInputSlot=>0;public ControllerState LastState{get{lock(sync)return lastState;}}public long StateSubmissions{get{lock(sync)return stateSubmissions;}}public bool IsNeutral{get{lock(sync)return neutral;}}
    public void Submit(ControllerState state){lock(sync){lastState=state;stateSubmissions++;neutral=state.IsNeutral;}}public void SubmitNeutral(){lock(sync){lastState=default;neutral=true;}}public void Dispose(){}
}

internal enum OverlayFaultPoint{BeforeNeutralize,AfterNeutralize,BeforeShow,Show,SetWindowPos,AfterShow,Dispatcher}

internal sealed class ControlCenterTestWindow:Window
{
    private readonly Func<bool,bool> setNeutralized;private readonly EventWaitHandle stop;private readonly Action<string>? log;private readonly Func<bool> callbackRegistered,forwardingAlive,physicalHidden,virtualNeutral;private readonly GuideOverlayToggleState toggleState=new();private readonly Func<OverlayFaultPoint,bool>? injectFault;private readonly ControllerControlCenterPresenter controllers;private readonly ControlCenterView controlCenter=new();private readonly DispatcherTimer controllerRefreshTimer=new(){Interval=TimeSpan.FromSeconds(15)};private nint hwnd;private int wpfVisible,transition,guidePresses;private bool sessionEnding,allowUnexpectedClose;private readonly Func<IReadOnlyList<ControllerControlCenterItem>>? inventory;private nint returnWindow;private uint priorButtons;private ControllerState cursorInputState;private readonly ConsoleCursorVisibilityController cursorVisibility=new();private readonly Func<ControlCenterQuickSnapshot?>? quickSnapshot;private readonly string? openingControllerIdentity;private readonly GuidePressPresenter guideGesture;private uint quickDirection;private readonly ControlCenterDirectionRepeat heldNavigation=new();
    public ControlCenterTestWindow(ControllerForwardingEngine forwarding,EventWaitHandle stop,Action<string>? log,Func<bool> callbackRegistered,Func<bool> forwardingAlive,Func<bool> physicalHidden)
        :this(value=>forwarding.SetNeutralized(value),stop,log,callbackRegistered,forwardingAlive,physicalHidden,()=>forwarding.IsNeutralized){}
    internal ControlCenterTestWindow(Func<bool,bool> setNeutralized,EventWaitHandle stop,Action<string>? log,Func<bool> callbackRegistered,Func<bool>? forwardingAlive=null,Func<bool>? physicalHidden=null,Func<bool>? virtualNeutral=null,Func<OverlayFaultPoint,bool>? injectFault=null,Func<IReadOnlyList<ControllerControlCenterItem>>? inventory=null,Func<ControlCenterQuickSnapshot?>? quickSnapshot=null,Func<ControlCenterQuickCommand,Task>? quickApply=null,string? openingControllerIdentity=null)
    {
        this.openingControllerIdentity=openingControllerIdentity;guideGesture=new(identity=>{controlCenter.SetOpeningController(identity);ToggleFromGuide(0);},()=>this.quickSnapshot?.Invoke()?.Theme??"Predeterminado",log);this.quickSnapshot=quickSnapshot;if(quickApply is not null)controlCenter.Configure(quickApply);this.inventory=inventory;this.setNeutralized=setNeutralized;this.stop=stop;this.log=log;this.callbackRegistered=callbackRegistered;this.forwardingAlive=forwardingAlive??(()=>true);this.physicalHidden=physicalHidden??(()=>false);this.virtualNeutral=virtualNeutral??(()=>false);this.injectFault=injectFault;controllers=new(new ControllerBatteryTelemetry(new XInputControllerBatterySource(new WindowsXInputControllerBatteryApi())));controllers.Changed+=ControllersChanged;controllerRefreshTimer.Interval=TimeSpan.FromSeconds(1);controllerRefreshTimer.Tick+=(_,_)=>{if(this.inventory is not null)controlCenter.SetItems(this.inventory());else controllers.Tick();RefreshQuickState();_=controlCenter.RefreshAudioAsync();};Title="CONTROL CENTER";overlayWorkArea=SystemParameters.WorkArea;ControlCenterWindowLayout.Configure(this,controlCenter,overlayWorkArea);WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Topmost=true;ShowInTaskbar=false;Background=Brushes.Transparent;Foreground=Brushes.White;WindowStartupLocation=WindowStartupLocation.Manual;Content=controlCenter;
        SizeChanged+=(_,_)=>ControlCenterWindowLayout.Center(this,overlayWorkArea);navigationTimer.Tick+=(_,_)=>RepeatNavigation();
        Activated+=(_,_)=>ApplyCursorVisibility();
        PreviewMouseMove+=(_,_)=>HandlePointerMove(OverlayNativeWindow.PointerPosition());
        PreviewMouseDown+=(_,_)=>{cursorVisibility.RegisterPointerAction();ApplyCursorVisibility();};
        PreviewMouseWheel+=(_,_)=>{cursorVisibility.RegisterPointerAction();ApplyCursorVisibility();};
        PreviewKeyDown+=(_,args)=>{if(args.Key==System.Windows.Input.Key.Escape){CloseFromBack();args.Handled=true;}};
        SourceInitialized+=(_,_)=>{hwnd=new WindowInteropHelper(this).Handle;HwndSource.FromHwnd(hwnd)?.AddHook(WindowMessage);log?.Invoke($"OVERLAY WINDOW CREATED Hwnd=0x{hwnd:X}");};
        IsVisibleChanged+=(_,_)=>{Volatile.Write(ref wpfVisible,IsVisible?1:0);LogState("VisibilityChanged");if(Volatile.Read(ref transition)==0&&!IsVisible)ResumeForwardingFailSafe("window hidden unexpectedly");};
        Deactivated+=(_,_)=>{LogState("Deactivated");if(Volatile.Read(ref transition)==0)ResumeForwardingFailSafe("window deactivated");};
        Closed+=(_,_)=>{guideGesture.Dispose();navigationTimer.Stop();controllerRefreshTimer.Stop();controllers.Changed-=ControllersChanged;controllers.Dispose();};
        Closed+=(_,_)=>{Volatile.Write(ref wpfVisible,0);LogState("Closed");ResumeForwardingFailSafe("window closed");};
        Closing+=(_,eventArgs)=>{if(sessionEnding||allowUnexpectedClose)return;eventArgs.Cancel=true;ResumeForwardingFailSafe("Close intercepted");Hide();};
    }
    private Rect overlayWorkArea;
    private readonly DispatcherTimer navigationTimer=new(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(25)};
    private void RepeatNavigation()
    {
        if(Volatile.Read(ref wpfVisible)==0)return;
        var direction=heldNavigation.Poll(Volatile.Read(ref quickDirection),Stopwatch.GetTimestamp(),Stopwatch.Frequency);if(direction==0)return;
        var action=(direction&0x40)!=0?ControlCenterNavigation.Up:(direction&0x80)!=0?ControlCenterNavigation.Down:(direction&0x100)!=0?ControlCenterNavigation.Left:ControlCenterNavigation.Right;
        controlCenter.Navigate(action);
    }
    internal nint NativeHandle=>hwnd;
    internal bool HasControllerSection=>controlCenter.HasControllerSection;
    internal int ControllerRowCount=>controlCenter.ItemCount;
    internal bool IsNativeVisible=>hwnd!=0&&OverlayNativeWindow.IsVisible(hwnd);
    internal bool IsOperational=>Volatile.Read(ref wpfVisible)!=0&&OverlayNativeWindow.IsOperational(hwnd);
    internal int ShowCount{get;private set;}internal int HideCount{get;private set;}internal int InvalidOperationCount{get;private set;}internal int InvariantViolationCount{get;private set;}
    internal void HandleGuideState(bool down,ulong timestamp){log?.Invoke($"GUIDE dispatch Down={down} Timestamp={timestamp}");var state=new GuideButtonState(down,openingControllerIdentity??"",Stopwatch.GetTimestamp());Dispatcher.BeginInvoke(()=>{if(quickSnapshot?.Invoke()?.ConsoleExiting==true){guideGesture.Cancel();return;}guideGesture.Observe(state);});}
    internal void CancelGuideFeedback()=>guideGesture.Cancel();
    internal void CloseForConsoleExit(){guideGesture.Cancel();CloseFromBack();if(virtualNeutral()||IsNativeVisible)ResumeForwardingFailSafe("console exit");if(virtualNeutral()||IsNativeVisible)throw new InvalidOperationException("Control Center no liberó el mando al salir.");}
    public void ToggleFromGuide(ulong timestamp)=>ToggleFromGuideAt(Stopwatch.GetTimestamp(),Stopwatch.Frequency);
    internal void ToggleFromGuideAt(long timestamp,long frequency)
    {
        int press=Interlocked.Increment(ref guidePresses);log?.Invoke($"GUIDE PRESS #{press}");LogState("STATE before");if(!toggleState.TryAcceptPress(timestamp,frequency)){log?.Invoke("GUIDE DEBOUNCE: IGNORED");return;}log?.Invoke($"OVERLAY requested={(toggleState.IsOpen?"Open":"Closed")} hwnd=0x{hwnd:X}");
        try{var operation=Dispatcher.BeginInvoke(DispatcherPriority.Send,ApplyRequestedState);_ = operation.Task.ContinueWith(task=>{if(task.IsFaulted||task.IsCanceled)ResumeForwardingFailSafe("dispatcher operation failed");},TaskScheduler.Default);}catch(Exception ex){log?.Invoke($"Dispatcher exception {ex.GetType().Name}: {ex.Message}");ResumeForwardingFailSafe("dispatcher exception");}
    }
    private void ApplyRequestedState()
    {
        if(!toggleState.IsOpen)controlCenter.CancelChoice();
        Interlocked.Exchange(ref transition,1);try
        {
            Inject(OverlayFaultPoint.Dispatcher);
            if(toggleState.IsOpen)OpenOverlay();else CloseOverlay();
            LogState("STATE after");
        }
        catch(Exception ex){if(ex is InvalidOperationException)InvalidOperationCount++;log?.Invoke($"OVERLAY LIFECYCLE FAILED {ex.GetType().Name}: {ex.Message}");ResumeForwardingFailSafe("overlay transition exception");}
        finally{Interlocked.Exchange(ref transition,0);}
    }
    private void OpenOverlay()
    {
        if(hwnd==0||!OverlayNativeWindow.Exists(hwnd))throw new InvalidOperationException("HWND no disponible antes de neutralizar.");Inject(OverlayFaultPoint.BeforeNeutralize);
        if(!setNeutralized(true))throw new InvalidOperationException("No se pudo neutralizar el virtual.");log?.Invoke("NEUTRALIZED");Inject(OverlayFaultPoint.AfterNeutralize);Inject(OverlayFaultPoint.BeforeShow);Inject(OverlayFaultPoint.Show);
        Opacity=0;returnWindow=OverlayNativeWindow.Foreground();OverlayNativeWindow.PrepareMonitor(hwnd,returnWindow);overlayWorkArea=OverlayNativeWindow.WorkArea(returnWindow,this);controlCenter.BeginNavigation();ControlCenterWindowLayout.Prepare(this,controlCenter,overlayWorkArea);if(inventory is not null)controlCenter.SetItems(inventory());else controllers.Open();controllerRefreshTimer.Start();
        cursorVisibility.SetPointerPosition(OverlayNativeWindow.PointerPosition());cursorVisibility.RegisterControllerInput();ApplyCursorVisibility();
        RefreshQuickState();
        Show();UpdateLayout();overlayWorkArea=OverlayNativeWindow.WorkArea(returnWindow,this);ControlCenterWindowLayout.Prepare(this,controlCenter,overlayWorkArea);UpdateLayout();ControlCenterWindowLayout.Center(this,overlayWorkArea);Opacity=1;navigationTimer.Start();quickDirection=0;ShowCount++;WindowState=WindowState.Normal;Topmost=true;Inject(OverlayFaultPoint.SetWindowPos);OverlayNativeWindow.ShowTopmost(hwnd);Activate();controlCenter.BeginNavigation();Inject(OverlayFaultPoint.AfterShow);
        if(!IsOperational)throw new InvalidOperationException("Overlay no quedó visible y operativo.");log?.Invoke("OVERLAY SHOWN");log?.Invoke($"CALLBACK STILL REGISTERED={callbackRegistered().ToString().ToLowerInvariant()}");
    }
    private void CloseOverlay()
    {
        if(!setNeutralized(false))throw new InvalidOperationException("No se pudo reanudar forwarding.");log?.Invoke("FORWARDING RESUMED");if(!forwardingAlive())throw new InvalidOperationException("Forwarding no está vivo antes de ocultar overlay.");
        navigationTimer.Stop();quickDirection=0;controllerRefreshTimer.Stop();controllers.Close();
        Hide();HideCount++;OverlayNativeWindow.RestoreForeground(returnWindow);if(IsNativeVisible)throw new InvalidOperationException("Hide dejó visible el HWND.");log?.Invoke("OVERLAY HIDDEN");log?.Invoke($"CALLBACK STILL REGISTERED={callbackRegistered().ToString().ToLowerInvariant()}");
    }
    internal void HandlePhysicalInput(ControllerState state){var previous=Interlocked.Exchange(ref priorButtons,state.Buttons);var old=cursorInputState;cursorInputState=state;if(Volatile.Read(ref wpfVisible)!=0&&((state.Buttons&~previous)!=0||Math.Abs(state.LeftX-old.LeftX)>.1f||Math.Abs(state.LeftY-old.LeftY)>.1f||Math.Abs(state.RightX-old.RightX)>.1f||Math.Abs(state.RightY-old.RightY)>.1f||Math.Abs(state.LeftTrigger-old.LeftTrigger)>.05f||Math.Abs(state.RightTrigger-old.RightTrigger)>.05f))Dispatcher.BeginInvoke(()=>{cursorVisibility.RegisterControllerInput();ApplyCursorVisibility();});if((state.Buttons&8)!=0&&(previous&8)==0&&Volatile.Read(ref wpfVisible)!=0)Dispatcher.BeginInvoke(CloseFromBack);uint direction=(state.Buttons&0x3C0)|(state.LeftY>.55f?0x40u:state.LeftY<-.55f?0x80u:0u)|(state.LeftX>.55f?0x200u:state.LeftX<-.55f?0x100u:0u);Volatile.Write(ref quickDirection,direction);
if(Volatile.Read(ref wpfVisible)!=0){uint pressed=state.Buttons&~previous&4;ControlCenterNavigation? action=(pressed&0x40)!=0?ControlCenterNavigation.Up:(pressed&0x80)!=0?ControlCenterNavigation.Down:(pressed&0x100)!=0?ControlCenterNavigation.Left:(pressed&0x200)!=0?ControlCenterNavigation.Right:(pressed&4)!=0?ControlCenterNavigation.Accept:null;if(action is {} selected)Dispatcher.BeginInvoke(()=>{cursorVisibility.RegisterControllerInput();ApplyCursorVisibility();controlCenter.Navigate(selected);});} }
    private void RefreshQuickState(){if(quickSnapshot?.Invoke() is {} value)controlCenter.SetQuickSnapshot(value);}
    internal void HandlePointerMove(Point position){if(cursorVisibility.RegisterPointerMove(position))ApplyCursorVisibility();}
    private void ApplyCursorVisibility(){ForceCursor=true;controlCenter.ForceCursor=true;Cursor=controlCenter.Cursor=cursorVisibility.IsHidden?System.Windows.Input.Cursors.None:System.Windows.Input.Cursors.Arrow;}
    private void CloseFromBack(){if(controlCenter.HandleBack())return;if(!toggleState.IsOpen)return;toggleState.ForceClosed();ApplyRequestedState();}
    private void ControllersChanged(object? sender,EventArgs e)
    {
        controlCenter.SetItems(controllers.Items);
    }
    internal void EnforceFailSafeInvariant(){if(Volatile.Read(ref transition)!=0)return;if(virtualNeutral()&&!IsOperational){InvariantViolationCount++;ResumeForwardingFailSafe("invariant overlayInvisible && virtualNeutral");}}
    private void ResumeForwardingFailSafe(string reason)
    {
        navigationTimer.Stop();quickDirection=0;controllerRefreshTimer.Stop();controllers.Close();
        if(!virtualNeutral()&&!toggleState.IsOpen)return;log?.Invoke($"FAIL-SAFE RESUME Reason={reason}");bool resumed=false;try{resumed=setNeutralized(false);}catch(Exception ex){log?.Invoke($"ResumeForwarding exception {ex.GetType().Name}: {ex.Message}");}if(resumed){toggleState.ForceClosed();log?.Invoke("FORWARDING RESUMED BY FAIL-SAFE");}else{log?.Invoke("FORWARDING RESUME FAILED");stop.Set();}LogState("STATE after fail-safe");
        try{if(Dispatcher.CheckAccess()){if(IsVisible)Hide();}else _=Dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(()=>{if(IsVisible)Hide();}));}catch(Exception ex){log?.Invoke($"FailSafe Hide exception {ex.GetType().Name}: {ex.Message}");}
    }
    private void Inject(OverlayFaultPoint point){if(injectFault?.Invoke(point)==true)throw new InvalidOperationException($"Injected {point}");}
    private void LogState(string label)=>log?.Invoke($"{label} ForwardingAlive={forwardingAlive()} VirtualNeutral={virtualNeutral()} PhysicalHidden={physicalHidden()} OverlayRequested={toggleState.IsOpen} Hwnd=0x{hwnd:X} NativeVisible={IsNativeVisible} WpfVisible={Volatile.Read(ref wpfVisible)!=0}");
    internal void LogExternalState(string label)=>LogState(label);
    private nint WindowMessage(nint window,int message,nint wParam,nint lParam,ref bool handled){if(message==0x0082){log?.Invoke("HWND destroyed");hwnd=0;ResumeForwardingFailSafe("HWND destroyed");}return 0;}
    internal bool GuideFeedbackVisibleForTest=>guideGesture.IsFeedbackVisible;
    internal string FocusedQuickKeyForTest=>controlCenter.FocusedQuickKey;
    internal int QuickControlCountForTest=>controlCenter.QuickControlCount;
    internal void HideUnexpectedlyForTest()=>Hide();
    internal void DestroyUnexpectedlyForTest(){allowUnexpectedClose=true;Close();}
    internal void CloseForSessionEnd(){LogState("helper exit");ResumeForwardingFailSafe("helper exit");guideGesture.Dispose();sessionEnding=true;Close();}
}

internal static class OverlayNativeWindow
{
    [StructLayout(LayoutKind.Sequential)]private struct ScreenRect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]private struct MonitorInfo{public int Size;public ScreenRect Monitor,Work;public uint Flags;}
    [DllImport("user32.dll")]private static extern nint MonitorFromWindow(nint window,uint flags);
    [DllImport("user32.dll")]private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
    internal static Rect WorkArea(nint game,Window overlay)
    {
        var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
        if(!GetMonitorInfo(MonitorFromWindow(game,2),ref info))return SystemParameters.WorkArea;
        var transform=PresentationSource.FromVisual(overlay)?.CompositionTarget?.TransformFromDevice??Matrix.Identity;
        return new Rect(transform.Transform(new Point(info.Work.Left,info.Work.Top)),transform.Transform(new Point(info.Work.Right,info.Work.Bottom)));
    }
    internal static void PrepareMonitor(nint window,nint game)
    {
        var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
        if(GetMonitorInfo(MonitorFromWindow(game,2),ref info))SetWindowPos(window,0,info.Work.Left,info.Work.Top,0,0,0x0001|0x0004|0x0010);
    }
    [StructLayout(LayoutKind.Sequential)]private struct PointerPoint{public int X,Y;}
    [DllImport("user32.dll")]private static extern bool GetCursorPos(out PointerPoint point);
    public static Point PointerPosition(){GetCursorPos(out var point);return new(point.X,point.Y);}
    [DllImport("user32.dll")]private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]private static extern bool SetForegroundWindow(nint window);
    public static nint Foreground()=>GetForegroundWindow();
    public static void RestoreForeground(nint window){if(Exists(window))SetForegroundWindow(window);}
    private static readonly nint HwndTopmost=new(-1);private const uint NoMove=0x0002,NoSize=0x0001,ShowWindow=0x0040;
    [DllImport("user32.dll",SetLastError=true)]private static extern bool SetWindowPos(nint window,nint insertAfter,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]private static extern bool IsWindow(nint window);
    public static bool IsVisible(nint window)=>IsWindowVisible(window);
    public static bool Exists(nint window)=>window!=0&&IsWindow(window);
    public static bool IsOperational(nint window)=>Exists(window)&&IsWindowVisible(window);
    public static void ShowTopmost(nint window){if(window==0||!SetWindowPos(window,HwndTopmost,0,0,0,0,NoMove|NoSize|ShowWindow))throw new Win32Exception(Marshal.GetLastWin32Error(),"No se pudo reinsertar CONTROL CENTER TEST en la banda TopMost.");}
}

internal sealed unsafe class GameInputGuideCallbackProbe:IDisposable
{
    private const uint SystemGuide=1,BackgroundInput=0x40,BackgroundGuide=0x80;private static readonly Guid InterfaceId=new("20EFC1C7-5D9A-43BA-B26F-B807FA48609C");private readonly nint module,instance;private readonly SystemButtonCallback callback;private ulong token;private bool disposed;
    private GameInputGuideCallbackProbe(nint module,nint instance,Action<string>? log)
    {
        this.module=module;this.instance=instance;callback=(_,_,_,_,_,_)=>{};nint pointer=Marshal.GetFunctionPointerForDelegate(callback);fixed(ulong* target=&token){int hr=((delegate* unmanaged[Stdcall]<nint,nint,uint,nint,nint,ulong*,int>)Method(instance,9))(instance,0,SystemGuide,0,pointer,target);log?.Invoke($"GUIDE TEST REGISTRATION: {(hr>=0&&token!=0?"PASS":"FAIL")} HRESULT=0x{hr:X8} Token={token}");Marshal.ThrowExceptionForHR(hr);}if(token==0)throw new InvalidOperationException("El callback Guide de prueba no devolvió token.");
    }
    public ulong Token=>token;public bool IsRegistered=>!disposed&&token!=0;
    public static GameInputGuideCallbackProbe Register(Action<string>? log)
    {
        string path=GameInputController.RedistPath;nint module=NativeLibrary.Load(path);nint export=NativeLibrary.GetExport(module,"GameInputInitialize");var initialize=(delegate* unmanaged[Stdcall]<Guid*,nint*,int>)export;Guid iid=InterfaceId;nint instance=0;int hr=initialize(&iid,&instance);if(hr<0||instance==0){NativeLibrary.Free(module);Marshal.ThrowExceptionForHR(hr);throw new InvalidOperationException("GameInputCreate de prueba no devolvió instancia.");}((delegate* unmanaged[Stdcall]<nint,uint,void>)Method(instance,16))(instance,BackgroundInput|BackgroundGuide);return new(module,instance,log);
    }
    public void Dispose(){if(disposed)return;disposed=true;if(token!=0){_ = ((delegate* unmanaged[Stdcall]<nint,ulong,byte>)Method(instance,12))(instance,token);token=0;}Release(instance);NativeLibrary.Free(module);GC.KeepAlive(callback);}
    private static nint Method(nint value,int index)=>Marshal.ReadIntPtr(Marshal.ReadIntPtr(value),index*IntPtr.Size);
    private static void Release(nint value){if(value!=0)_=((delegate* unmanaged[Stdcall]<nint,uint>)Method(value,2))(value);}
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate void SystemButtonCallback(ulong callbackToken,nint context,nint device,ulong timestamp,uint current,uint previous);
}

internal sealed class ControllerVirtualizationLog:IDisposable
{
    private readonly StreamWriter writer;private readonly object gate=new();
    public ControllerVirtualizationLog(string path){Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);writer=new(path,true,new UTF8Encoding(false)){AutoFlush=true};}
    public void Write(string value){lock(gate)writer.WriteLine($"{DateTimeOffset.UtcNow:O} PID={Environment.ProcessId} {value}");}
    public void Dispose()=>writer.Dispose();
}
