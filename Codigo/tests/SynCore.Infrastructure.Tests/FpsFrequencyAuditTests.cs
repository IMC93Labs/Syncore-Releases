using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class FpsFrequencyAuditTests
{
    [Fact]
    public void UnsupportedControlsCannotSendCommandsEvenWithAnActiveGame() => WpfTestHost.Run(() =>
    {
        var commands = new List<ControlCenterQuickCommand>();
        var view = new ControlCenterView();
        view.Configure(command => { commands.Add(command); return Task.CompletedTask; });
        view.SetQuickSnapshot(new(true, true, true, true, true, true, true, true,
            42, DateTimeOffset.UtcNow, "Juego ficticio", "144 Hz · Principal"));
        var panel = (StackPanel)view.FindName("QuickRows");
        var rows = Descendants<Border>(panel).Where(x => x.Tag is "fps-limit" or "frequency").ToArray();
        Assert.Single(rows);Assert.DoesNotContain(Descendants<Border>(panel),row=>Equals(row.Tag,"fps-limit"));
        foreach (var row in rows)
        {
            Assert.False(Assert.Single(Descendants<ComboBox>(row)).IsEnabled);
            Assert.Contains(Descendants<TextBlock>(row), text => text.Text.Contains("No disponible", StringComparison.OrdinalIgnoreCase));
        }
        Assert.Contains(Descendants<TextBlock>(rows.Single(x => Equals(x.Tag, "frequency"))), text => text.Text.Contains("monitor sin confirmar"));
        view.BeginNavigation();
        for (int i = 0; i < 30 && view.FocusedQuickKey != "section-2"; i++) view.Navigate(ControlCenterNavigation.Down);
        Assert.Equal("section-2", view.FocusedQuickKey);
        view.Navigate(ControlCenterNavigation.Accept);
        foreach (var key in new[] { "frequency" })
        {
            for (int i = 0; i < 15 && view.FocusedQuickKey != key; i++) view.Navigate(ControlCenterNavigation.Down);
            Assert.Equal(key, view.FocusedQuickKey);
            view.Navigate(ControlCenterNavigation.Left);
            view.Navigate(ControlCenterNavigation.Right);
            view.Navigate(ControlCenterNavigation.Accept);
        }
        Assert.Empty(commands);
        return Task.CompletedTask;
    });

    [Fact]
    public async Task UnsupportedCommandsDoNotPersistSettings()
    {
        var store = new Store();
        var shell = new ConsoleShellService(store, new ConsolePreferencesService(store));
        await shell.InitializeAsync();
        var before = store.Writes;
        var coordinator = new ControlCenterQuickCoordinator(shell, () => null, () => "");
        foreach (var key in new[] { "fps-limit", "frequency" })
            foreach (var value in new[] { "60", "144", "True" })
                await Assert.ThrowsAsync<InvalidOperationException>(()=>coordinator.ApplyAsync(new(key, value)));
        Assert.Equal(before, store.Writes);
    }

    [Fact]
    public void DisplayFrequencyQueriesWindowsWithoutChangingItsMode()
    {
        var value = ControlCenterDisplayFrequency.Read();
        Assert.True(value == "No disponible" || System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d+ Hz · Principal$"));
        var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../artifacts/fps-hz-audit-20261012"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "display-readback.txt"), value);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    private sealed class Store : ISettingsRepository
    {
        public int Writes;
        private readonly Dictionary<string, string> values = [];
        public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key, string value, CancellationToken ct = default) { Writes++; values[key] = value; return Task.CompletedTask; }
    }
}
