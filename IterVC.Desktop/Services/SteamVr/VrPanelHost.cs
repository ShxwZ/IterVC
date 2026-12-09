using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Embedding;
using Avalonia.Controls.Embedding.Offscreen;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IterVC.Core.SteamVr;
using IterVC.Desktop.ViewModels;
using IterVC.Desktop.Views.Vr;

namespace IterVC.Desktop.Services.SteamVr;

/// <summary>
/// Hosts an in-headset view (<see cref="VrPanelView"/> or <see cref="WristMenuView"/>) in an off-screen top
/// level, renders it to BGRA frames while SteamVR shows it, and turns laser-pointer input into clicks. Input uses hit testing plus the
/// controls' automation providers (public API), so buttons run their commands exactly as on the desktop.
/// Must be used on the UI thread.
/// </summary>
internal sealed class VrPanelHost : IDisposable
{
    public const int DashboardWidth = 1024;
    public const int DashboardHeight = 640;
    public const int WristWidth = 640;
    public const int WristHeight = 400;
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(66);
    private const double ScrollStep = 60;
    private const string HoverClass = "vr-hover";
    private const string PressedClass = "vr-pressed";

    private readonly EmbeddableControlRoot _root;
    private readonly RenderTargetBitmap _bitmap;
    private readonly DispatcherTimer _timer;
    private readonly Action<byte[], int, int> _submitFrame;
    private readonly int _width;
    private readonly int _height;
    private readonly byte[] _frame;
    private readonly byte[] _previousFrame;
    private bool _hasPreviousFrame;
    private bool _visible;
    private bool _disposed;
    private Button? _hovered;
    private Button? _pressed;
    private Point _lastPointer = new(-1, -1);

    public VrPanelHost(Control view, int width, int height, Action<byte[], int, int> submitFrame)
    {
        _submitFrame = submitFrame;
        _width = width;
        _height = height;
        _frame = new byte[width * height * 4];
        _previousFrame = new byte[width * height * 4];
        _root = new EmbeddableControlRoot(new OffscreenPanelImpl { ClientSize = new Size(width, height) })
        {
            Content = view
        };
        _root.Prepare();
        _bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        _timer = new DispatcherTimer(FrameInterval, DispatcherPriority.Render, (_, _) => RenderFrame());
    }

    /// <summary>Starts or stops rendering. Nothing is rendered while the panel is not visible.</summary>
    public void SetVisible(bool visible)
    {
        if (_disposed || _visible == visible) return;
        _visible = visible;
        if (visible)
        {
            _hasPreviousFrame = false;
            RenderFrame();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            ClearPointerState();
        }
    }

    public void HandlePointer(SteamVrPointerEvent pointer)
    {
        if (_disposed) return;
        switch (pointer.Kind)
        {
            case SteamVrPointerKind.Move:
                _lastPointer = new Point(pointer.X, pointer.Y);
                SetHovered(FindButton(_lastPointer));
                break;
            case SteamVrPointerKind.Down:
                _lastPointer = new Point(pointer.X, pointer.Y);
                SetPressed(FindButton(_lastPointer));
                break;
            case SteamVrPointerKind.Up:
                _lastPointer = new Point(pointer.X, pointer.Y);
                var target = FindButton(_lastPointer);
                var pressed = _pressed;
                SetPressed(null);
                if (pressed is not null && ReferenceEquals(pressed, target)) Invoke(pressed);
                break;
            case SteamVrPointerKind.Leave:
                ClearPointerState();
                break;
            case SteamVrPointerKind.Scroll:
                Scroll(pointer.ScrollDelta);
                break;
        }

        // Show the feedback right away instead of waiting for the next tick.
        if (_visible) RenderFrame();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _root.Content = null;
        _root.Dispose();
        _bitmap.Dispose();
    }

    private void RenderFrame()
    {
        if (_disposed) return;
        // Run any pending layout now: input and bindings may have changed sizes or scroll offsets since
        // the last frame, and the off-screen root has no render loop that would do it first.
        _root.UpdateLayout();
        _bitmap.Render(_root);

        var handle = GCHandle.Alloc(_frame, GCHandleType.Pinned);
        try
        {
            _bitmap.CopyPixels(new PixelRect(0, 0, _width, _height), handle.AddrOfPinnedObject(),
                _frame.Length, _width * 4);
        }
        finally { handle.Free(); }

        if (_bitmap.Format is { } format && format == PixelFormat.Rgba8888) SwapRedBlue(_frame);

        // Skip identical frames: most of the time only the meters move, and often not even those.
        if (_hasPreviousFrame && _frame.AsSpan().SequenceEqual(_previousFrame)) return;
        _frame.CopyTo(_previousFrame, 0);
        _hasPreviousFrame = true;
        _submitFrame(_frame, _width, _height);
    }

    private Button? FindButton(Point point)
    {
        var visual = HitTest(_root, point);
        var button = visual as Button ?? visual?.FindAncestorOfType<Button>();
        return button is { IsEffectivelyEnabled: true } ? button : null;
    }

    /// <summary>
    /// Returns the deepest visible, hit-testable visual under the point. Only children whose bounds contain
    /// the point are visited, so content scrolled out of a viewport is never hit.
    /// </summary>
    private Visual? HitTest(Visual parent, Point point)
    {
        foreach (var child in parent.GetVisualChildren().Reverse())
        {
            if (!child.IsVisible || child is InputElement { IsHitTestVisible: false }) continue;
            var transform = child.TransformToVisual(_root);
            if (transform is null || !new Rect(child.Bounds.Size).TransformToAABB(transform.Value).Contains(point))
                continue;
            return HitTest(child, point) ?? child;
        }

        return null;
    }

    private static void Invoke(Button button)
    {
        var peer = ControlAutomationPeer.CreatePeerForElement(button);
        if (peer.GetProvider<IToggleProvider>() is { } toggle) toggle.Toggle();
        else peer.GetProvider<IInvokeProvider>()?.Invoke();
    }

    private void Scroll(double delta)
    {
        var target = HitTest(_root, _lastPointer);
        var viewer = target as ScrollViewer ?? target?.FindAncestorOfType<ScrollViewer>();
        if (viewer is null) return;
        var maxY = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
        var y = Math.Clamp(viewer.Offset.Y - delta * ScrollStep, 0, maxY);
        viewer.Offset = new Vector(viewer.Offset.X, y);
    }

    private void SetHovered(Button? button)
    {
        if (ReferenceEquals(_hovered, button)) return;
        _hovered?.Classes.Remove(HoverClass);
        _hovered = button;
        _hovered?.Classes.Add(HoverClass);
    }

    private void SetPressed(Button? button)
    {
        if (ReferenceEquals(_pressed, button)) return;
        _pressed?.Classes.Remove(PressedClass);
        _pressed = button;
        _pressed?.Classes.Add(PressedClass);
    }

    private void ClearPointerState()
    {
        SetHovered(null);
        SetPressed(null);
        _lastPointer = new Point(-1, -1);
    }

    private static void SwapRedBlue(byte[] pixels)
    {
        for (var i = 0; i + 3 < pixels.Length; i += 4)
            (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
    }

    /// <summary>Platform surface of the off-screen top level; IterVC only renders it to bitmaps.</summary>
    private sealed class OffscreenPanelImpl : OffscreenTopLevelImplBase
    {
        public override IMouseDevice MouseDevice => null!;
        public override IEnumerable<object> Surfaces => [];
    }
}
