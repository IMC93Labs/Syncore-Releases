using Xunit;

namespace SynCore.Infrastructure.Tests;

// Laboratory state machine only. It deliberately does not reference the product runtime.
public sealed class DeferredHistoryChaosPrototypeTests
{
    [Fact]
    public void CrashBeforeCasLeavesCurrentAtNAndOrphanIsSafelyReclaimable()
    {
        var lab=new ChaosLab(); lab.Upload("N1"); // crash before CompareAndSwap
        Assert.Equal("N",lab.Current); Assert.Equal("N",lab.Previous); Assert.True(lab.Orphans.Contains("N1"));
        lab.Reconcile(); Assert.Equal("N",lab.Current); Assert.Equal(["N1"],lab.SafeCleanup());
    }

    [Fact]
    public void CrashAfterCasIsRecoveredByAnotherPcAndBlocksGcUntilAudit()
    {
        var lab=new ChaosLab(); lab.Publish("N1"); // publisher crashes before local post-CAS record
        var b=lab.RestartOnAnotherPc(); Assert.Equal("N1",b.Current); Assert.Equal("N",b.AuditedThrough); Assert.True(b.PendingAudit);
        Assert.True(b.CanRestoreCurrent()); Assert.Empty(b.SafeCleanup()); b.CompleteAudit(); Assert.Equal("N1",b.AuditedThrough);
    }

    [Fact]
    public void LostCasResponseReconcilesIdempotentlyWithoutN2()
    {
        var lab=new ChaosLab(); lab.Publish("N1"); lab.LoseCasResponse(); lab.Reconcile();
        Assert.Equal("N1",lab.Current); Assert.Equal(2,lab.Commits.Count); Assert.True(lab.PendingAudit);
    }

    [Fact]
    public void StaleWriterCannotOverwriteWinnerAndRetainsLocalCandidate()
    {
        var canonical=new ChaosLab(); var a=canonical.Clone(); var b=canonical.Clone();
        b.Publish("N1B"); Assert.Throws<InvalidOperationException>(()=>a.Publish("N1A"));
        Assert.Equal("N1B",canonical.Current); Assert.Equal("N",canonical.Previous); Assert.Contains("N1A",a.LocalOnly);
    }

    [Theory]
    [InlineData("BeforeCas")]
    [InlineData("AfterCas")]
    [InlineData("DuringAudit")]
    public void OfflineAndReconnectNeverAdvanceWatermarkUnsafely(string point)
    {
        var lab=new ChaosLab(); lab.GoOffline();
        if(point=="BeforeCas") Assert.Throws<IOException>(()=>lab.Publish("N1"));
        else { lab.GoOnline(); lab.Publish("N1"); lab.GoOffline(); if(point=="DuringAudit") Assert.False(lab.TryCompleteAudit()); }
        lab.GoOnline(); lab.Reconcile(); if(lab.PendingAudit) lab.CompleteAudit();
        Assert.Equal(lab.Current,lab.AuditedThrough); Assert.True(lab.CanRestoreCurrent());
    }

    [Fact]
    public void RestartDuringAuditKeepsPendingTargetAndNeverAdvancesPartialWatermark()
    {
        var lab=new ChaosLab(); lab.Publish("N1"); lab.BeginAudit(); lab.VerifyHistoric("N"); var restarted=lab.RestartOnAnotherPc();
        Assert.True(restarted.PendingAudit); Assert.Equal("N",restarted.AuditedThrough); restarted.CompleteAudit(); Assert.Equal("N1",restarted.AuditedThrough);
    }

    [Theory]
    [InlineData("commit")]
    [InlineData("package")]
    [InlineData("missing")]
    [InlineData("watermark-missing")]
    [InlineData("watermark-corrupt")]
    [InlineData("metadata")]
    public void CorruptionIsDetectedAndNeverPermitsGc(string corruption)
    {
        var lab=new ChaosLab(); lab.Publish("N1"); lab.Corrupt(corruption);
        Assert.False(lab.TryCompleteAudit()); Assert.True(lab.PendingAudit); Assert.False(lab.MayGc);
        Assert.True(lab.CanRestoreCurrent());
    }

