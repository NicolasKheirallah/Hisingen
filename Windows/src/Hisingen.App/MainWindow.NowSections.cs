using Hisingen.App.Views;
using Hisingen.Domain;

namespace Hisingen.App;

public sealed partial class MainWindow
{
    /// <summary>
    /// Selects Car and jumps to the anchor once the page has been measured, so a Now attention
    /// row opens the section that raised it rather than the top of the page.
    /// </summary>
    internal bool OpenCarSection(string anchorId)
    {
        if (string.IsNullOrWhiteSpace(anchorId))
        {
            return false;
        }

        SelectSurface(ViewSurface.Car);
        DispatcherQueue.TryEnqueue(() =>
            DispatcherQueue.TryEnqueue(() => FindPage<CarPage>()?.OpenSectionFromNow(anchorId)));
        return true;
    }
}
