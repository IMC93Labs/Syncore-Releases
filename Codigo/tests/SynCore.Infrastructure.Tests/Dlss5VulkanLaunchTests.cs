using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using SynCore.App.Services;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Dlss5VulkanLaunchTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-vk-launch-"+Guid.NewGuid().ToString("N"));
    private JsonElement Plan()
    {
        var directory=Path.Combine(root,"dlss5-feed-vk-layer");Directory.CreateDirectory(directory);
        var files=new Dictionary<string,string>();
        foreach(var name in new[]{"VkLayer_feed_vk.json","VkLayer_feed_vk.dll"})
        {var file=Path.Combine(directory,name);File.WriteAllText(file,"inert fixture");files[name]=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));}
        return JsonSerializer.SerializeToElement(new{executable=Path.Combine(root,"Game.exe"),layerDirectory=directory,files,layerName="VK_LAYER_feed_vk",requiresUnelevatedProcess=true});
    }
    [Theory][InlineData(false)][InlineData(true)]
    public void ChildEnvironmentPreservesOtherLayersAndNeverChangesParent(bool overridePath)
    {
        var environment=new Dlss5VulkanLaunchEnvironment();environment.Remember(Plan());
        var inherited=new Dictionary<string,string>{{"VK_INSTANCE_LAYERS","VK_LAYER_OTHER"},{overridePath?"VK_LAYER_PATH":"VK_ADD_LAYER_PATH",@"C:\Existing"}};
        var result=environment.ForExecutable(Path.Combine(root,"Game.exe"),key=>inherited.GetValueOrDefault(key))!;
        Assert.Equal("VK_LAYER_OTHER;VK_LAYER_feed_vk",result["VK_INSTANCE_LAYERS"]);
        Assert.StartsWith(@"C:\Existing;",result[overridePath?"VK_LAYER_PATH":"VK_ADD_LAYER_PATH"]);
        Assert.Equal("VK_LAYER_OTHER",inherited["VK_INSTANCE_LAYERS"]);Assert.Null(environment.ForExecutable(Path.Combine(root,"Other.exe")));
    }
    [Fact]public void ChangesDisableFlagsAndForgottenPlansAreNotApplied()
    {
        var environment=new Dlss5VulkanLaunchEnvironment();environment.Remember(Plan());var exe=Path.Combine(root,"Game.exe");
        Assert.Null(environment.ForExecutable(exe,key=>key=="DISABLE_VK_LAYER_feed_vk"?"1":null));
        File.AppendAllText(Path.Combine(root,"dlss5-feed-vk-layer","VkLayer_feed_vk.dll"),"changed");Assert.Null(environment.ForExecutable(exe));
        environment.Remember(Plan());environment.Forget(exe);Assert.Null(environment.ForExecutable(exe));
    }
    [Fact]public void OptionalLayerCannotPreventNormalElevatedGameLaunch()
    {
        using var host=Process.GetCurrentProcess();var calls=new List<ProcessStartInfo>();
        var runtime=new RealProcessRuntime(_=>new Dictionary<string,string>{{"VK_INSTANCE_LAYERS","VK_LAYER_feed_vk"}},info=>{calls.Add(info);if(calls.Count==1)throw new Win32Exception(740);return host;},allowEnvironmentFallback:true);
        runtime.Start(@"C:\Games\Game.exe","--same","C:\\Games");
        Assert.Equal(2,calls.Count);Assert.Equal(calls[0].FileName,calls[1].FileName);Assert.Equal(calls[0].Arguments,calls[1].Arguments);
        Assert.True(calls[1].UseShellExecute);Assert.Equal("runas",calls[1].Verb);
    }
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
