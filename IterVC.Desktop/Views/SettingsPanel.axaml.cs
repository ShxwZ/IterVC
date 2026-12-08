using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using IterVC.Desktop.ViewModels;

namespace IterVC.Desktop.Views;

public sealed partial class SettingsPanel : UserControl
{
    public SettingsPanel()
    {
        InitializeComponent();
        SettingsTabs.SelectionChanged += CancelCaptureOutsideSettingsTab;
        ProfileEditor.PropertyChanged += FocusProfileNameWhenEditorOpens;
    }

    private void CancelCaptureOutsideSettingsTab(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is TabControl { SelectedItem: var selected }
            && !ReferenceEquals(selected, SettingsTab)
            && ShortcutCapture?.Hotkeys is { RecordingAction: not null })
            ShortcutCapture.CancelCapture();
    }

    private void FocusProfileNameWhenEditorOpens(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty || !ProfileEditor.IsVisible) return;

        // Wait for the layout pass that makes the TextBox visible before focusing it.
        Dispatcher.UIThread.Post(() =>
        {
            ProfileNameBox.Focus();
            ProfileNameBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OnProfileNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel { Audio.Profiles: var profiles }) return;

        if (e.Key == Key.Enter)
        {
            if (profiles.ConfirmEditCommand.CanExecute(null))
                profiles.ConfirmEditCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            profiles.CancelEditCommand.Execute(null);
            e.Handled = true;
        }
    }
}
