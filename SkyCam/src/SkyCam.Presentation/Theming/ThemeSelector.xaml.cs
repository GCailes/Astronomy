using System.Windows.Controls;

namespace SkyCam.Presentation.Theming;

/// <summary>Theme drop-down plus night-vision brightness sliders, bound to <see cref="ThemeManager.Instance"/>.</summary>
public partial class ThemeSelector : UserControl
{
    public ThemeSelector()
    {
        InitializeComponent();
    }
}
