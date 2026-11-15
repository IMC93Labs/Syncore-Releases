using SynCore.App.Services;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleGameEditorV1015Rc11Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact]
    public void PhysicalTextEditingPreservesCaretAndReplacesTheRealSelection()
    {
        Assert.Equal(new("abXef",3),ConsoleTextEditing.Insert("abcdef",2,2,"X"));
        Assert.Equal(new("abef",2),ConsoleTextEditing.DeletePrevious("abcdef",2,2));
        Assert.Equal(new("acdef",1),ConsoleTextEditing.DeletePrevious("abcdef",2,0));
        var shell=AppFile("ConsoleShellWindow.xaml.cs");Assert.Contains("ConsoleEditor.IsNativeTextInputFocused)return",shell);
    }

    [Fact]
    public void AppliedAssetIsFirstEvenOutsideTopEightAndIsNeverDuplicated()
    {
        var rankings=Enumerable.Range(0,8).Select(index=>Rank($"candidate-{index}")).ToArray();var current=Path.Combine(Path.GetTempPath(),"manual-current.png");var list=VisualCandidateDisplayList.Build(VisualAssetLogicalType.Cover,rankings,current);
        Assert.Equal(9,list.Count);Assert.True(list[0].IsCurrent);Assert.Equal(current,list[0].AppliedPath);Assert.Equal(8,list.Skip(1).Select(value=>value.Ranked.Candidate.ProviderAssetId).Distinct().Count());

        var applied=new AutomaticVisualAssetSelection("Cover","Cover","steamgriddb","candidate-3","https://example.test/3.png",current,600,900,2d/3d,"image/png","png","hash",1,100,"winner",DateTimeOffset.UtcNow);
        list=VisualCandidateDisplayList.Build(VisualAssetLogicalType.Cover,rankings,current,applied);Assert.Equal(8,list.Count);Assert.True(list[0].IsCurrent);Assert.Equal("candidate-3",list[0].Ranked.Candidate.ProviderAssetId);Assert.Equal(1,list.Count(value=>value.Ranked.Candidate.ProviderAssetId=="candidate-3"));
    }

    [Fact]
    public void RestoreAutomaticPresentsTheWinnerImmediatelyAsCurrent()
    {
        var rankings=new[]{Rank("winner"),Rank("second")};var list=VisualCandidateDisplayList.Build(VisualAssetLogicalType.Cover,rankings,null,null,rankings[0]);
        Assert.True(list[0].IsCurrent);Assert.Equal("winner",list[0].Ranked.Candidate.ProviderAssetId);Assert.Equal(2,list.Count);
        foreach(var source in new[]{AppFile("ConsoleGameEditorOverlay.xaml.cs"),AppFile("VisualCandidatePickerWindow.xaml.cs")})Assert.Contains("RestoreAutomatic:true",source,StringComparison.OrdinalIgnoreCase);
    }

        [Fact]
    public void HeldDirectionRepeatsAfterDelayWithoutRepeatingAccept()
    {
        var clock=new Clock();var processor=new GamepadStateProcessor(clock);processor.Configure(20,"Normal");Assert.Equal([ConsoleAction.Down],processor.Process(new(GamepadStateProcessor.DPadDown,0,0)));clock.Advance(239);Assert.Empty(processor.Process(new(GamepadStateProcessor.DPadDown,0,0)));clock.Advance(1);Assert.Equal([ConsoleAction.Down],processor.Process(new(GamepadStateProcessor.DPadDown,0,0)));clock.Advance(50);Assert.Equal([ConsoleAction.Down],processor.Process(new(GamepadStateProcessor.DPadDown,0,0)));
        var shell=AppFile("ConsoleShellWindow.xaml.cs");Assert.Contains("input.ShouldProcess(editorAction,e.IsRepeat)",shell);Assert.Contains("BringIntoView",AppFile("ConsoleGameEditorOverlay.xaml.cs"));
    }

    private static RankedVisualCandidate Rank(string id){var candidate=new UnifiedVisualCandidate(VisualAssetLogicalType.Cover,"steamgriddb",id,"Grid",$"https://example.test/{id}.png",null,600,900,"image/png",false,1,[],true,$"https://example.test/{id}-thumb.png");return UnifiedVisualAssetScorer.Score(VisualAssetLogicalType.Cover,candidate)!;}
    private sealed class Clock:IMonotonicGamepadClock{public TimeSpan Now{get;private set;}public void Advance(int milliseconds)=>Now+=TimeSpan.FromMilliseconds(milliseconds);}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
