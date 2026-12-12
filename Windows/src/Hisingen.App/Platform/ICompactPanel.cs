using Hisingen.App.Views;
using Hisingen.Domain;
using Windows.Graphics;

namespace Hisingen.App.Platform;

/// <summary>What <see cref="CompactPanelController"/> needs from the tray panel window.</summary>
internal interface ICompactPanel
{
    event Action? CloseRequested;
    event Action? FocusLost;
    event Action? OpenExpandedRequested;
    event Action? RefreshRequested;
    event Action? SettingsRequested;
    event Action<NowCommandRequest>? QuickControlRequested;
    event Action<string>? CarSelected;
    event Action<string>? TabActivated;

    void ShowNear(RectInt32 frame);
    void HidePanel();
    void SetReducedMotion(bool reduced);
    void SetReadouts(
        CompactReadouts value,
        IReadOnlyDictionary<NowQuickControl, NowCommandRequest>? intents = null,
        NowVehicleSnapshot? controls = null,
        IReadOnlyList<NowQuickControl>? selectedControls = null);
    void SetTabData(CompactTabData? data);
}
