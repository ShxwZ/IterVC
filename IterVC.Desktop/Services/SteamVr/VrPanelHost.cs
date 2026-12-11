using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Embedding;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Embedding.Offscreen;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using IterVC.Core.SteamVr;
using IterVC.Desktop.ViewModels;
using IterVC.Desktop.Views.Vr;

namespace IterVC.Desktop.Services.SteamVr;

/// <summary>
/// Hosts an in-headset view (the <see cref="WristMenuView"/>) in an off-screen top level, renders it to BGRA
/// frames while SteamVR shows it, and turns laser-pointer input into clicks. Input uses hit testing plus the
/// controls' automation providers (public API), so buttons run their commands exactly as on the desktop.
/// Must be used on the UI thread.
/// </summary>
internal sealed class VrPanelHost : IDisposable
{
    /// <summary>Side of the minimized wrist icon.</summary>
    public const int WristIconSize = 120;

    /// <summary>Wrist menu width with only the handle, the actions and the side buttons.</summary>
    public const int WristCollapsedWidth = 432;

    /// <summary>Wrist menu width with the applications or the mix shown next to the actions.</summary>
    public const int WristExpandedWidth = 800;

    public const int WristHeight = 320;
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(66);
    private const double ScrollStep = 60;
    private const string HoverClass = "vr-hover";
    private const string PressedClass = "vr-pressed";
    private const string DragHandleClass = "drag-handle";
    private const string SliderClass = "vr-slider";

    // Horizontal inset at both ends of a bar, so its extremes are reachable with an imprecise laser.
    private const double SliderEndInset = 8;

    // Moving the pressed laser this far turns the press into a scroll of the list under it.
    private const double ScrollDragThreshold = 12;

    private readonly EmbeddableControlRoot _root;
    private readonly OffscreenPanelImpl _surface;
    private readonly Control _view;
    private RenderTargetBitmap _bitmap;
    private readonly DispatcherTimer _timer;
    private readonly Action<byte[], int, int> _submitFrame;
    private int _width;
    private int _height;
    private byte[] _frame;
    private byte[] _previousFrame;
    private bool _hasPreviousFrame;
    private bool _visible;
    private bool _disposed;
    private Control? _hovered;
    private Control? _pressed;
    private bool _dragging;
    private ScrollViewer? _scrollViewer;
    private Point _pressPoint;
    private double _offsetAtPress;
    private bool _scrollingByDrag;
    private RangeBase? _slider;
    private Point _lastPointer = new(-1, -1);

    public VrPanelHost(Control view, int width, int height, Action<byte[], int, int> submitFrame)
    {
        _submitFrame = submitFrame;
        _view = view;
        _width = width;
        _height = height;
        _frame = new byte[width * height * 4];
        _previousFrame = new byte[width * height * 4];
        view.Width = width;
        view.Height = height;
        _surface = new OffscreenPanelImpl { ClientSize = new Size(width, height) };
        _root = new EmbeddableControlRoot(_surface)
        {
            Content = view,
            // Top levels get an opaque theme background and a white fallback for windows without
            // transparency; clear both so the view's rounded corners stay transparent in the headset.
            Background = Brushes.Transparent,
            TransparencyBackgroundFallback = Brushes.Transparent
        };
        _root.Prepare();
        _bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        _timer = new DispatcherTimer(FrameInterval, DispatcherPriority.Render, (_, _) => RenderFrame());
    }

    /// <summary>Raised when the laser presses the drag handle (an element with the drag-handle class).</summary>
    public event EventHandler? DragStarted;

    /// <summary>Raised when the laser releases the drag handle.</summary>
    public event EventHandler? DragEnded;

