using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Overview;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class OverviewWindow : Window
{
    private readonly ComposerController controller;
    private readonly ComposerStateStore store;
    private readonly WindowManagementEngine management;
    private readonly Guid draftId;
    private readonly Dictionary<Guid, OverviewWindowSource> sources;
    private readonly Dictionary<Guid, CardView> cards = [];
    private readonly bool redactTitles, forceFallback;
    private readonly DispatcherTimer previewTimer;
    private CameraState view = new(new(0, 0), 1);
    private Guid? selectedId;
    private bool initialized, closed, applying, closeWithoutCancel;
    private Interaction? interaction;

    internal OverviewWindow(ComposerController controller, ComposerStateStore store, WindowManagementEngine management,
        OverviewOpenResult opened, bool redactTitles = false, bool forceFallback = false, DesktopTopology? topology = null,
        DesktopOverviewOptions? desktop = null)
    {
        if (!opened.Applied || opened.DraftId is null) throw new ArgumentException("An admitted draft is required.", nameof(opened));
        this.controller = controller; this.store = store; this.management = management;
        draftId = opened.DraftId.Value;
        sources = opened.Sources.ToDictionary(source => source.WindowId);
        this.redactTitles = redactTitles; this.forceFallback = forceFallback; this.topology = topology;
        this.desktop = desktop;
        desktopNavigation = desktop is null ? null : new(desktop.Bounds, desktop.SourceCamera);
        InitializeComponent();
        if (desktop is not null) ConfigureDesktopSurface();
        store.Changed += OnSnapshotChanged;
        previewTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background,
            (_, _) => UpdatePreviews(), Dispatcher);
        previewTimer.Stop();
    }

    public event EventHandler<IReadOnlyList<MotionResult>>? AppliedResults;
    internal Guid DraftId => draftId;
    internal int VisibleHandleCount => cards.Values.Sum(card => card.Handles.Count(handle => handle.Visibility == Visibility.Visible));
    internal int CardCount => cards.Count;
    internal int LiveThumbnailCount => cards.Values.Count(card => card.Thumbnail is not null && card.PreviewVisible);
    internal int FallbackCardCount => cards.Values.Count(card => !card.PreviewVisible);
    internal double OverviewZoom => view.Zoom;

    private void OnOverviewLoaded(object sender, RoutedEventArgs e)
    {
        if (CurrentDraft is null) { closeWithoutCancel = true; Close(); return; }
        if (desktopCloseQueued) { CancelOverview(); return; }
        initialized = true;
        if (IsDesktopNavigation)
        {
            try { LoadDesktopSurface(); }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                // Loaded runs on the Dispatcher after Show's synchronous boundary.
                // A lost native surface/topology cancels only this temporary view.
                CancelOverview();
                return;
            }
        }
        else FitView();
        if (closed) return;
        previewTimer.Start();
        Focus();
    }

    private OverviewDraft? CurrentDraft => controller.Snapshot is { Mode: ComposerMode.Overview, Draft: { } draft } && draft.Id == draftId ? draft : null;

    private void OnSnapshotChanged(object? sender, ComposerSnapshot snapshot)
    {
        if (closed) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            if (closed) return;
            if (CurrentDraft is null) { closeWithoutCancel = true; Close(); }
            else RenderCards();
        }));
    }

    internal void SelectCard(Guid id)
    {
        if (CurrentDraft?.Layout.Windows.Any(window => window.Id == id) != true) return;
        selectedId = id;
        RenderCards();
    }

    internal bool EditCard(Guid id, double dx, double dy, OverviewResizeEdges edges, bool snap)
    {
        var initial = CurrentDraft?.Layout.Windows.SingleOrDefault(window => window.Id == id)?.Bounds;
        return !IsDesktopNavigation && initial is not null && EditCardFrom(initial, id, dx, dy, edges, snap);
    }

    private bool EditCardFrom(VirtualRect initial, Guid id, double dx, double dy, OverviewResizeEdges edges, bool snap)
    {
        if (IsDesktopNavigation || applying || CurrentDraft is null || !OverviewGeometry.TryEdit(initial, dx, dy, edges, snap, out var target)) return false;
        var result = controller.Dispatch(new EditOverviewBounds(draftId, id, target!));
        if (!result.Applied) OverviewStatusText.Text = result.RejectionReason ?? "Изменение недоступно.";
        else
        {
            OverviewStatusText.Text = HasDraftChanges ? "Черновик изменён · изменения появятся после применения." : "Черновик · изменений нет";
            RenderCards();
        }
        return result.Applied;
    }

    internal void FitView()
    {
        if (IsDesktopNavigation || !initialized || CurrentDraft is not { } draft || !TryViewport(out var viewport)) return;
        if (OverviewEditorGeometry.TryFit(OverviewEditorGeometry.Scene(draft.Layout.Windows, draft.Source.Camera.Fallback, topology), viewport!, draft.Source.Camera.Fallback, out var fit)) view = fit!;
        RenderCards();
    }

    private bool TryViewport(out ScreenSize? size)
    {
        var dpi = VisualTreeHelper.GetDpi(OverviewCanvas);
        var width = OverviewCanvas.ActualWidth * dpi.DpiScaleX;
        var height = OverviewCanvas.ActualHeight * dpi.DpiScaleY;
        size = width > 0 && height > 0 && double.IsFinite(width) && double.IsFinite(height) ? new(width, height) : null;
        return size is not null;
    }

    private ScreenPoint PhysicalPointer(Point point)
    {
        var dpi = VisualTreeHelper.GetDpi(OverviewCanvas);
        return new(point.X * dpi.DpiScaleX, point.Y * dpi.DpiScaleY);
    }

    private void RenderCards()
    {
        if (!initialized || closed || CurrentDraft is not { } draft) return;
        WorkspaceText.Text = draft.Layout.Workspace.Name;
        ZoomText.Text = $"{view.Zoom * 100:0.#}%";
        if (IsDesktopNavigation) DesktopZoomText.Text = $"{view.Zoom * 100:0.#}% · Колесо — масштаб · СКМ — перемещение · Esc — отмена";
        RenderWorldGrid();
        RenderMonitorFrames(draft);
        var chosen = draft.Layout.Windows.SingleOrDefault(window => window.Id == selectedId);
        SelectionText.Text = chosen is null ? $"Окон: {draft.Layout.Windows.Count} · Выберите карточку"
            : $"Окон: {draft.Layout.Windows.Count} · Выбрано: {chosen.Id.ToString()[..8]} · {chosen.Bounds.Size.Width:0.#} × {chosen.Bounds.Size.Height:0.#}";
        foreach (var stale in cards.Keys.Where(id => draft.Layout.Windows.All(window => window.Id != id)).ToArray())
        { cards[stale].Dispose(); OverviewCanvas.Children.Remove(cards[stale].Frame); cards.Remove(stale); }
        var dpi = VisualTreeHelper.GetDpi(OverviewCanvas);
        foreach (var placement in draft.Layout.Windows)
        {
            if (!cards.TryGetValue(placement.Id, out var card))
            {
                card = CreateCard(placement);
                cards.Add(placement.Id, card);
                OverviewCanvas.Children.Add(card.Frame);
            }
            ScreenRect? projected = null;
            var displayable = IsDesktopNavigation
                ? DesktopOverviewGeometry.TryProject(placement, desktop!.Bounds, view, out projected)
                : OverviewGeometry.TryDisplayBounds(placement, draft.Source.Camera.Fallback, out var world)
                    && CoordinateTransform.TryWorldRectToScreen(world!, view, new(0, 0), out projected);
            if (!displayable || projected is null)
            { card.Frame.Visibility = Visibility.Collapsed; continue; }
            card.Frame.Visibility = Visibility.Visible;
            var left = projected.Left / dpi.DpiScaleX; var top = projected.Top / dpi.DpiScaleY;
            var width = projected.Size.Width / dpi.DpiScaleX; var height = projected.Size.Height / dpi.DpiScaleY;
            Canvas.SetLeft(card.Frame, left); Canvas.SetTop(card.Frame, top);
            card.Frame.Width = width; card.Frame.Height = height;
            card.PhysicalCard = projected;
            card.Editable = !IsDesktopNavigation && placement.PinState is null && placement.State == SavedWindowState.Normal
                && sources.TryGetValue(placement.Id, out var source) && source.Outcome == MotionOutcome.Applied;
            var selected = selectedId == placement.Id;
            card.Frame.BorderBrush = Brush(selected ? "#A6ADFF" : "#39415B");
            card.Frame.BorderThickness = new Thickness(selected ? 2 : 1);
            Panel.SetZIndex(card.Frame, IsDesktopNavigation && placement.PinState is not null ? 3 : selected ? 2 : 1);
            card.Header.Text = $"{(placement.PinState is not null ? "● Закреплено · " : "")}{card.Label}";
            card.Frame.ToolTip = $"{card.Label} · ({placement.Bounds.Position.X:0.#}, {placement.Bounds.Position.Y:0.#}) · {placement.State}";
            card.Fallback.Text = placement.PinState is not null ? "Закреплено\nТолько просмотр"
                : placement.State != SavedWindowState.Normal ? $"{(placement.State == SavedWindowState.Minimized ? "Свёрнуто" : "Развёрнуто")}\nТолько просмотр"
                : IsDesktopNavigation ? "Резервная карточка\nДвойной щелчок — перейти"
                : !card.Editable ? "Окно недоступно\nРезервная карточка" : "Резервная карточка\nПеретащите для изменения";
            foreach (var handle in card.Handles) handle.Visibility = selected && card.Editable && !applying ? Visibility.Visible : Visibility.Collapsed;
            PositionHandles(card, width, height);
        }
        ApplyOverviewButton.IsEnabled = !IsDesktopNavigation && !applying && HasDraftChanges;
        if (!IsDesktopNavigation) RenderEditor(draft);
        UpdateLayout();
        UpdatePreviews();
    }

    private CardView CreateCard(WindowPlacement placement)
    {
        var label = redactTitles ? $"Тестовое окно {cards.Count + 1}" : Path.GetFileNameWithoutExtension(placement.MatchRule.ExecutablePath) ?? $"Окно {placement.Id.ToString()[..8]}";
        var frame = new Border { Background = Brush("#1B1F2D"), CornerRadius = new CornerRadius(4), ClipToBounds = false };
        var panel = new Grid();
        var content = new Grid { ClipToBounds = true };
        content.RowDefinitions.Add(new() { Height = new GridLength(27) });
        content.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var header = new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 4, 7, 3), TextTrimming = TextTrimming.CharacterEllipsis };
        var body = new Border { Background = Brush("#11131B"), ClipToBounds = true, Margin = new Thickness(3, 0, 3, 3) };
        var fallback = new TextBlock { FontSize = 11, Foreground = Brush("#ACB4CD"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8) };
        body.Child = fallback; Grid.SetRow(body, 1); content.Children.Add(header); content.Children.Add(body); panel.Children.Add(content);
        var handles = new Canvas { IsHitTestVisible = true, ClipToBounds = false };
        panel.Children.Add(handles); frame.Child = panel;
        var card = new CardView(placement.Id, label, frame, header, body, fallback);
        foreach (var edges in ResizeDirections)
        {
            var thumb = new Thumb { Width = 10, Height = 10, Background = Brush("#A6ADFF"), BorderBrush = Brush("#A6ADFF"), BorderThickness = new Thickness(1),
                Cursor = ResizeCursor(edges), Visibility = Visibility.Collapsed, Tag = edges };
            thumb.DragStarted += (_, _) => BeginCardInteraction(card, edges);
            thumb.DragDelta += (_, _) => UpdateInteraction(Mouse.GetPosition(OverviewCanvas));
            thumb.DragCompleted += (_, _) => interaction = null;
            handles.Children.Add(thumb); card.Handles.Add(thumb);
        }
        frame.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is Thumb) return;
            if (IsDesktopNavigation)
            {
                if (e.ClickCount == 2) NavigateDesktopCard(card.Id);
                e.Handled = true;
                return;
            }
            SelectCard(card.Id);
            if (card.Editable && !applying) { BeginCardInteraction(card, OverviewResizeEdges.None); OverviewCanvas.CaptureMouse(); }
            e.Handled = true;
        };
        return card;
    }

    private static readonly OverviewResizeEdges[] ResizeDirections = [OverviewResizeEdges.Left | OverviewResizeEdges.Top, OverviewResizeEdges.Top,
        OverviewResizeEdges.Right | OverviewResizeEdges.Top, OverviewResizeEdges.Right, OverviewResizeEdges.Right | OverviewResizeEdges.Bottom,
        OverviewResizeEdges.Bottom, OverviewResizeEdges.Left | OverviewResizeEdges.Bottom, OverviewResizeEdges.Left];
    private static Cursor ResizeCursor(OverviewResizeEdges edges) => edges switch
    {
        OverviewResizeEdges.Left or OverviewResizeEdges.Right => Cursors.SizeWE,
        OverviewResizeEdges.Top or OverviewResizeEdges.Bottom => Cursors.SizeNS,
        (OverviewResizeEdges.Left | OverviewResizeEdges.Top) or (OverviewResizeEdges.Right | OverviewResizeEdges.Bottom) => Cursors.SizeNWSE,
        _ => Cursors.SizeNESW
    };
    private static SolidColorBrush Brush(string value) => (SolidColorBrush)new BrushConverter().ConvertFromString(value)!;
    private void RenderWorldGrid()
    {
        var dpi = VisualTreeHelper.GetDpi(OverviewCanvas);
        var worldStep = OverviewGeometry.GridSize;
        // Hide dense minor lines at distant zoom; every visible line still belongs to the world grid.
        while (worldStep * view.Zoom < 8 && double.IsFinite(worldStep)) worldStep *= 5;
        var stepX = worldStep * view.Zoom / dpi.DpiScaleX;
        var stepY = worldStep * view.Zoom / dpi.DpiScaleY;
        if (!double.IsFinite(stepX) || !double.IsFinite(stepY) || stepX <= 0 || stepY <= 0)
        { OverviewCanvas.Background = Brush("#11131B"); return; }
        var x = -(view.Position.X % worldStep) * view.Zoom / dpi.DpiScaleX;
        var y = -(view.Position.Y % worldStep) * view.Zoom / dpi.DpiScaleY;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return;
        OverviewCanvas.Background = new DrawingBrush(new GeometryDrawing(Brush("#11131B"), new Pen(Brush("#252B3C"), 0.6),
            new RectangleGeometry(new Rect(0, 0, stepX, stepY))))
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(x, y, stepX, stepY),
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, stepX, stepY), Stretch = Stretch.Fill
        };
    }
    private static void PositionHandles(CardView card, double width, double height)
    {
        for (var index = 0; index < card.Handles.Count; index++)
        {
            var edges = ResizeDirections[index];
            Canvas.SetLeft(card.Handles[index], edges.HasFlag(OverviewResizeEdges.Left) ? -5 : edges.HasFlag(OverviewResizeEdges.Right) ? width - 7 : width / 2 - 5);
            Canvas.SetTop(card.Handles[index], edges.HasFlag(OverviewResizeEdges.Top) ? -5 : edges.HasFlag(OverviewResizeEdges.Bottom) ? height - 7 : height / 2 - 5);
        }
    }

    private void BeginCardInteraction(CardView card, OverviewResizeEdges edges)
    {
        if (IsDesktopNavigation || applying || !card.Editable || CurrentDraft?.Layout.Windows.SingleOrDefault(window => window.Id == card.Id) is not { } placement) return;
        selectedId = card.Id;
        interaction = new(card.Id, placement.Bounds, PhysicalPointer(Mouse.GetPosition(OverviewCanvas)), edges, view);
    }
    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsDesktopNavigation || applying || e.OriginalSource != OverviewCanvas) return;
        selectedId = null;
        interaction = new(null, null, PhysicalPointer(e.GetPosition(OverviewCanvas)), OverviewResizeEdges.None, view);
        OverviewCanvas.CaptureMouse(); RenderCards(); e.Handled = true;
    }
    private void OnCanvasMouseMove(object sender, MouseEventArgs e) { if (!IsDesktopNavigation && e.LeftButton == MouseButtonState.Pressed) UpdateInteraction(e.GetPosition(OverviewCanvas)); }
    private void UpdateInteraction(Point point)
    {
        if (interaction is not { } current || applying) return;
        var pointer = PhysicalPointer(point);
        var dx = (pointer.X - current.Pointer.X) / current.View.Zoom;
        var dy = (pointer.Y - current.Pointer.Y) / current.View.Zoom;
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) return;
        if (current.Id is { } id) EditCardFrom(current.Bounds!, id, dx, dy, current.Edges, SnapCheckBox.IsChecked == true);
        else
        {
            var x = current.View.Position.X - dx; var y = current.View.Position.Y - dy;
            if (!double.IsFinite(x) || !double.IsFinite(y)) return;
            view = new(new(x, y), current.View.Zoom); RenderCards();
        }
    }
    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e) { if (IsDesktopNavigation) return; UpdateInteraction(e.GetPosition(OverviewCanvas)); interaction = null; OverviewCanvas.ReleaseMouseCapture(); }
    private void OnCanvasLostCapture(object sender, MouseEventArgs e) => interaction = null;
    private void OnCanvasMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (IsDesktopNavigation)
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            var physical = OverviewCanvas.PointToScreen(e.GetPosition(OverviewCanvas));
            ApplyDesktopWheel(new(physical.X, physical.Y), e.Delta);
        }
        else if (interaction is null) ZoomAt(e.GetPosition(OverviewCanvas), e.Delta > 0 ? 1.2 : 1 / 1.2);
        e.Handled = true;
    }
    private void ZoomAt(Point point, double factor)
    {
        if (IsDesktopNavigation || applying || interaction is not null) return;
        var pointer = PhysicalPointer(point); var zoom = Math.Clamp(view.Zoom * factor, 0.02, 2);
        if (!CoordinateTransform.TryScreenToWorld(pointer, view, new(0, 0), out var anchor)) return;
        var x = anchor!.X - pointer.X / zoom; var y = anchor.Y - pointer.Y / zoom;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return;
        view = new(new(x, y), zoom); RenderCards();
    }
    private void OnZoomOutClick(object sender, RoutedEventArgs e) => ZoomAt(new(OverviewCanvas.ActualWidth / 2, OverviewCanvas.ActualHeight / 2), 1 / 1.2);
    private void OnZoomInClick(object sender, RoutedEventArgs e) => ZoomAt(new(OverviewCanvas.ActualWidth / 2, OverviewCanvas.ActualHeight / 2), 1.2);
    private void OnFitClick(object sender, RoutedEventArgs e) => FitView();
    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs e) { if (initialized) RenderCards(); }

    internal async Task<IReadOnlyList<MotionResult>> ApplyAsync()
    {
        if (IsDesktopNavigation || applying || CurrentDraft is null) return [];
        applying = true; interaction = null; OverviewCanvas.ReleaseMouseCapture(); RenderCards();
        try
        {
            var results = await management.ApplyOverviewAsync(draftId);
            AppliedResults?.Invoke(this, results);
            return results;
        }
        catch (Exception exception)
        { if (!closed) OverviewStatusText.Text = $"Применение не завершено: {exception.Message}"; throw; }
        finally { applying = false; if (!closed && CurrentDraft is not null) RenderCards(); }
    }
    private async void OnApplyOverviewClick(object sender, RoutedEventArgs e)
    { try { await ApplyAsync(); } catch (Exception) { /* The error remains visible; a failed apply never looks successful. */ } }
    internal void CancelOverview()
    {
        desktopNavigation?.Cancel();
        if (CurrentDraft is not null) controller.Dispatch(new CancelInput(InputCancelReason.Escape));
        closeWithoutCancel = true; Close();
    }
    private void OnCancelOverviewClick(object sender, RoutedEventArgs e) => CancelOverview();
    private void OnOverviewKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) { e.Handled = true; CancelOverview(); } }
    private void OnOverviewClosing(object? sender, CancelEventArgs e)
    {
        if (!closeWithoutCancel && CurrentDraft is not null) controller.Dispatch(new CancelInput(InputCancelReason.User));
    }
    private void OnOverviewClosed(object? sender, EventArgs e)
    {
        if (closed) return;
        closed = true; previewTimer.Stop(); store.Changed -= OnSnapshotChanged;
        ReleaseDesktopSurface();
        foreach (var card in cards.Values) card.Dispose();
    }

    private sealed record Interaction(Guid? Id, VirtualRect? Bounds, ScreenPoint Pointer, OverviewResizeEdges Edges, CameraState View);
}
