using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using InfiniteDesktopComposer.Application.Control;
using InfiniteDesktopComposer.Application.Coordinates;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Application.Overview;
using InfiniteDesktopComposer.Domain;
using InfiniteDesktopComposer.Domain.Coordinates;

namespace InfiniteDesktopComposer.Diagnostics;

internal sealed record WindowPinRequest(Guid WindowId, bool Pinned);

public partial class OverviewWindow
{
    private readonly DesktopTopology? topology;
    private readonly List<FrameworkElement> monitorFrames = [];
    private bool renderingEditor, miniMapDragging;
    private Guid? inspectorId;
    private CameraState? miniMapView;

    public event EventHandler? ManageWindowsRequested;
    public event EventHandler? SettingsRequested;
    internal event EventHandler<WindowPinRequest>? PinChangeRequested;
    internal event EventHandler<Guid>? NavigateWindowRequested;
    internal bool HasDraftChanges => CurrentDraft is { } draft && OverviewEditorGeometry.HasChanges(draft);

    private bool CanEdit(WindowPlacement? window) => !IsDesktopNavigation && OverviewEditorGeometry.AllowsEditing(window,
        window is not null && sources.TryGetValue(window.Id, out var source) && source.Outcome == MotionOutcome.Applied, applying);

    private static string WindowStateText(WindowPlacement window) => window.PinState is not null ? "Закреплено · только просмотр"
        : window.State == SavedWindowState.Minimized ? "Свёрнуто · только просмотр"
        : window.State == SavedWindowState.Maximized ? "Развёрнуто · только просмотр" : "Обычное окно";

