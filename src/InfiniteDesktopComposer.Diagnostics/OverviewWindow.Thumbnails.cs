using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;
using InfiniteDesktopComposer.Infrastructure.Windows.Management;
using InfiniteDesktopComposer.Infrastructure.Windows.Overview;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class OverviewWindow
{
    // Observe only: enrollment and the lifetime nonce remain exclusively owned by the engine.
    private readonly WindowsWindowMotionPlatform previewValidator = new(new(Environment.ProcessId));

    private void UpdatePreviews()
    {
        if (!initialized || closed || !IsVisible || CurrentDraft is not { } draft) return;
        var destination = new WindowInteropHelper(this).Handle;
        if (destination == 0 || !TryClientRect(OverviewCanvas, destination, out var viewport)) return;
        foreach (var card in cards.Values)
        {
            var placement = draft.Layout.Windows.SingleOrDefault(window => window.Id == card.Id);
            PixelRect body = default;
            var canPreview = !forceFallback && placement?.State == SavedWindowState.Normal
                && sources.TryGetValue(card.Id, out var source) && source.Outcome == MotionOutcome.Applied
                && card.Frame.Visibility == Visibility.Visible && TryClientRect(card.Body, destination, out body)
                && !cards.Values.Any(other => other.Id != card.Id && other.Frame.Visibility == Visibility.Visible
                    && TryClientRect(other.Frame, destination, out var otherBounds) && Intersects(body, Inflate(otherBounds, 8)));
            if (!canPreview)
            {
                HidePreview(card);
                continue;
            }
            if (card.Thumbnail is null && !card.PreviewAttempted)
            {
                card.PreviewAttempted = true;
                var creation = WindowsDwmThumbnail.TryCreate((long)destination, sources[card.Id].Identity, previewValidator);
                card.Thumbnail = creation.Thumbnail;
                card.PreviewStatus = creation.Status.ToString();
            }
            if (card.Thumbnail is null) continue;
            // WPF clipping does not clip a DWM relationship; submit the explicitly clipped client pixels.
            if (!DwmThumbnailLayout.TryFitAndClip(body, viewport, card.Thumbnail.SourceSize, out var fitted, out var crop))
            { HidePreview(card); continue; }
            var result = card.Thumbnail.Update(fitted, crop);
            card.PreviewStatus = result.Status.ToString();
            card.PreviewVisible = result.IsAvailable;
            card.Fallback.Visibility = result.IsAvailable ? Visibility.Hidden : Visibility.Visible;
            if (!result.IsAvailable) { card.Thumbnail.Dispose(); card.Thumbnail = null; }
        }
    }

    private static void HidePreview(CardView card)
    {
        if (card.Thumbnail is not null)
        {
            var result = card.Thumbnail.Update(new(0, 0, 1, 1), visible: false);
            if (!result.IsAvailable) { card.PreviewStatus = result.Status.ToString(); card.Thumbnail.Dispose(); card.Thumbnail = null; }
        }
        card.PreviewVisible = false;
        card.Fallback.Visibility = Visibility.Visible;
    }

    private static bool TryClientRect(FrameworkElement visual, nint destination, out PixelRect bounds)
    {
        bounds = default;
        if (visual.ActualWidth <= 0 || visual.ActualHeight <= 0 || PresentationSource.FromVisual(visual) is null) return false;
        var start = visual.PointToScreen(new Point(0, 0));
        var end = visual.PointToScreen(new Point(visual.ActualWidth, visual.ActualHeight));
        if (!double.IsFinite(start.X) || !double.IsFinite(start.Y) || !double.IsFinite(end.X) || !double.IsFinite(end.Y)
            || start.X < int.MinValue || start.X > int.MaxValue || start.Y < int.MinValue || start.Y > int.MaxValue
            || end.X < int.MinValue || end.X > int.MaxValue || end.Y < int.MinValue || end.Y > int.MaxValue) return false;
        var left = new ClientPoint((int)Math.Ceiling(start.X), (int)Math.Ceiling(start.Y));
        var right = new ClientPoint((int)Math.Floor(end.X), (int)Math.Floor(end.Y));
        if (!ScreenToClient(destination, ref left) || !ScreenToClient(destination, ref right)) return false;
        bounds = new(left.X, left.Y, right.X, right.Y);
        return bounds.IsUsable;
    }
    private static PixelRect Inflate(PixelRect bounds, int extent) => new(bounds.Left - extent, bounds.Top - extent, bounds.Right + extent, bounds.Bottom + extent);
    private static bool Intersects(PixelRect first, PixelRect second) => first.Left < second.Right && first.Right > second.Left && first.Top < second.Bottom && first.Bottom > second.Top;
    [StructLayout(LayoutKind.Sequential)] private struct ClientPoint(int x, int y) { public int X = x, Y = y; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ScreenToClient(nint window, ref ClientPoint point);

    private sealed class CardView(Guid id, string label, Border frame, TextBlock header, Border body, TextBlock fallback) : IDisposable
    {
        public Guid Id { get; } = id;
        public string Label { get; } = label;
        public Border Frame { get; } = frame;
        public TextBlock Header { get; } = header;
        public Border Body { get; } = body;
        public TextBlock Fallback { get; } = fallback;
        public List<Thumb> Handles { get; } = [];
        public bool Editable { get; set; }
        public ScreenRect? PhysicalCard { get; set; }
        public WindowsDwmThumbnail? Thumbnail { get; set; }
        public bool PreviewAttempted { get; set; }
        public bool PreviewVisible { get; set; }
        public string PreviewStatus { get; set; } = "Fallback";
        public void Dispose() { Thumbnail?.Dispose(); Thumbnail = null; PreviewVisible = false; }
    }
}
