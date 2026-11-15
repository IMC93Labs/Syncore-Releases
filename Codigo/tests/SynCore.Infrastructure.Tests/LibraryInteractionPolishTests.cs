using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LibraryInteractionPolishTests
{
    [Fact] public void InstalledRemoteGameWithMissingCacheOffersProtectionRecovery()
    {
        var game=new Game{Name="Juego sintético"};
        var installation=new GameInstallation{GameId=game.Id,IsInstalled=true,LaunchPath=@"C:\Synthetic\Game.exe"};
        var remote=new RemoteGameCatalogEntry{GameId=game.Id,Name=game.Name};
        var health=new SaveHealthResult(game.Id,SaveHealthState.RequiresAttention,"No se encuentra el SaveCache local.",@"C:\Synthetic\Saves",@"C:\Synthetic\Cache",@"C:\Synthetic\Cache",false,"Disponible");
        var item=new LibraryGameItem(game,installation,remoteGame:remote,hasSavePath:true,isDriveConnected:true,saveHealthResult:health);
        Assert.True(item.NeedsProtectionRecovery);
        Assert.Equal("Reparar protección",item.PrimaryActionText);
        Assert.Equal("Necesita revisión",item.HumanStatus);
        Assert.Equal("Jugar",new LibraryGameItem(game,installation,remoteGame:remote,hasSavePath:true,isDriveConnected:true,
            saveHealthResult:health with{State=SaveHealthState.ProtectionCorrect}).PrimaryActionText);
    }

    [Fact] public void ListAndGridExposeTheSameContextActions()
    {
        WpfTestHost.Run(()=>
        {
            var model=new MainViewModel(true);
            var window=new MainWindow(model,true);
            var list=(ListBox)window.FindName("LibraryGameList");
            var grid=(ListBox)window.FindName("LibraryGridView");
            var listCard=Assert.IsType<Grid>(list.ItemTemplate.LoadContent());
            var gridCard=Assert.IsType<Grid>(grid.ItemTemplate.LoadContent());
            Assert.NotNull(listCard.Background);
            Assert.NotNull(listCard.ContextMenu);
            Assert.Equal(gridCard.ContextMenu.Items.OfType<MenuItem>().Select(x=>x.Header),listCard.ContextMenu.Items.OfType<MenuItem>().Select(x=>x.Header));
            window.Close();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HealthNotificationExpiresWithoutDiscardingHealthResult(bool hasProblem)
    {
        WpfTestHost.Run(async ()=>
        {
            var model=new MainViewModel(true);
            var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            var results=(Dictionary<Guid,SaveHealthResult>)typeof(MainViewModel).GetField("saveHealthResults",flags)!.GetValue(model)!;
            results.Clear();
            var id=Guid.NewGuid();
            if(hasProblem)results[id]=new(id,SaveHealthState.Unprotected,"Ruta pendiente",null,null,null,false,"");
            var hidden=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(model.IsSaveHealthNotificationVisible)&&!model.IsSaveHealthNotificationVisible)hidden.TrySetResult();};
            typeof(MainViewModel).GetMethod("ShowSaveHealthNotification",flags)!.Invoke(model,new object[]{true});
            Assert.True(model.IsSaveHealthNotificationVisible);
            await hidden.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(model.IsSaveHealthNotificationVisible);
            Assert.Equal(hasProblem,results.ContainsKey(id));
        });
    }
}
