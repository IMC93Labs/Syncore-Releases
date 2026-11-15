using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.App.Services;

internal static class SetupUpdateTransaction
{
    internal static bool IsHex(string? value,int length)=>value?.Length==length&&value.All(Uri.IsHexDigit);
    internal static void RejectLinks(string root)
    {
        for(var parent=new DirectoryInfo(Path.GetFullPath(root));parent is not null;parent=parent.Parent)
            if(parent.Exists&&parent.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("No se actualizan rutas con enlaces.");
        if(!Directory.Exists(root))return;
        foreach(var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            if(entry.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("No se actualizan enlaces.");
            if(entry is DirectoryInfo directory)RejectLinks(directory.FullName);
        }
    }

    internal static async Task<SetupUpdatePlan> PrepareAsync(string currentExecutable,UpdateDownloadResult download,string updatesRoot,CancellationToken ct)
    {
        var manifest=download.Manifest??throw new InvalidDataException("Falta update.json.");
        if(manifest.SchemaVersion!=1||manifest.Channel!=PublicReleaseUpdater.StableChannel||!IsHex(manifest.SourceCommit,40)||manifest.ProductVersion!=$"{manifest.Version}+{manifest.SourceCommit}")throw new InvalidDataException("El contrato del Setup no es válido.");
        var setup=Path.GetFullPath(download.FilePath??throw new InvalidDataException("Falta el Setup."));
        if(Path.GetFileName(setup)!=PublicReleaseUpdater.SetupAssetName(manifest.Version)||new FileInfo(setup).Length!=manifest.Size||await PublicReleaseUpdater.Sha256FileAsync(setup,ct)!=PublicReleaseUpdater.NormalizeSha(manifest.Sha256))throw new InvalidDataException("El Setup descargado no supera la validación final.");
        var operation=Guid.NewGuid();var directory=Path.Combine(Path.GetFullPath(updatesRoot),manifest.Version,operation.ToString("N"));Directory.CreateDirectory(directory);
        var current=Path.GetFullPath(currentExecutable);var currentDirectory=Path.GetDirectoryName(current)!;RejectLinks(currentDirectory);var helperDirectory=Path.Combine(directory,"helper");Directory.CreateDirectory(helperDirectory);
        foreach(var source in Directory.GetFiles(currentDirectory,"*",SearchOption.AllDirectories)){ct.ThrowIfCancellationRequested();var target=Path.Combine(helperDirectory,Path.GetRelativePath(currentDirectory,source));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(source,target,true);}
        var helper=Path.Combine(helperDirectory,ProductIdentity.ExecutableFileName);if(!File.Exists(helper))throw new InvalidDataException("No se pudo preparar el coordinador aislado.");
        var plan=new SetupUpdatePlan(operation,Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),setup,manifest.Size,PublicReleaseUpdater.NormalizeSha(manifest.Sha256),Path.Combine(directory,"setup-update.json"),current,helper,Environment.ProcessId,manifest.Version,manifest.SourceCommit!,manifest.ProductVersion!);
        await File.WriteAllTextAsync(Path.Combine(directory,"plan.json"),JsonSerializer.Serialize(plan),ct);await WriteStateAsync(plan,"Prepared",null,ct);return plan;
    }
    internal static async Task WriteStateAsync(SetupUpdatePlan plan,string state,string? error,CancellationToken ct=default)
    {
        var value=new SetupUpdateJournal(plan.OperationId,plan.Nonce,plan.TargetVersion,plan.SourceCommit,plan.ProductVersion,state,error,DateTimeOffset.UtcNow);var temp=plan.JournalPath+".tmp";
        // Confirm is also called synchronously during WPF startup. Journal I/O
        // must finish without posting its continuation to that blocked Dispatcher.
        await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(value),ct).ConfigureAwait(false);File.Move(temp,plan.JournalPath,true);
    }
    internal static bool Confirm(SetupUpdatePlan plan,string operation,string nonce,string version,string sourceCommit,string productVersion)
    {
        if(operation!=plan.OperationId.ToString("D")||nonce!=plan.Nonce||version!=plan.TargetVersion||sourceCommit!=plan.SourceCommit||productVersion!=plan.ProductVersion)return false;
        var current=JsonSerializer.Deserialize<SetupUpdateJournal>(File.ReadAllText(plan.JournalPath));if(current?.State!="AwaitingConfirmation"||current.OperationId!=plan.OperationId||current.Nonce!=plan.Nonce)return false;
        WriteStateAsync(plan,"Completed",null).GetAwaiter().GetResult();return true;
    }
    internal static void ValidateHelperPlan(SetupUpdatePlan plan,string journalPath,string? localAppData=null,string? programFiles=null)
    {
        localAppData??=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);programFiles??=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var roots=new[]{"SynCore",LegacyGameSyncHubCompatibility.DataDirectoryName}.Select(name=>Path.GetFullPath(Path.Combine(localAppData,name,"Updates"))+Path.DirectorySeparatorChar);var journal=Path.GetFullPath(journalPath);var operationDirectory=Path.GetDirectoryName(journal)!;var versionDirectory=Directory.GetParent(operationDirectory)?.FullName;
        if(!roots.Any(root=>journal.StartsWith(root,StringComparison.OrdinalIgnoreCase))||journal!=Path.GetFullPath(plan.JournalPath)||Path.GetFileName(operationDirectory)!=plan.OperationId.ToString("N")||versionDirectory is null||Path.GetFileName(versionDirectory)!=plan.TargetVersion||plan.SetupPath!=Path.Combine(versionDirectory,PublicReleaseUpdater.SetupAssetName(plan.TargetVersion))||plan.ExpectedSetupSize<1||!IsHex(plan.ExpectedSetupSha256,64)||plan.HelperExecutable!=Path.Combine(operationDirectory,"helper",ProductIdentity.ExecutableFileName)||!PublicReleaseUpdater.IsOfficialInstallPath(plan.InstalledExecutable,programFiles)||plan.Nonce.Length!=64||!IsHex(plan.Nonce,64)||!IsHex(plan.SourceCommit,40)||plan.ProductVersion!=$"{plan.TargetVersion}+{plan.SourceCommit}")throw new InvalidDataException("Plan Setup-to-Setup inválido.");
    }
    internal static async Task<Process?> StartValidatedSetupAsync(SetupUpdatePlan plan,Func<ProcessStartInfo,Process?> start,CancellationToken ct=default)
    {
        try
        {
            var file=new FileInfo(plan.SetupPath);
            if(!file.Exists||file.Length!=plan.ExpectedSetupSize||await PublicReleaseUpdater.Sha256FileAsync(plan.SetupPath,ct).ConfigureAwait(false)!=plan.ExpectedSetupSha256)throw new InvalidDataException();
            var info=new ProcessStartInfo(plan.SetupPath){UseShellExecute=true,Verb="runas"};info.ArgumentList.Add("/NOLAUNCH");return start(info);
        }
        catch(FileNotFoundException){throw new InvalidDataException("El Setup preparado ya no supera la validación de integridad.");}
        catch(IOException){throw new InvalidDataException("El Setup preparado ya no supera la validación de integridad.");}
        catch(InvalidDataException){throw new InvalidDataException("El Setup preparado ya no supera la validación de integridad.");}
    }
}

