using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace SynCore.App.Services;

// Ephemeral, validated child-process environment. Never writes Windows settings.
internal sealed class Dlss5VulkanLaunchEnvironment
{
    private sealed record Plan(string Directory,IReadOnlyDictionary<string,string> Files);
    private readonly ConcurrentDictionary<string,Plan> plans=new(StringComparer.OrdinalIgnoreCase);
    internal void Forget(string executable)=>plans.TryRemove(Path.GetFullPath(executable),out _);
    internal void Remember(JsonElement value)
    {
        var exe=Path.GetFullPath(value.GetProperty("executable").GetString()!);
        var directory=Path.GetFullPath(value.GetProperty("layerDirectory").GetString()!);
        if(value.GetProperty("layerName").GetString()!="VK_LAYER_feed_vk"||!value.GetProperty("requiresUnelevatedProcess").GetBoolean()||
           !directory.Equals(Path.Combine(Path.GetDirectoryName(exe)!,"dlss5-feed-vk-layer"),StringComparison.OrdinalIgnoreCase))throw new IOException("Invalid Vulkan launch scope");
        var files=new Dictionary<string,string>();
        var bitness=value.TryGetProperty("bitness",out var bits)?bits.GetInt32():64;
        if(bitness is not (32 or 64))throw new IOException("Invalid Vulkan layer architecture");
        var stem=bitness==32?"VkLayer_feed_vk32":"VkLayer_feed_vk";
        foreach(var name in new[]{stem+".json",stem+".dll"})
        {
            var hash=value.GetProperty("files").GetProperty(name).GetString()!;
            if(hash.Length!=64||!hash.All(Uri.IsHexDigit))throw new IOException("Invalid Vulkan launch digest");
            files.Add(name,hash);
        }
        plans[exe]=new(directory,files);
    }
    internal IReadOnlyDictionary<string,string>? ForExecutable(string executable,Func<string,string?>? readEnvironment=null)
    {
        if(!plans.TryGetValue(Path.GetFullPath(executable),out var plan))return null;
        try
        {
            if((File.GetAttributes(plan.Directory)&FileAttributes.ReparsePoint)!=0)return null;
            foreach(var (name,expected) in plan.Files)
            {
                var file=Path.Combine(plan.Directory,name);
                if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)return null;
                using var stream=File.OpenRead(file);
                if(!Convert.ToHexString(SHA256.HashData(stream)).Equals(expected,StringComparison.OrdinalIgnoreCase))return null;
            }
            readEnvironment??=Environment.GetEnvironmentVariable;
            if(readEnvironment("DISABLE_VK_LAYER_feed_vk")=="1"||readEnvironment("DISABLE_VK_LAYER_reshade")=="1"||readEnvironment("DISABLE_VK_LAYER_reshade_1")=="1")return null;
            var key=string.IsNullOrWhiteSpace(readEnvironment("VK_LAYER_PATH"))?"VK_ADD_LAYER_PATH":"VK_LAYER_PATH";
            string Append(string? previous,string value)=>string.IsNullOrEmpty(previous)?value:previous.Split(';').Contains(value,StringComparer.OrdinalIgnoreCase)?previous:previous+";"+value;
            return new Dictionary<string,string>{{key,Append(readEnvironment(key),plan.Directory)},{"VK_INSTANCE_LAYERS",Append(readEnvironment("VK_INSTANCE_LAYERS"),"VK_LAYER_feed_vk")}};
        }
        catch(IOException){return null;}
        catch(UnauthorizedAccessException){return null;}
    }
}
