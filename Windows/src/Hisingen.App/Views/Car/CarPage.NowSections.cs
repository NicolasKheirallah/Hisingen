using Microsoft.UI.Dispatching;

namespace Hisingen.App.Views;

public sealed partial class CarPage
{
    /// <summary>Opens one of the drawn specification sections for a Now attention row.</summary>
    internal void OpenSectionFromNow(string anchorId)
    {
        if (string.IsNullOrWhiteSpace(anchorId))
        {
            return;
        }

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => JumpTo(anchorId));
    }
}
