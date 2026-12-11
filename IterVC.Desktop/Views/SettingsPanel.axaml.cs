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

    /// <summary>Inserts the clicked OSC token into the template at the caret (or over the selection).</summary>
    private void OnOscTokenClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Button { Content: string token }) return;
        var text = OscTemplateBox.Text ?? string.Empty;
        var start = Math.Clamp(Math.Min(OscTemplateBox.SelectionStart, OscTemplateBox.SelectionEnd), 0, text.Length);
        var end = Math.Clamp(Math.Max(OscTemplateBox.SelectionStart, OscTemplateBox.SelectionEnd), 0, text.Length);
        if (!OscTemplateBox.IsFocused && start == 0 && end == 0) start = end = text.Length; // Not focused yet: append.

        OscTemplateBox.Text = text[..start] + token + text[end..];
        OscTemplateBox.Focus();
        OscTemplateBox.SelectionStart = OscTemplateBox.SelectionEnd = OscTemplateBox.CaretIndex = start + token.Length;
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
