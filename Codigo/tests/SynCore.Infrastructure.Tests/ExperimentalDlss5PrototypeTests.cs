using SynCore.App.Services;
using SynCore.App;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ExperimentalDlss5PrototypeTests
{
    [Fact] public void Rdr2EvidenceComesFromItsRotatedLogRatherThanTheLauncher()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-rdr2-log-"+Guid.NewGuid());Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root,".syncore-dlss5.json"),"{\"Executable\":\"RDR2.exe\"}");
            File.WriteAllText(Path.Combine(root,"ReShade.log"),"Initializing into '"+Path.Combine(root,"Launcher.exe")+"' ...\nNR-VERDICT state=ENGAGED evals=999 submitted=999");
            var gameLog=Path.Combine(root,"ReShade.log1");File.WriteAllText(gameLog,"Initializing into '"+Path.Combine(root,"RDR2.exe")+"' ...\nNR-VERDICT state=NOT_ENGAGED evals=0 submitted=0");
            Assert.Equal(gameLog,ExperimentalDlss5Prototype.ConsumerLog(root));Assert.Equal(0,ExperimentalDlss5Prototype.NrCount(File.ReadAllText(ExperimentalDlss5Prototype.ConsumerLog(root))));
        }finally{Directory.Delete(root,true);}
    }
    [Fact] public void OldMonitorCannotRestoreThePreparationOfARelaunchedGame()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-nr-owner-"+Guid.NewGuid());Directory.CreateDirectory(root);
        try
        {
            var file=Path.Combine(root,".syncore-dlss5.json");File.WriteAllText(file,"{\"PreparationId\":\"first\"}");Assert.True(ExperimentalDlss5Prototype.OwnsPreparation(root,"first"));
            File.WriteAllText(file,"{\"PreparationId\":\"second\"}");Assert.False(ExperimentalDlss5Prototype.OwnsPreparation(root,"first"));Assert.True(ExperimentalDlss5Prototype.OwnsPreparation(root,"second"));
            File.Delete(file);Assert.False(ExperimentalDlss5Prototype.OwnsPreparation(root,"second"));
        }finally{Directory.Delete(root,true);}
    }
    [Fact] public async Task Rdr2RecoveryUsesItsOwnApprovedHashAndKeepsNativeDlssIntact()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-rdr2-recovery-"+Guid.NewGuid());var game=Path.Combine(root,"game");var cache=Path.Combine(root,"cache");Directory.CreateDirectory(game);
        try
        {
            var exe=Path.Combine(game,"RDR2.exe");File.WriteAllText(exe,"rdr2 fixture");var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(exe))).ToLowerInvariant();
            var approval=Path.Combine(root,"approval.json");File.WriteAllText(approval,System.Text.Json.JsonSerializer.Serialize(new{ApprovedRdr2Sha256=hash}));
            var native=Path.Combine(game,"nvngx_dlss.dll");File.WriteAllText(native,"native SR");var source=Path.Combine(root,"source");File.WriteAllText(source,"test SR");
            var backup=Path.Combine(cache,"preparations",Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(game.ToUpperInvariant()))));
            ExperimentalGameFileTransaction.Prepare(game,backup,new Dictionary<string,string>{{"nvngx_dlss.dll",source},{@".syncore-vulkan\ReShade64.json",source}},true);
            var prototype=new ExperimentalDlss5Prototype(cache,approval);Assert.True(prototype.SupportsExecutable(exe));Assert.False(prototype.SupportsExecutable(Path.Combine(game,"Other.exe")));Assert.Null(prototype.LaunchEnvironment(exe));
            await prototype.RecoverPendingAsync();Assert.Equal("native SR",File.ReadAllText(native));Assert.Equal(2,Directory.GetFiles(game).Length);Assert.False(Directory.Exists(Path.Combine(game,".syncore-vulkan")));
        }finally{Directory.Delete(root,true);}
    }
    [Fact] public void ControlCenterShowsOnlyOneDlssToggleAndWaitsForConfirmedOn()=>WpfTestHost.Run(async()=>
    {
        var view=new ControlCenterView();var command=new TaskCompletionSource<ControlCenterQuickCommand>();var completion=new TaskCompletionSource();view.Configure(async value=>{command.SetResult(value);await completion.Task;});
        var state=new ControlCenterQuickSnapshot(false,true,true,true,true,true,true,true,123,DateTimeOffset.UtcNow,"Fixture","60 Hz",DlssAvailable:true,DlssStatus:"Desactivado");
        view.SetQuickSnapshot(state);var host=new Window{Content=view,Width=1920,Height=1080,Left=-10000,ShowActivated=false,ShowInTaskbar=false};
        try
        {
            host.Show();view.BeginNavigation();while(view.FocusedQuickKey!="section-3")view.Navigate(ControlCenterNavigation.Down);view.Navigate(ControlCenterNavigation.Accept);view.Navigate(ControlCenterNavigation.Down);Assert.Equal("dlss-enable",view.FocusedQuickKey);view.Navigate(ControlCenterNavigation.Accept);
            var sent=await command.Task;Assert.Equal("dlss-enable",sent.Key);Assert.Equal("True",sent.Value);Assert.False(string.IsNullOrWhiteSpace(sent.RequestId));var row=Find<Border>(view).Single(b=>Equals(b.Tag,"dlss-enable"));var toggle=Assert.Single(Find<CheckBox>(row));Assert.False(toggle.IsChecked);Assert.False(toggle.IsEnabled);Assert.DoesNotContain(Find<TextBlock>(row),t=>t.Text=="ON");
            view.SetQuickSnapshot(state with{DlssState=ControlCenterDlssState.Active,DlssStatus="Activo",CompletedCommandId=sent.RequestId});Assert.True(toggle.IsChecked);Assert.Equal("ON",toggle.ToolTip);Assert.DoesNotContain(Find<Border>(view),b=>b.Tag is "dlss-preset" or "dlss-style" or "dlss-intensity" or "dlss-restore");completion.SetResult();await Task.Yield();
        }
        finally{completion.TrySetResult();host.Close();}
    });
    private static IEnumerable<T> Find<T>(DependencyObject root)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T match)yield return match;foreach(var nested in Find<T>(child))yield return nested;}}
    [Fact] public async Task StartupRecoveryRestoresAnInterruptedDeploymentWithoutChangingOriginals()
    {
        var folder=Path.Combine(Path.GetTempPath(),"syncore-nr-recovery-"+Guid.NewGuid());var game=Path.Combine(folder,"game");var cache=Path.Combine(folder,"cache");Directory.CreateDirectory(game);
        try
        {
            var exe=Path.Combine(game,"Yet Another Zombie Survivors.exe");File.WriteAllText(exe,"isolated executable fixture");File.WriteAllText(Path.Combine(game,"original.dll"),"original");
            var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(exe))).ToLowerInvariant();var marker=Path.Combine(folder,"approval.json");File.WriteAllText(marker,System.Text.Json.JsonSerializer.Serialize(new{ApprovedExecutableSha256=hash}));
            var source=Path.Combine(folder,"component.dll");File.WriteAllText(source,"prepared");var backup=Path.Combine(cache,"preparations",Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(game.ToUpperInvariant()))));
            Assert.Throws<IOException>(()=>ExperimentalGameFileTransaction.Prepare(game,backup,new InterruptedPayload(new Dictionary<string,string>{{"original.dll",source},{"added.dll",source}}),true));
            Assert.Equal("prepared",File.ReadAllText(Path.Combine(game,"original.dll")));
            await new ExperimentalDlss5Prototype(cache,marker).RecoverPendingAsync();
            Assert.Equal("original",File.ReadAllText(Path.Combine(game,"original.dll")));Assert.False(File.Exists(Path.Combine(game,"added.dll")));Assert.Equal(2,Directory.GetFiles(game).Length);
        }
        finally{Directory.Delete(folder,true);}
    }
    private sealed class InterruptedPayload(Dictionary<string,string> files):IReadOnlyDictionary<string,string>
    {
        private int writes;public string this[string key]=>++writes==2?throw new IOException("Injected interruption"):files[key];public IEnumerable<string> Keys=>files.Keys;public IEnumerable<string> Values=>files.Values;public int Count=>files.Count;public bool ContainsKey(string key)=>files.ContainsKey(key);public bool TryGetValue(string key,out string value)=>files.TryGetValue(key,out value!);public IEnumerator<KeyValuePair<string,string>> GetEnumerator()=>files.GetEnumerator();System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    }
    [Fact] public void OfficialInstallerAppendedZipCanBeReadWithoutRunningInstaller()
    {
        using var original=new MemoryStream();using(var zip=new System.IO.Compression.ZipArchive(original,System.IO.Compression.ZipArchiveMode.Create,true))using(var writer=new StreamWriter(zip.CreateEntry("ReShade64.dll").Open()))writer.Write("fixture");
        var appended=new byte[]{77,90,0,1,2,3}.Concat(original.ToArray()).Concat(new byte[]{9,8,7,6}).ToArray();using var stream=new MemoryStream(ExperimentalDlss5Prototype.ZipPayload(appended));using var archive=new System.IO.Compression.ZipArchive(stream);
        Assert.Equal("ReShade64.dll",Assert.Single(archive.Entries).FullName);
        Assert.Throws<InvalidDataException>(()=>ExperimentalDlss5Prototype.ZipPayload([0,1,2]));
    }
    [Fact] public void HistoricalEngagedAndSuperResolutionDoNotConfirmNeuralRendering()
    {
        const string stale="NR-VERDICT v3 state=ENGAGED stage=- evals=20768 ratio=0.9 submitted=20770";
        Assert.False(ExperimentalDlss5Prototype.FreshNeuralEvidence(stale,20768));
        Assert.False(ExperimentalDlss5Prototype.FreshNeuralEvidence("--test: 300/300 evaluates succeeded",0));
        Assert.False(ExperimentalDlss5Prototype.FreshNeuralEvidence("inline feature 18 evaluation succeeded (count=60)",0));
        Assert.False(ExperimentalDlss5Prototype.FreshNeuralEvidence("NR-VERDICT state=ENGAGED evals=60 submitted=0",0));
        Assert.True(ExperimentalDlss5Prototype.FreshNeuralEvidence("NR-VERDICT state=ENGAGED evals=60 ratio=0.9 submitted=61",59));
        Assert.Equal(20768,ExperimentalDlss5Prototype.NrCount(stale));
    }
    [Fact] public void UnmarkedDeploymentNeverPreparesOrRecognizesAProcess()
    {
        var prototype=new ExperimentalDlss5Prototype(Path.GetTempPath(),Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json"));
        Assert.False(prototype.Enabled);prototype.Observe(Environment.ProcessId,DateTimeOffset.UtcNow);
        Assert.False(prototype.Capture(Environment.ProcessId,DateTimeOffset.UtcNow).Available);
    }
}
