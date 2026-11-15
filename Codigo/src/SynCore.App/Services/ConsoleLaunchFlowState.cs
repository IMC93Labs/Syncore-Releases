namespace SynCore.App.Services;

internal enum ConsoleLaunchStage { Idle,Launching,Running,Returning,Saving,Returned,Failed }
internal sealed record ConsoleLaunchFlowSnapshot(Guid GameId,Guid? SessionId,ConsoleLaunchStage Stage,long Generation);

internal sealed class ConsoleLaunchFlowState
{
    private readonly object gate=new();private long generation;private ConsoleLaunchFlowSnapshot? current;
    public ConsoleLaunchFlowSnapshot? Current{get{lock(gate)return current;}}
    public ConsoleLaunchFlowSnapshot Begin(Guid gameId){lock(gate)return current=new(gameId,null,ConsoleLaunchStage.Launching,++generation);}
    public bool Confirm(Guid gameId,Guid? sessionId){lock(gate){if(current is null||current.GameId!=gameId||current.Stage!=ConsoleLaunchStage.Launching||current.SessionId.HasValue&&current.SessionId!=sessionId)return false;current=current with{SessionId=sessionId};return true;}}
    public bool Running(Guid gameId,Guid? sessionId,long? expectedGeneration=null)=>Move(gameId,sessionId,expectedGeneration,ConsoleLaunchStage.Launching,ConsoleLaunchStage.Running);
    public bool Returning(Guid gameId,Guid? sessionId,long? expectedGeneration=null)=>Move(gameId,sessionId,expectedGeneration,ConsoleLaunchStage.Running,ConsoleLaunchStage.Returning)||Move(gameId,sessionId,expectedGeneration,ConsoleLaunchStage.Launching,ConsoleLaunchStage.Returning);
    public bool Saving(Guid gameId,Guid? sessionId,long? expectedGeneration=null)=>Move(gameId,sessionId,expectedGeneration,ConsoleLaunchStage.Returning,ConsoleLaunchStage.Saving);
    public bool Returned(Guid gameId,Guid? sessionId,long? expectedGeneration=null)=>Move(gameId,sessionId,expectedGeneration,ConsoleLaunchStage.Saving,ConsoleLaunchStage.Returned)||Move(gameId,sessionId,expectedGeneration,ConsoleLaunchStage.Returning,ConsoleLaunchStage.Returned);
    public bool Failed(Guid gameId,Guid? sessionId=null,long? expectedGeneration=null)=>Move(gameId,sessionId,expectedGeneration,ConsoleLaunchStage.Launching,ConsoleLaunchStage.Failed);
    public bool IsCurrent(Guid gameId,Guid? sessionId,long expectedGeneration,ConsoleLaunchStage stage){lock(gate)return Matches(gameId,sessionId,expectedGeneration,stage);}
    private bool Move(Guid gameId,Guid? sessionId,long? expectedGeneration,ConsoleLaunchStage expected,ConsoleLaunchStage next){lock(gate){if(!Matches(gameId,sessionId,expectedGeneration,expected))return false;current=current! with{SessionId=current!.SessionId??sessionId,Stage=next};return true;}}
    private bool Matches(Guid gameId,Guid? sessionId,long? expectedGeneration,ConsoleLaunchStage expected)=>current is not null&&current.GameId==gameId&&current.Stage==expected&&(!expectedGeneration.HasValue||current.Generation==expectedGeneration)&&(!sessionId.HasValue||current.SessionId==sessionId);
}