    private void RenderEditor(OverviewDraft draft)
    {
        renderingEditor = true;
        try
        {
            var filter = SearchText.Text.Trim();
            var rows = draft.Layout.Windows.Select(window => new EditorWindowRow(window.Id,
                cards.TryGetValue(window.Id, out var card) ? card.Label : window.MatchRule.ProcessName, WindowStateText(window)))
                .Where(row => filter.Length == 0 || row.Label.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                    || row.State.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToArray();
            WindowList.ItemsSource = rows;
            WindowList.SelectedItem = rows.FirstOrDefault(row => row.Id == selectedId);
            var chosen = draft.Layout.Windows.SingleOrDefault(window => window.Id == selectedId);
            var editable = CanEdit(chosen);
            BoundsFields.IsEnabled = EditBoundsButton.IsEnabled = editable;
            SelectedNameText.Text = chosen is null ? "Выберите окно" : cards[chosen.Id].Label;
            SelectedStateText.Text = chosen is null ? "Выберите карточку или окно в списке."
                : WindowStateText(chosen) + (chosen.State == SavedWindowState.Normal && chosen.PinState is null && !editable ? " · недоступно" : "");
            var selectionChanged = inspectorId != chosen?.Id;
            if (selectionChanged || !BoundsFields.IsKeyboardFocusWithin)
            {
                BoundsXText.Text = Number(chosen?.Bounds.Position.X);
                BoundsYText.Text = Number(chosen?.Bounds.Position.Y);
                BoundsWidthText.Text = Number(chosen?.Bounds.Size.Width);
                BoundsHeightText.Text = Number(chosen?.Bounds.Size.Height);
            }
            if (selectionChanged) BoundsErrorText.Text = "";
            inspectorId = chosen?.Id;
            var dirty = HasDraftChanges;
            ManageWindowsButton.IsEnabled = !applying && !dirty;
            ManageWindowsButton.ToolTip = dirty ? "Сначала примените или отмените изменения раскладки." : "Выбрать новые окна для пространства";
            PinWindowButton.Content = chosen?.PinState is not null ? "Открепить окно" : "Закрепить окно";
            PinWindowButton.IsEnabled = !applying && !dirty && chosen is { State: SavedWindowState.Normal }
                && sources.TryGetValue(chosen.Id, out var source) && source.Outcome == MotionOutcome.Applied;
            NavigateWindowButton.IsEnabled = PinWindowButton.IsEnabled;
            NavigateWindowButton.ToolTip = dirty ? "Сначала примените или отмените изменения раскладки." : "Закрыть редактор и перейти к выбранному окну";
            DraftActionHintText.Text = dirty ? "Добавление, переход и закрепление доступны после применения или отмены черновика."
                : "Закрепление меняется отдельно от черновика.";
        }
        finally { renderingEditor = false; }
        RenderMiniMap(draft);
    }

    private static string Number(double? value) => value?.ToString("0.########", CultureInfo.CurrentCulture) ?? "";
    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    { if (initialized && CurrentDraft is { } draft) RenderEditor(draft); }
    private void OnWindowListSelectionChanged(object sender, SelectionChangedEventArgs e)
    { if (!renderingEditor && WindowList.SelectedItem is EditorWindowRow row) SelectCard(row.Id); }
    private void OnEditBoundsClick(object sender, RoutedEventArgs e) => CommitBounds();
    private void OnBoundsKeyDown(object sender, KeyEventArgs e)
    { if (e.Key == Key.Enter) { e.Handled = true; CommitBounds(); } }
    private void CommitBounds()
    {
        if (CurrentDraft?.Layout.Windows.SingleOrDefault(window => window.Id == selectedId) is not { } chosen || !CanEdit(chosen)) return;
        var fields = new[] { BoundsXText.Text, BoundsYText.Text, BoundsWidthText.Text, BoundsHeightText.Text };
        var numbers = new double[4];
        for (var i = 0; i < fields.Length; i++)
            if (!double.TryParse(fields[i], NumberStyles.Float, CultureInfo.CurrentCulture, out numbers[i]))
            { BoundsErrorText.Text = "Введите числовые X, Y, ширину и высоту."; return; }
        if (!OverviewEditorGeometry.TryBounds(numbers[0], numbers[1], numbers[2], numbers[3], out var bounds))
        { BoundsErrorText.Text = "Координаты должны быть конечными; минимум 64 × 48 px."; return; }
        var result = controller.Dispatch(new EditOverviewBounds(draftId, chosen.Id, bounds!));
        BoundsErrorText.Text = result.Applied ? "" : result.RejectionReason ?? "Изменение недоступно.";
        if (result.Applied) { OverviewStatusText.Text = "Координаты изменены в черновике. Нажмите «Применить»."; RenderCards(); }
    }
    private void OnManageWindowsClick(object sender, RoutedEventArgs e)
    { if (!applying && !HasDraftChanges && CurrentDraft is not null) ManageWindowsRequested?.Invoke(this, EventArgs.Empty); }
    private void OnSettingsClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);
    private void OnPinWindowClick(object sender, RoutedEventArgs e)
    {
        if (applying || HasDraftChanges || CurrentDraft?.Layout.Windows.SingleOrDefault(window => window.Id == selectedId) is not { State: SavedWindowState.Normal } window
            || !sources.TryGetValue(window.Id, out var source) || source.Outcome != MotionOutcome.Applied) return;
        PinChangeRequested?.Invoke(this, new(window.Id, window.PinState is null));
    }
    private void OnNavigateWindowClick(object sender, RoutedEventArgs e)
    {
        if (applying || HasDraftChanges || CurrentDraft?.Layout.Windows.SingleOrDefault(window => window.Id == selectedId) is not { State: SavedWindowState.Normal } window
            || !sources.TryGetValue(window.Id, out var source) || source.Outcome != MotionOutcome.Applied) return;
        NavigateWindowRequested?.Invoke(this, window.Id);
    }

    private void RenderMonitorFrames(OverviewDraft draft)
    {
        foreach (var frame in monitorFrames) OverviewCanvas.Children.Remove(frame);
        monitorFrames.Clear();
        if (topology?.TryGetVisibleWorldRegions(draft.Source.Camera.Fallback, out var regions) != true) return;
        var dpi = VisualTreeHelper.GetDpi(OverviewCanvas);
        for (var i = 0; i < regions!.Count; i++)
        {
            if (!CoordinateTransform.TryWorldRectToScreen(regions[i], view, new(0, 0), out var projected)) continue;
            var label = new TextBlock { Text = $"Монитор {i + 1}" + (topology.Monitors[i].IsPrimary ? " · основной" : ""),
                Foreground = Brush("#ACB4CD"), FontSize = 11, Margin = new Thickness(5), VerticalAlignment = VerticalAlignment.Bottom };
            var frame = new Border { BorderBrush = Brush("#505979"), BorderThickness = new Thickness(1), Background = Brush("#181C29"), Child = label,
                Width = projected!.Size.Width / dpi.DpiScaleX, Height = projected.Size.Height / dpi.DpiScaleY, IsHitTestVisible = false };
            Canvas.SetLeft(frame, projected.Left / dpi.DpiScaleX); Canvas.SetTop(frame, projected.Top / dpi.DpiScaleY); Panel.SetZIndex(frame, -10);
            monitorFrames.Add(frame); OverviewCanvas.Children.Add(frame);
        }
    }

