using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleOverlayOwnershipC1Tests
{
    [Fact] public void ConsoleWithoutOverlayOwnsFocus(){var state=new ConsoleOverlayOwnershipCoordinator();state.EnterConsole();Assert.Equal(ConsoleFocusOwner.Console,state.FocusOwner);Assert.Empty(state.Active);}
    [Fact] public void InteractiveOpenCloseAndDuplicatesAreIdempotent(){var state=new ConsoleOverlayOwnershipCoordinator();state.EnterConsole();var overlay=new ConsoleOverlayRegistration("control-center",ConsoleOverlayKind.ControlCenter,ConsoleOverlayInteraction.Interactive);Assert.True(state.TryOpen(overlay));Assert.True(state.TryOpen(overlay));Assert.Single(state.Active);Assert.Equal(ConsoleFocusOwner.InteractiveOverlay,state.FocusOwner);Assert.True(state.Close(overlay.Id));Assert.False(state.Close(overlay.Id));Assert.Equal(ConsoleFocusOwner.Console,state.FocusOwner);}
    [Fact] public void IncompatibleInteractiveOverlayIsRejected(){var state=new ConsoleOverlayOwnershipCoordinator();state.EnterConsole();Assert.True(state.TryOpen(new("control-center",ConsoleOverlayKind.ControlCenter,ConsoleOverlayInteraction.Interactive)));Assert.False(state.TryOpen(new("dialog",ConsoleOverlayKind.ModalDialog,ConsoleOverlayInteraction.Interactive)));Assert.Single(state.Active);}
    [Fact] public void PassiveOverlayDoesNotTakeInteractiveOwnership(){var state=new ConsoleOverlayOwnershipCoordinator();state.EnterConsole();Assert.True(state.TryOpen(new("notification",ConsoleOverlayKind.Notification,ConsoleOverlayInteraction.Passive)));Assert.True(state.TryOpen(new("future-osd",ConsoleOverlayKind.Osd,ConsoleOverlayInteraction.Passive)));Assert.Equal(ConsoleFocusOwner.Console,state.FocusOwner);Assert.Equal(2,state.Active.Count);}
    [Fact] public void ConsoleExitClearsAllOwnership(){var state=new ConsoleOverlayOwnershipCoordinator();state.EnterConsole();state.TryOpen(new("dialog",ConsoleOverlayKind.ModalDialog,ConsoleOverlayInteraction.Interactive));state.ExitConsole();Assert.False(state.IsConsoleActive);Assert.Equal(ConsoleFocusOwner.None,state.FocusOwner);Assert.Empty(state.Active);Assert.False(state.TryOpen(new("late",ConsoleOverlayKind.ModalDialog,ConsoleOverlayInteraction.Interactive)));}
}
