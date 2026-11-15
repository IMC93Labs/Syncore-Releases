using System.Xml.Linq;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RemoteReviewPolishV0433Tests
{
    private static readonly string Codigo=FindCodigo();

    [Fact]
    public async Task ReviewShowsLoadingImmediatelyAndTransitionsInTheSameModel()
    {
        var completion=new TaskCompletionSource<RemoteLibraryDiscovery>(TaskCreationOptions.RunContinuationsAsynchronously);var model=new RemoteDataReviewModel(_=>completion.Task);var loading=model.LoadAsync();Assert.True(model.IsLoading);Assert.False(model.HasResults);Assert.Empty(model.Items);completion.SetResult(Discovery());await loading;Assert.False(model.IsLoading);Assert.True(model.HasResults);Assert.Equal(7,model.Items.Count);Assert.Contains("1 juego recuperable",model.Summary);
    }

    [Fact]
    public async Task ReviewErrorCanRetryWithoutKeepingOldResults()
    {
        var attempts=0;var model=new RemoteDataReviewModel(_=>++attempts==1?Task.FromException<RemoteLibraryDiscovery>(new IOException("fallo simulado")):Task.FromResult(Discovery()));await model.LoadAsync();Assert.True(model.HasError);Assert.False(model.HasResults);Assert.Empty(model.Items);Assert.Contains("inténtalo de nuevo",model.ErrorMessage);await model.LoadAsync();Assert.Equal(2,attempts);Assert.False(model.HasError);Assert.True(model.HasResults);
    }

    [Fact]
    public void ExistingClassificationAndSixExcludedResiduesRemainUnchanged()
    {
        var model=new RemoteDataReviewModel(Discovery());Assert.Single(model.Items,value=>value.Status=="Juego recuperable"&&value.Action=="Se recuperará");Assert.Equal(6,model.Items.Count(value=>value.Status=="Posible residuo de prueba"&&value.Action=="No se importará"));Assert.Contains("1 historial incompleto",model.Summary);
    }

        private static RemoteLibraryDiscovery Discovery()
    {
        var items=new List<RemoteDataReviewItem>{new("game-real","Juego real",RemoteDataClassification.ValidGame,"Juego recuperable.",HistoryStatus:RemoteHistoryStatus.PreviousPackageMissing)};items.AddRange(Enumerable.Range(1,6).Select(index=>new RemoteDataReviewItem($"probe-{index}",$"Residuo {index}",RemoteDataClassification.ConfirmedProbe,"Firma histórica")));return new(new(),items,Guid.NewGuid());
    }
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){if(File.Exists(Path.Combine(current.FullName,"SynCore.sln")))return current.FullName;current=current.Parent;}throw new DirectoryNotFoundException("Codigo no encontrado");}
}