internal sealed record SetupUpdateJournal(Guid OperationId,string Nonce,string TargetVersion,string SourceCommit,string ProductVersion,string State,string? Error,DateTimeOffset UpdatedUtc);

public static class SetupUpdateHelper
{
    public static bool IsHelper(IReadOnlyList<string> args)=>args.Any(value=>value.Equals("--gsh-setup-update-helper",StringComparison.OrdinalIgnoreCase));
    public static void Start(SetupUpdatePlan plan)
    {var info=new ProcessStartInfo(plan.HelperExecutable){UseShellExecute=false};info.ArgumentList.Add("--gsh-setup-update-helper");info.ArgumentList.Add(plan.JournalPath);Process.Start(info)?.Dispose();}
    public static async Task<int> RunAsync(IReadOnlyList<string> args)
    {
        SetupUpdatePlan? plan=null;
        try
        {
            var index=Array.FindIndex(args.ToArray(),value=>value.Equals("--gsh-setup-update-helper",StringComparison.OrdinalIgnoreCase));if(index<0||index+1>=args.Count)return 2;
            var journalPath=Path.GetFullPath(args[index+1]);var journal=JsonSerializer.Deserialize<SetupUpdateJournal>(await File.ReadAllTextAsync(journalPath))??throw new InvalidDataException();
            var planPath=Path.Combine(Path.GetDirectoryName(journalPath)!,"plan.json");plan=JsonSerializer.Deserialize<SetupUpdatePlan>(await File.ReadAllTextAsync(planPath))??throw new InvalidDataException();
            SetupUpdateTransaction.ValidateHelperPlan(plan,journalPath);
            try{using var current=Process.GetProcessById(plan.CurrentProcessId);await current.WaitForExitAsync();}catch(ArgumentException){}
            Process? setup;try{setup=await SetupUpdateTransaction.StartValidatedSetupAsync(plan,Process.Start);}catch(System.ComponentModel.Win32Exception ex)when(ex.NativeErrorCode==1223){await SetupUpdateTransaction.WriteStateAsync(plan,"Cancelled","UAC cancelled");return 3;}
            if(setup is null)throw new InvalidOperationException("Windows no inició el Setup.");await setup.WaitForExitAsync();if(setup.ExitCode!=0){await SetupUpdateTransaction.WriteStateAsync(plan,"Failed",$"Setup exit code {setup.ExitCode}");return setup.ExitCode;}
            await SetupUpdateTransaction.WriteStateAsync(plan,"AwaitingConfirmation",null);var start=new ProcessStartInfo(plan.InstalledExecutable){UseShellExecute=false};foreach(var value in new[]{"--setup-update-confirm",plan.JournalPath,"--update-operation",plan.OperationId.ToString("D"),"--update-token",plan.Nonce,"--update-version",plan.TargetVersion,"--update-source",plan.SourceCommit,"--update-product",plan.ProductVersion,"--start-visible"})start.ArgumentList.Add(value);Process.Start(start)?.Dispose();return 0;
        }catch{if(plan is not null)try{await SetupUpdateTransaction.WriteStateAsync(plan,"Failed","El Setup preparado ya no supera la validación de integridad.");}catch{}return 1;}
    }
}
