using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using InfiniteDesktopComposer.Application.Management;
using InfiniteDesktopComposer.Domain;

namespace InfiniteDesktopComposer.Diagnostics;

/// <summary>
/// Driftwm-style placeholders: one lightweight borderless window per phantom, placed at the phantom's
/// canvas coordinates. Enter activates (restore/relaunch); close button, Escape/Delete or the context
/// action dismisses without launching. Views are created on the UI thread and follow the camera.
/// </summary>
public sealed class PhantomWindowController : IDisposable
{
    private readonly PhantomRegistry registry;
    private readonly Func<CameraState> camera;
    private readonly Action<PhantomWindow> activate;
    private readonly Action<PhantomWindow> dismiss;
    private readonly Dictionary<Guid, PhantomWindowView> views = [];
    private readonly Dispatcher dispatcher;
    private readonly EventHandler onChanged;
    private bool disposed;

    public PhantomWindowController(PhantomRegistry registry, Func<CameraState> camera,
        Action<PhantomWindow> activate, Action<PhantomWindow> dismiss)
    {
        this.registry = registry ?? throw new ArgumentNullException(nameof(registry));
        this.camera = camera ?? throw new ArgumentNullException(nameof(camera));
        this.activate = activate ?? throw new ArgumentNullException(nameof(activate));
        this.dismiss = dismiss ?? throw new ArgumentNullException(nameof(dismiss));
        dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        onChanged = (_, _) => dispatcher.BeginInvoke(DispatcherPriority.Background, Sync);
        this.registry.Changed += onChanged;
    }

    /// <summary>Re-projects every live phantom window against the current camera.</summary>
    public void Reposition()
    {
        if (disposed) return;
        foreach (var view in views.Values) view.PositionTo(camera());
    }

    private void Sync()
    {
        if (disposed) return;
        var active = registry.Active;
        var live = active.Select(p => p.Id).ToHashSet();
        foreach (var (id, view) in views)
            if (!live.Contains(id)) { views.Remove(id); view.Close(); }
        foreach (var phantom in active)
            if (!views.ContainsKey(phantom.Id))
                views[phantom.Id] = new PhantomWindowView(phantom, camera(), activate, dismiss);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        registry.Changed -= onChanged;
        foreach (var view in views.Values) view.Close();
        views.Clear();
    }
}

/// <summary>A single borderless placeholder window. It never accepts mouse activation of the origin; Enter dismisses-or-activates via the engine.</summary>
internal sealed class PhantomWindowView : Window
{
    private readonly PhantomWindow phantom;
    private readonly Action<PhantomWindow> activate;
    private readonly Action<PhantomWindow> dismiss;

    internal PhantomWindowView(PhantomWindow phantom, CameraState camera,
        Action<PhantomWindow> activate, Action<PhantomWindow> dismiss)
    {
        this.phantom = phantom;
        this.activate = activate;
        this.dismiss = dismiss;
        Title = phantom.DisplayLabel;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = false;
        Focusable = true;
        Width = Math.Max(1, phantom.Bounds.Size.Width);
        Height = Math.Max(1, phantom.Bounds.Size.Height);
        Content = BuildContent();
        PreviewKeyDown += OnKeyDown;
        PositionTo(camera);
        Show();
        Activate();
    }

    private UIElement BuildContent()
    {
        var accent = phantom.Kind == PhantomKind.Minimized
            ? new SolidColorBrush(Color.FromRgb(0x3A, 0x4A, 0x7A))
            : new SolidColorBrush(Color.FromRgb(0x6A, 0x3A, 0x3A));
        var border = new Border
        {
            Background = accent,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xA6, 0xAD, 0xFF)),
            BorderThickness = new Thickness(1),
            Focusable = true,
            Child = BuildGrid()
        };
        border.MouseRightButtonDown += (_, e) => { ShowContext(); e.Handled = true; };
        return border;
    }

    private UIElement BuildGrid()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var text = new TextBlock
        {
            Text = phantom.DisplayLabel,
            Foreground = Brushes.White,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(6)
        };
        Grid.SetRow(text, 0);
        grid.Children.Add(text);
        var sub = new TextBlock
        {
            Text = phantom.Kind == PhantomKind.Minimized ? "свёрнуто · Enter — вернуть" : "закрыто · Enter — запустить",
            Foreground = new SolidColorBrush(Color.FromRgb(0x91, 0x97, 0xAB)),
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4)
        };
        Grid.SetRow(sub, 1);
        grid.Children.Add(sub);
        var close = new Button
        {
            Content = "✕",
            Width = 18,
            Height = 18,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 1, 0),
            Padding = new Thickness(0),
            FontSize = 10
        };
        close.Click += (_, _) => dismiss(phantom);
        grid.Children.Add(close);
        return grid;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                activate(phantom);
                e.Handled = true;
                break;
            case Key.Escape:
            case Key.Delete:
                dismiss(phantom);
                e.Handled = true;
                break;
        }
    }

    private void ShowContext()
    {
        var menu = new ContextMenu();
        var restore = new MenuItem { Header = phantom.Kind == PhantomKind.Minimized ? "Восстановить" : "Запустить" };
        restore.Click += (_, _) => activate(phantom);
        var remove = new MenuItem { Header = "Убрать" };
        remove.Click += (_, _) => dismiss(phantom);
        menu.Items.Add(restore);
        menu.Items.Add(remove);
        menu.IsOpen = true;
    }

    internal void PositionTo(CameraState camera)
    {
        var position = phantom.Bounds.Position;
        Left = position.X - camera.Position.X;
        Top = position.Y - camera.Position.Y;
    }
}