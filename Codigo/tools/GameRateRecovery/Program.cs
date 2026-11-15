using SynCore.App.Services;

if(args.Length!=1||!Path.IsPathFullyQualified(args[0]))return;
var journal=Path.GetFullPath(args[0]);
if(Path.GetFileName(journal)!="game-rates.json")return;
var ready=journal+".ready";
try
{
    var transaction=new GameRateTransaction(journal,new WindowsGameRateBackend());
    File.WriteAllText(ready,Environment.ProcessId.ToString());
    var start=DateTimeOffset.UtcNow;
    while(!File.Exists(journal)&&DateTimeOffset.UtcNow-start<TimeSpan.FromSeconds(8))await Task.Delay(50);
    if(!File.Exists(journal))return;
    var errors=0;while(File.Exists(journal))
    {
        try{if(!transaction.RecoverIfNeeded(DateTimeOffset.UtcNow))break;}
        catch(Exception ex){File.WriteAllText(journal+".error",ex.Message);if(++errors>=40)break;}
        await Task.Delay(250);
    }
}
finally{File.Delete(ready);}
