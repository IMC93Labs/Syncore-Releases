using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControlCenterHelperResilienceTests
{
    private sealed class UnavailableAudio:IControlCenterAudio
    {
        public ControlCenterAudioSnapshot Read(int? processId,DateTimeOffset? started)=>throw new System.IO.FileNotFoundException("Could not load file or assembly 'NAudio.Wasapi'");
        public void Set(string key,string value,int? processId,DateTimeOffset? started)=>throw new System.IO.FileNotFoundException("NAudio.Wasapi");
    }

    [Fact]
    public void AnAudioFailureNeverEscapesFromTheControlCenter()=>WpfTestHost.Run(async()=>
    {
        var view=new ControlCenterView();view.Configure(_=>Task.CompletedTask,new UnavailableAudio());
        await view.RefreshAudioAsync();await view.RefreshAudioAsync();
    });

    [Fact]
    public void DlssIsGivenLongerThanOtherSettingsToBeConfirmed()
    {
        Assert.Equal(TimeSpan.FromSeconds(10),ControlCenterQuickCommandLimits.Acknowledgment("osd"));
        Assert.True(ControlCenterQuickCommandLimits.Acknowledgment("dlss-enable")>=TimeSpan.FromMinutes(2));
    }

    [Fact]
    public void TheHelperIsReopenedOnlyAFewTimesInAShortPeriod()
    {
        var budget=new HelperRestartBudget();var start=DateTimeOffset.UnixEpoch;
        Assert.True(budget.TryTake(start));Assert.True(budget.TryTake(start.AddMinutes(1)));Assert.True(budget.TryTake(start.AddMinutes(2)));
        Assert.False(budget.TryTake(start.AddMinutes(3)));
        Assert.True(budget.TryTake(start.AddMinutes(10)));
    }
}
