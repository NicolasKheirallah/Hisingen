using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Hisingen.App.Views.Car;

/// <summary>
/// Picks the card body for one entry in the Car page's unified composition list. Sections and
/// command cards share one order on macOS, so they also share one ItemsControl here.
/// </summary>
public sealed partial class CarCardTemplateSelector : DataTemplateSelector
{
    public DataTemplate? SectionTemplate { get; set; }

    public DataTemplate? CommandTemplate { get; set; }

    protected override DataTemplate SelectTemplateCore(object item) => item switch
    {
        CarInfoSection => SectionTemplate ?? base.SelectTemplateCore(item),
        CarCommandCard => CommandTemplate ?? base.SelectTemplateCore(item),
        _ => base.SelectTemplateCore(item)
    };
}
