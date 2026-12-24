using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SoundGuard.Views;

public partial class SettingsView : UserControl
{
    // Design units of the 840 x 600 settings canvas (the page is scaled by a Viewbox).
    private const double ItemHeight = 33.0;
    private const double PopupChrome = 14.0;

    public SettingsView()
    {
        InitializeComponent();
    }

    /// <summary>Shows only the settings panel for the selected category tab.</summary>
    private void Category_Checked(object sender, RoutedEventArgs e)
    {
        if (MicPanel is null || LimitPanel is null || AlertsPanel is null || AppPanel is null) return;
        if (sender is not RadioButton rb || rb.Tag is not string tag || !int.TryParse(tag, out int index)) return;

        MicPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        LimitPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        AlertsPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        AppPanel.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Keeps every dropdown list inside the SoundGuard window: the list opens upward when there is
    /// not enough room below, and its height is limited to the room that is left inside the window.
    /// </summary>
    private void Combo_DropDownOpened(object sender, EventArgs e)
    {
        if (sender is not ComboBox combo) return;
        if (combo.Template.FindName("PART_Popup", combo) is not Popup popup) return;

        Window? window = Window.GetWindow(this);
        if (window == null) return;

        int count = combo.Items.Count;
        if (count == 0) return;

        // Measure on screen (pixel coordinates), so display scaling and the Viewbox zoom are handled for us.
        double comboTop = combo.PointToScreen(new Point(0, 0)).Y;
        double comboBottom = combo.PointToScreen(new Point(0, combo.ActualHeight)).Y;
        double scale = combo.ActualHeight > 0 ? Math.Max(0.1, (comboBottom - comboTop) / combo.ActualHeight) : 1.0;
        double windowTop = window.PointToScreen(new Point(0, 0)).Y;
        double windowBottom = window.PointToScreen(new Point(0, window.ActualHeight)).Y;

        // Leave 8 px of padding at the window edge for the popup margin.
        double below = Math.Max(0, windowBottom - comboBottom - 8);
        double above = Math.Max(0, comboTop - windowTop - 8);
        double wanted = (count * ItemHeight + 8) * scale;

        bool openDown = below >= wanted || below >= above;
        double available = openDown ? below : above;

        popup.Placement = openDown ? PlacementMode.Bottom : PlacementMode.Top;
        popup.VerticalOffset = openDown ? 4 : -4;
        popup.HorizontalOffset = 0;

        double listPx = Math.Min(wanted, Math.Max((ItemHeight + 4) * scale, available - PopupChrome * scale));
        combo.MaxDropDownHeight = listPx / scale; // back to design units for the combo template
    }
}
