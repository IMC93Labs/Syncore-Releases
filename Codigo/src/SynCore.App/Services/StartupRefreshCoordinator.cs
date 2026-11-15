namespace SynCore.App.Services;

internal sealed class StartupRefreshCoordinator
{
    private readonly object gate=new();
    private Task? refresh;

    internal Task RunOnceAsync(Func<Task> action)
    {
        lock(gate)
        {
            if(refresh is not null)return refresh;
            try{return refresh=action();}
            catch(Exception ex){return refresh=Task.FromException(ex);}
        }
    }
}
