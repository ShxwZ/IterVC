using Avalonia.Controls;

namespace IterVC.Desktop.Views.Vr;

/// <summary>The compact wrist menu, rendered off-screen by <see cref="Services.SteamVr.VrPanelHost"/>.</summary>
public sealed partial class WristMenuView : UserControl
{
    public WristMenuView()
    {
        InitializeComponent();
    }
}