    private void RenderMiniMap(OverviewDraft draft)
    {
        if (MiniMapCanvas.ActualWidth <= 0 || MiniMapCanvas.ActualHeight <= 0 || !TryViewport(out var viewport)) return;
        MiniMapCanvas.Children.Clear();
        var scene = OverviewEditorGeometry.Scene(draft.Layout.Windows, draft.Source.Camera.Fallback, topology).ToList();
        var current = new VirtualRect(view.Position, new(viewport!.Width / view.Zoom, viewport.Height / view.Zoom));
        scene.Add(current);
        if (!miniMapDragging)
        {
            if (!OverviewEditorGeometry.TryFit(scene, new(MiniMapCanvas.ActualWidth, MiniMapCanvas.ActualHeight), draft.Source.Camera.Fallback, out var fitted)) return;
            miniMapView = fitted;
        }
        if (miniMapView is null) return;
        if (topology?.TryGetVisibleWorldRegions(draft.Source.Camera.Fallback, out var monitors) == true)
            foreach (var monitor in monitors!) AddMiniRect(monitor, "#242A3B", "#505979", false);
        foreach (var window in draft.Layout.Windows)
            if (OverviewGeometry.TryDisplayBounds(window, draft.Source.Camera.Fallback, out var bounds))
                AddMiniRect(bounds!, window.Id == selectedId ? "#A6ADFF" : "#536080", "#7884A4", false);
        AddMiniRect(current, null, "#E8EBF7", true);
    }
    private void AddMiniRect(VirtualRect world, string? fill, string stroke, bool dashed)
    {
        if (miniMapView is null || !CoordinateTransform.TryWorldRectToScreen(world, miniMapView, new(0, 0), out var rect)) return;
        var shape = new Rectangle { Width = rect!.Size.Width, Height = rect.Size.Height, Fill = fill is null ? null : Brush(fill), Stroke = Brush(stroke), StrokeThickness = 1, IsHitTestVisible = false };
        if (dashed) shape.StrokeDashArray = new([3, 2]);
        Canvas.SetLeft(shape, rect.Left); Canvas.SetTop(shape, rect.Top); MiniMapCanvas.Children.Add(shape);
    }
    private void NavigateMiniMap(Point point)
    {
        if (applying || miniMapView is null || !TryViewport(out var viewport)
            || !CoordinateTransform.TryScreenToWorld(new(point.X, point.Y), miniMapView, new(0, 0), out var center)) return;
        var centered = OverviewEditorGeometry.CenterView(center!, viewport!, view);
        if (centered is null) return;
        view = centered; RenderCards();
    }
    private void OnMiniMapMouseDown(object sender, MouseButtonEventArgs e)
    { if (applying) return; miniMapDragging = true; MiniMapCanvas.CaptureMouse(); NavigateMiniMap(e.GetPosition(MiniMapCanvas)); e.Handled = true; }
    private void OnMiniMapMouseMove(object sender, MouseEventArgs e)
    { if (miniMapDragging && e.LeftButton == MouseButtonState.Pressed) NavigateMiniMap(e.GetPosition(MiniMapCanvas)); }
    private void OnMiniMapMouseUp(object sender, MouseButtonEventArgs e)
    { miniMapDragging = false; MiniMapCanvas.ReleaseMouseCapture(); if (CurrentDraft is { } draft) RenderMiniMap(draft); }
    private void OnMiniMapLostCapture(object sender, MouseEventArgs e) => miniMapDragging = false;
    private void OnMiniMapSizeChanged(object sender, SizeChangedEventArgs e)
    { if (initialized && CurrentDraft is { } draft) RenderMiniMap(draft); }
    private sealed record EditorWindowRow(Guid Id, string Label, string State);
}
