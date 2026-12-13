using Hisingen.App.Platform;
using Hisingen.App.Views;
using Hisingen.Domain;
using Hisingen.Persistence.Refresh;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Graphics;

namespace Hisingen.App.Tests;

/// <summary>What the main window does when the tray panel opens and closes over it.</summary>
[TestClass]
public sealed class CompactPanelReturnTests
{
    private static readonly ShellPoint Anchor = new(1800, 1060);
    private static readonly ShellRect Icon = new(1788, 1048, 24, 24);

    [TestMethod]
    public void EscapeAfterCloseToTrayLeavesTheMainWindowClosed()
    {
        var host = new Host();
        host.Controller.OpenExpanded();

        host.CloseMainWindowToTray();
        host.Controller.Toggle(Anchor, Icon);
        host.Panel.PressEscape();

        Assert.IsEmpty(host.Returns);
        Assert.AreEqual(1, host.Shown, "Only the first open shows the main window.");
        Assert.AreEqual(ShellSurface.Hidden, host.Shell.Surface);
        Assert.IsFalse(host.Panel.Visible);
    }

    [TestMethod]
    public void EscapeReturnsAMainWindowThatWasOnScreenWithFocus()
    {
        var host = new Host();
        host.Controller.OpenExpanded();
        host.OnScreen = true;

        host.Controller.Toggle(Anchor, Icon);
        host.Panel.PressEscape();

        CollectionAssert.AreEqual(new[] { true }, host.Returns);
        Assert.AreEqual(1, host.Hidden);
    }

    [TestMethod]
    public void ClickingAwayReturnsTheMainWindowWithoutTakingFocus()
    {
        var host = new Host();
        host.Controller.OpenExpanded();
        host.OnScreen = true;

        host.Controller.Toggle(Anchor, Icon);
        host.Panel.LoseFocus();

        CollectionAssert.AreEqual(new[] { false }, host.Returns);
    }

    [TestMethod]
    public void AMinimizedMainWindowStaysMinimized()
    {
        var host = new Host();
        host.Controller.OpenExpanded();
        host.OnScreen = false;

        host.Controller.Toggle(Anchor, Icon);
        host.Panel.PressEscape();

        Assert.AreEqual(0, host.Hidden, "A minimized window keeps its taskbar button.");
        Assert.IsEmpty(host.Returns);
    }

    private sealed class Host
    {
        public Host()
        {
            Controller = new CompactPanelController(
                Shell, () => 96, () => new ShellRect(0, 0, 1920, 1040), Panel,
                () => Shown++, () => Hidden++)
            {
                ExpandedOnScreen = () => OnScreen,
                ReturnToExpanded = Returns.Add
            };
        }

        public ShellViewModel Shell { get; } = new();

        public FakePanel Panel { get; } = new();

        public CompactPanelController Controller { get; }

        public List<bool> Returns { get; } = [];

        public bool OnScreen { get; set; }

        public int Shown { get; private set; }

        public int Hidden { get; private set; }

        /// <summary>What MainWindow.OnClosing does when the reader presses the close button.</summary>
        public void CloseMainWindowToTray()
        {
            OnScreen = false;
            Controller.NotifyExpandedHidden();
        }
    }

    private sealed class FakePanel : ICompactPanel
    {
        public event Action? CloseRequested;
        public event Action? FocusLost;
        public event Action? OpenExpandedRequested { add { } remove { } }
        public event Action? RefreshRequested { add { } remove { } }
        public event Action? SettingsRequested { add { } remove { } }
        public event Action<NowCommandRequest>? QuickControlRequested { add { } remove { } }
        public event Action<string>? CarSelected { add { } remove { } }
        public event Action<string>? TabActivated { add { } remove { } }

        public bool Visible { get; private set; }

        public void PressEscape() => CloseRequested?.Invoke();

        public void LoseFocus() => FocusLost?.Invoke();

        public void ShowNear(RectInt32 frame) => Visible = true;

        public void HidePanel() => Visible = false;

        public void SetReducedMotion(bool reduced) { }

        public void SetReadouts(
            CompactReadouts value,
            IReadOnlyDictionary<NowQuickControl, NowCommandRequest>? intents = null,
            NowVehicleSnapshot? controls = null,
            IReadOnlyList<NowQuickControl>? selectedControls = null)
        { }

        public void SetTabData(CompactTabData? data) { }
    }
}
