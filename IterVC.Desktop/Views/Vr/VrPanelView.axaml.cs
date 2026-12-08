using Avalonia.Controls;

namespace IterVC.Desktop.Views.Vr;

/// <summary>The in-headset panel, rendered off-screen by <see cref="Services.SteamVr.VrPanelHost"/>.</summary>
public sealed partial class VrPanelView : UserControl
{
    public VrPanelView()
    {
        InitializeComponent();
    }
}
