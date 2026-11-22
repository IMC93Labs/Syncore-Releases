using System.Diagnostics;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Audit4ApplyIntegrityTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-apply-audit4-"+Guid.NewGuid().ToString("N"));
    private readonly Guid game=Guid.NewGuid(),set=Guid.NewGuid(),device=Guid.NewGuid();
    private readonly List<string> links=[];

    [Fact]
    public async Task Validated_package_cannot_be_replaced_before_extraction()
    {
        var codec=new SavePackageCodec();var original=await PackageAsync(codec,"original","verified-A");
        var replacement=await PackageAsync(codec,"replacement","different-B");var called=false;var blocked=false;
        codec.BeforeExtraction=_=>
        {
            called=true;
            try{File.Move(replacement.LocalPath,original.LocalPath,true);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){blocked=true;}
            return Task.CompletedTask;
        };
        var destination=Path.Combine(root,"extract");

        var manifest=await codec.ExtractVerifiedAsync(original.LocalPath,destination,game,set);

        Assert.True(called);Assert.Equal("verified-A",await File.ReadAllTextAsync(Path.Combine(destination,"slot.sav")));
        Assert.True(blocked);Assert.Equal(original.PackageId,manifest.PackageId);
        Assert.Equal(original.PackageHash,(await codec.ValidateAsync(original.LocalPath,game,set)).PackageHash);
    }

    [Fact]
    public async Task Empty_staging_junction_is_rejected_without_writing_its_target()
    {
        var codec=new SavePackageCodec();var package=await PackageAsync(codec,"original","verified-A");
        var external=Directory.CreateDirectory(Path.Combine(root,"external")).FullName;var staging=Path.Combine(root,"extract");
        CreateJunction(staging,external);

        await Assert.ThrowsAsync<InvalidDataException>(()=>codec.ExtractVerifiedAsync(package.LocalPath,staging,game,set));

        Assert.Empty(Directory.EnumerateFileSystemEntries(external));
        Assert.True(Directory.Exists(staging));Assert.True((File.GetAttributes(staging)&FileAttributes.ReparsePoint)!=0);
    }

    [Fact]
    public async Task Junction_inserted_inside_staging_before_extraction_cannot_redirect_files()
    {
        var codec=new SavePackageCodec();var package=await PackageAsync(codec,"original","verified-A","profiles/slot.sav");
        var external=Directory.CreateDirectory(Path.Combine(root,"external")).FullName;
        await File.WriteAllTextAsync(Path.Combine(external,"existing.sav"),"independent-progress");
        var staging=Path.Combine(root,"extract");var called=false;
        codec.BeforeExtraction=_=>{called=true;CreateJunction(Path.Combine(staging,"profiles"),external);return Task.CompletedTask;};

        await Assert.ThrowsAsync<InvalidDataException>(()=>codec.ExtractVerifiedAsync(package.LocalPath,staging,game,set));

        Assert.True(called);Assert.False(File.Exists(Path.Combine(external,"slot.sav")));
        Assert.Equal("independent-progress",await File.ReadAllTextAsync(Path.Combine(external,"existing.sav")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replaced_staging_root_is_rejected_even_for_empty_package(bool emptyPackage)
    {
        var codec=new SavePackageCodec();SavePackageRecord package;
        if(emptyPackage)
        {
            var source=Directory.CreateDirectory(Path.Combine(root,"empty-source")).FullName;
            package=await codec.CreateAsync(source,Path.Combine(root,"empty.gshpack"),game,set,device,null,Guid.NewGuid());
        }
        else package=await PackageAsync(codec,"original","verified-A");
        var external=Directory.CreateDirectory(Path.Combine(root,"external")).FullName;
        await File.WriteAllTextAsync(Path.Combine(external,"existing.sav"),"independent-progress");var staging=Path.Combine(root,"extract");
        codec.BeforeExtraction=_=>{Directory.Delete(staging);CreateJunction(staging,external);return Task.CompletedTask;};

        await Assert.ThrowsAsync<InvalidDataException>(()=>codec.ExtractVerifiedAsync(package.LocalPath,staging,game,set));

        Assert.Equal("existing.sav",Path.GetFileName(Assert.Single(Directory.EnumerateFileSystemEntries(external))));
        Assert.Equal("independent-progress",await File.ReadAllTextAsync(Path.Combine(external,"existing.sav")));
    }

    [Fact]
    public async Task Ordinary_nested_files_and_empty_directories_extract_exactly()
    {
        var codec=new SavePackageCodec();var package=await PackageAsync(codec,"original","verified-A","profiles/slot.sav",true);
        var staging=Path.Combine(root,"extract");

        var manifest=await codec.ExtractVerifiedAsync(package.LocalPath,staging,game,set);

        Assert.Equal(package.PackageId,manifest.PackageId);Assert.Equal("verified-A",await File.ReadAllTextAsync(Path.Combine(staging,"profiles","slot.sav")));
        Assert.True(Directory.Exists(Path.Combine(staging,"empty")));Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(staging,"empty")));
        Assert.Equal(StableSnapshotService.CalculateManifestContentHash(manifest),await new StableSnapshotService().CalculateContentHashAsync(staging));
    }

    [JunctionFact]
    public async Task Legitimate_parent_junction_does_not_block_plain_staging()
    {
        var codec=new SavePackageCodec();var package=await PackageAsync(codec,"original","verified-A");
        var physical=Directory.CreateDirectory(Path.Combine(root,"physical-parent")).FullName;var parent=Path.Combine(root,"linked-parent");
        CreateJunction(parent,physical);var staging=Path.Combine(parent,"extract");

        await codec.ExtractVerifiedAsync(package.LocalPath,staging,game,set);

        Assert.Equal("verified-A",await File.ReadAllTextAsync(Path.Combine(physical,"extract","slot.sav")));
        Assert.False((File.GetAttributes(staging)&FileAttributes.ReparsePoint)!=0);
    }

    private async Task<SavePackageRecord> PackageAsync(SavePackageCodec codec,string name,string content,string relative="slot.sav",bool empty=false)
    {
        var source=Directory.CreateDirectory(Path.Combine(root,name)).FullName;var file=Path.Combine(source,relative.Replace('/',Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);await File.WriteAllTextAsync(file,content);
        if(empty)Directory.CreateDirectory(Path.Combine(source,"empty"));
        return await codec.CreateAsync(source,Path.Combine(root,name+".gshpack"),game,set,device,null,Guid.NewGuid());
    }
    private void CreateJunction(string link,string target)
    {
        var info=new ProcessStartInfo("cmd.exe",$"/d /c mklink /J \"{link}\" \"{target}\""){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        using var process=Process.Start(info)!;var output=process.StandardOutput.ReadToEnd();var error=process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(5000),"La creación de junction no terminó.");Assert.True(process.ExitCode==0,output+error);links.Add(link);
    }
    public void Dispose()
    {
        foreach(var link in links.AsEnumerable().Reverse())try{if(Directory.Exists(link))Directory.Delete(link);}catch{}
        try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}
    }
}
