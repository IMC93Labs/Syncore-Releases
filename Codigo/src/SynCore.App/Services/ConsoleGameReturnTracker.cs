using SynCore.Core;

namespace SynCore.App.Services;

internal sealed class ConsoleGameReturnTracker
{
    private Guid? gameId,sessionId;
    public bool IsPending { get; private set; }

    public void Begin(Guid selectedGameId){gameId=selectedGameId;sessionId=null;IsPending=true;}
    public void Confirm(Guid selectedGameId,Guid? launchedSessionId)
    {
        if(!IsPending||gameId!=selectedGameId)return;sessionId=launchedSessionId;
    }
    public bool TryComplete(GameSession session)
    {
        if(!IsPending||session.GameId!=gameId||!sessionId.HasValue||session.Id!=sessionId||!session.EndUtc.HasValue)return false;
        Clear();return true;
    }
    public bool TryFail(Guid selectedGameId)
    {
        if(!IsPending||gameId!=selectedGameId)return false;Clear();return true;
    }
    public void Clear(){gameId=null;sessionId=null;IsPending=false;}
}