    /// <summary>Changes the panel size; the next frame is rendered and submitted at the new size.</summary>
    public void Resize(int width, int height)
    {
        if (_disposed || (width == _width && height == _height)) return;
        _width = width;
        _height = height;
        _frame = new byte[width * height * 4];
        _previousFrame = new byte[width * height * 4];
        _hasPreviousFrame = false;
        _view.Width = width;
        _view.Height = height;
        _surface.ClientSize = new Size(width, height);
        _bitmap.Dispose();
        _bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        if (_visible) RenderFrame();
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
                if (_slider is not null)
                {
                    SetSliderFromPointer(_slider);
                    break;
                }

                if (UpdateScrollDrag()) break;
                if (!_dragging) SetHovered(FindTarget(_lastPointer));
                break;
            case SteamVrPointerKind.Down:
                _lastPointer = new Point(pointer.X, pointer.Y);
                var pressedTarget = FindTarget(_lastPointer);
                SetPressed(pressedTarget);
                if (pressedTarget is RangeBase slider)
                {
                    // Bars follow the laser while the trigger is held, like a desktop slider.
                    _slider = slider;
                    SetSliderFromPointer(slider);
                    break;
                }

                BeginScrollDrag();
                if (pressedTarget is not null && IsDragHandle(pressedTarget))
                {
                    _dragging = true;
                    DragStarted?.Invoke(this, EventArgs.Empty);
                }
                break;
            case SteamVrPointerKind.Up:
                _lastPointer = new Point(pointer.X, pointer.Y);
                var pressed = _pressed;
                if (_slider is not null)
                {
                    _slider = null;
                    SetPressed(null);
                    break;
                }

                var wasScrolling = _scrollingByDrag;
                EndScrollDrag();
                SetPressed(null);
                if (wasScrolling) break;
                if (_dragging)
                {
                    EndDrag();
                    break;
                }

                if (pressed is Button button && ReferenceEquals(button, FindTarget(_lastPointer))) Invoke(button);
                break;
            case SteamVrPointerKind.Leave:
                // The laser often leaves the menu while dragging it; the drag ends when the trigger is released.
                if (!_dragging) ClearPointerState();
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
        // Render draws over the previous frame; start from transparent so the rounded corners stay clear.
        using (_bitmap.CreateDrawingContext(true)) { }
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

    /// <summary>Remembers the list under a press, so moving the pressed laser can scroll it like a touch screen.</summary>
    private void BeginScrollDrag()
    {
        var target = HitTest(_root, _lastPointer);
        _scrollViewer = _dragging ? null : target as ScrollViewer ?? target?.FindAncestorOfType<ScrollViewer>();
        _pressPoint = _lastPointer;
        _offsetAtPress = _scrollViewer?.Offset.Y ?? 0;
        _scrollingByDrag = false;
    }

    /// <summary>Scrolls the pressed list with the pointer. Returns true while a scroll drag is active.</summary>
    private bool UpdateScrollDrag()
    {
        if (_scrollViewer is null || _pressed is null && !_scrollingByDrag) return false;
        var delta = _lastPointer.Y - _pressPoint.Y;
        if (!_scrollingByDrag)
        {
            if (Math.Abs(delta) < ScrollDragThreshold) return false;
            _scrollingByDrag = true;
            SetPressed(null); // A scroll is not a click.
        }

        var maxY = Math.Max(0, _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height);
        _scrollViewer.Offset = new Vector(_scrollViewer.Offset.X, Math.Clamp(_offsetAtPress - delta, 0, maxY));
        return true;
    }

    private void EndScrollDrag()
    {
        _scrollViewer = null;
        _scrollingByDrag = false;
    }

    /// <summary>Called when the drag ends without a button-up on the menu (trigger released elsewhere).</summary>
    public void CancelDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        SetPressed(null);
        if (_visible) RenderFrame();
    }

    private void EndDrag()
    {
        _dragging = false;
        DragEnded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The enabled button or drag handle under the point, if any.</summary>
    private Control? FindTarget(Point point)
    {
        for (var visual = HitTest(_root, point); visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is Control control && IsDragHandle(control)) return control;
            if (visual is RangeBase range && range.Classes.Contains(SliderClass))
                return range.IsEffectivelyEnabled ? range : null;
            if (visual is Button button) return button.IsEffectivelyEnabled ? button : null;
        }

        return null;
    }

    private static bool IsDragHandle(Control control) => control.Classes.Contains(DragHandleClass);

    /// <summary>Sets a bar's value from the laser's horizontal position over it.</summary>
    private void SetSliderFromPointer(RangeBase slider)
    {
        var origin = slider.TranslatePoint(new Point(0, 0), _root);
        if (origin is null || slider.Bounds.Width <= SliderEndInset * 2) return;
        var fraction = (_lastPointer.X - origin.Value.X - SliderEndInset) / (slider.Bounds.Width - SliderEndInset * 2);
        slider.Value = slider.Minimum + Math.Clamp(fraction, 0, 1) * (slider.Maximum - slider.Minimum);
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

    private void SetHovered(Control? button)
    {
        if (ReferenceEquals(_hovered, button)) return;
        _hovered?.Classes.Remove(HoverClass);
        _hovered = button;
        _hovered?.Classes.Add(HoverClass);
    }

    private void SetPressed(Control? button)
    {
        if (ReferenceEquals(_pressed, button)) return;
        _pressed?.Classes.Remove(PressedClass);
        _pressed = button;
        _pressed?.Classes.Add(PressedClass);
    }

    private void ClearPointerState()
    {
        _slider = null;
        EndScrollDrag();
        if (_dragging) EndDrag();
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
