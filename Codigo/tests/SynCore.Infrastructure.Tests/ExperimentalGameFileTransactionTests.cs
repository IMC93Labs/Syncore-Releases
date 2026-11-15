using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ExperimentalGameFileTransactionTests
{
    [Fact]public void IsolatedPreparationVerifiesBackupAndRestoresWithUnknownChangesProtected()
    {
        var folder=Path.Combine(Path.GetTempPath(),"syncore-nr-"+Guid.NewGuid());var root=Path.Combine(folder,"game");var backup=Path.Combine(folder,"backup");Directory.CreateDirectory(root);var source=Path.Combine(folder,"payload");File.WriteAllText(source,"component fixture");File.WriteAllText(Path.Combine(root,"existing.dll"),"original");
        try{var payload=new Dictionary<string,string>{{"existing.dll",source},{"new.dll",source}};Assert.Throws<InvalidOperationException>(()=>ExperimentalGameFileTransaction.Prepare(root,backup,payload,false));ExperimentalGameFileTransaction.Prepare(root,backup,payload,true);Assert.Equal("original",File.ReadAllText(Path.Combine(backup,"original","existing.dll")));File.WriteAllText(Path.Combine(root,"new.dll"),"user change");Assert.Throws<IOException>(()=>ExperimentalGameFileTransaction.Restore(backup));Assert.Equal("component fixture",File.ReadAllText(Path.Combine(root,"existing.dll")));File.WriteAllText(Path.Combine(root,"new.dll"),"component fixture");ExperimentalGameFileTransaction.Restore(backup);Assert.Equal("original",File.ReadAllText(Path.Combine(root,"existing.dll")));Assert.False(File.Exists(Path.Combine(root,"new.dll")));ExperimentalGameFileTransaction.Restore(backup);Assert.Throws<InvalidOperationException>(()=>ExperimentalGameFileTransaction.Prepare(root,Path.Combine(folder,"other"),new Dictionary<string,string>{{"../outside.dll",source}},true));}
        finally{Directory.Delete(folder,true);}
    }
}