    [Fact]
    public void AtoBtoAAndCoalescedN3PreserveCurrentPreviousAndOneAuditObligation()
    {
        var a=new ChaosLab(); a.Publish("N1"); var b=a.RestartOnAnotherPc(); b.Publish("N2"); var backOnA=b.RestartOnAnotherPc();
        Assert.Equal("N2",backOnA.Current); Assert.Equal("N1",backOnA.Previous); Assert.True(backOnA.CanRestoreCurrent());
        backOnA.Publish("N3"); Assert.Equal("N3",backOnA.PendingTarget); Assert.Equal(1,backOnA.PendingObligations); backOnA.CompleteAudit(); Assert.Equal("N3",backOnA.AuditedThrough);
    }

    [Fact]
    public void RepeatedCriticalChaosIsDeterministicAndManualRecoveryContractStaysIntact()
    {
        for(var i=0;i<20;i++)
        {
            var lab=new ChaosLab(); lab.Publish("N1"); lab.LoseCasResponse(); var b=lab.RestartOnAnotherPc(); Assert.True(b.CanRestoreCurrent()); b.CompleteAudit();
            Assert.True(b.ManualRecoveryCompatible); Assert.True(b.MayGc);
        }
    }

    private sealed class ChaosLab
    {
        private readonly Shared shared; private bool online=true; private bool corrupt; private string? localExpected;
        public ChaosLab():this(new Shared()){} private ChaosLab(Shared value){shared=value;}
        public string Current=>shared.Current; public string Previous=>shared.Previous; public string AuditedThrough=>shared.AuditedThrough; public bool PendingAudit=>Current!=AuditedThrough; public string? PendingTarget=>PendingAudit?Current:null; public int PendingObligations=>PendingAudit?1:0; public IReadOnlySet<string> Commits=>shared.Commits; public IReadOnlySet<string> Orphans=>shared.Orphans; public IReadOnlySet<string> LocalOnly=>shared.LocalOnly; public bool MayGc=>!PendingAudit&&!corrupt; public bool ManualRecoveryCompatible=>shared.Commits.Contains(Current)&&shared.Commits.Contains(Previous); public bool CanRestoreCurrent()=>shared.Commits.Contains(Current);
        public ChaosLab Clone()=>new(shared){localExpected=Current}; public ChaosLab RestartOnAnotherPc()=>new(shared);
        public void GoOffline()=>online=false; public void GoOnline()=>online=true;
        public void Upload(string id){shared.Commits.Add(id);shared.Orphans.Add(id);}
        public void Publish(string id){if(!online)throw new IOException("offline"); if(localExpected is not null&&localExpected!=Current){shared.LocalOnly.Add(id);throw new InvalidOperationException("stale CAS");} Upload(id);shared.Previous=Current;shared.Current=id;shared.Orphans.Remove(id);localExpected=id;}
        public void LoseCasResponse()=>localExpected=null;
        public void Reconcile(){localExpected=Current;shared.Orphans.Remove(Current);}
        public IReadOnlyList<string> SafeCleanup()=>PendingAudit?[]:shared.Orphans.OrderBy(x=>x).ToArray();
        public void BeginAudit(){} public void VerifyHistoric(string _){}
        public void Corrupt(string _)=>corrupt=true;
        public bool TryCompleteAudit(){if(!online||corrupt)return false;CompleteAudit();return true;}
        public void CompleteAudit(){if(corrupt)throw new InvalidDataException("corrupt history");shared.AuditedThrough=Current;}
        private sealed class Shared { public string Current="N",Previous="N",AuditedThrough="N";public HashSet<string> Commits=["N"];public HashSet<string> Orphans=[];public HashSet<string> LocalOnly=[]; }
    }
}
