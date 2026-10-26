using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InfiniteDesktopComposer.Application.Diagnostics;
using InfiniteDesktopComposer.Application.Management;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class WindowPickerWindow : Window
{
    private readonly IWindowCatalog catalog;
    private readonly DiagnosticOptions options;
    private readonly bool redactTitles;
    private readonly CancellationTokenSource lifetime = new();
    private PickerRow[] rows = [];
    private bool busy, closed;
    internal IReadOnlyList<WindowSelection> Selections { get; private set; } = Array.Empty<WindowSelection>();

    internal WindowPickerWindow(IWindowCatalog catalog, DiagnosticOptions options, bool redactTitles = false)
    {
        this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        this.options = options ?? throw new ArgumentNullException(nameof(options));
        this.redactTitles = redactTitles;
        InitializeComponent();
    }

    private async void OnPickerLoaded(object sender, RoutedEventArgs e)
    {
        PickerSearchText.Focus();
        await RefreshPickerAsync();
    }
    private async void OnRefreshPickerClick(object sender, RoutedEventArgs e) => await RefreshPickerAsync();

    private async Task<bool> RefreshPickerAsync()
    {
        if (busy || closed) return false;
        busy = true; SetPickerControls(); PickerStatusText.Text = "Чтение окон…";
        var token = lifetime.Token;
        try
        {
            var result = await Task.Run(() => catalog.Scan(options, token), token);
            if (closed || token.IsCancellationRequested) return false;
            // Capture explicit current checks after the asynchronous scan, never a remembered row index.
            var checkedIdentities = rows.Where(row => row.IsChecked && row.IsEligible).Select(row => row.Identity).ToHashSet();
            rows = result.Windows.OrderByDescending(window => window.Decision.IsCandidate)
                .ThenBy(window => window.Facts.ProcessName, StringComparer.OrdinalIgnoreCase)
                .Select(window => new PickerRow(window, redactTitles, SetPickerControls))
                .ToArray();
            foreach (var row in rows)
                if (row.IsEligible && checkedIdentities.Contains(row.Identity)) row.IsChecked = true;
            RenderPickerRows();
            PickerStatusText.Text = result.Failures.Count == 0 ? "Отметьте окна флажками. Выбор строки сам по себе окно не добавляет."
                : $"Часть запросов недоступна: {result.Failures.Count}. Доступность каждого окна показана отдельно.";
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception error)
        {
            if (!closed) { rows = []; RenderPickerRows(); PickerStatusText.Text = $"Не удалось прочитать окна: {error.Message}"; }
            return false;
        }
        finally { busy = false; if (!closed) SetPickerControls(); }
    }

    private void RenderPickerRows()
    {
        var search = PickerSearchText.Text.Trim();
        PickerWindowsList.ItemsSource = rows.Where(row => search.Length == 0
            || row.ProcessName.Contains(search, StringComparison.CurrentCultureIgnoreCase)
            || row.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        SetPickerControls();
    }
    private void SetPickerControls()
    {
        if (AcceptPickerButton is null || closed) return;
        var count = rows.Count(row => row.IsEligible && row.IsChecked);
        AcceptPickerButton.IsEnabled = !busy && count > 0;
        RefreshPickerButton.IsEnabled = ClearPickerButton.IsEnabled = PickerWindowsList.IsEnabled = !busy;
        PickerSummaryText.Text = $"Окон: {rows.Length} · доступно: {rows.Count(row => row.IsEligible)} · выбрано: {count}";
    }
    private void OnPickerSearchChanged(object sender, TextChangedEventArgs e)
    { if (PickerWindowsList is not null) RenderPickerRows(); }
    private void OnClearPickerClick(object sender, RoutedEventArgs e)
    { foreach (var row in rows) row.IsChecked = false; SetPickerControls(); }

    private async void OnAcceptPickerClick(object sender, RoutedEventArgs e) => await AcceptPickerAsync();
    private async Task AcceptPickerAsync()
    {
        if (busy || closed) return;
        var expected = rows.Where(row => row.IsEligible && row.IsChecked).Select(row => row.Identity).ToHashSet();
        if (expected.Count == 0) { PickerStatusText.Text = "Сначала отметьте нужные окна флажками."; return; }
        if (!await RefreshPickerAsync() || closed) return;
        var verified = rows.Where(row => row.IsEligible && row.IsChecked && expected.Contains(row.Identity)).ToArray();
        if (verified.Length != expected.Count)
        {
            PickerStatusText.Text = "Часть выбранных окон закрылась, изменилась или стала недоступна. Проверьте выбор и повторите добавление.";
            return;
        }
        Selections = Array.AsReadOnly(verified.Select(row => row.Selection!).ToArray());
        DialogResult = true;
    }
    private void OnCancelPickerClick(object sender, RoutedEventArgs e) => DialogResult = false;
    private async void OnPickerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; DialogResult = false; }
        else if (e.Key == Key.Enter && e.OriginalSource is not Button)
        { e.Handled = true; await AcceptPickerAsync(); }
    }
    private void OnPickerClosed(object? sender, EventArgs e)
    {
        if (closed) return;
        closed = true; lifetime.Cancel(); lifetime.Dispose();
    }

    private sealed class PickerRow : INotifyPropertyChanged
    {
        private readonly WindowRow source;
        private readonly Action changed;
        private bool isChecked;
        internal PickerRow(WindowDiagnostic window, bool redactTitles, Action changed)
        { source = new(window, redactTitles); this.changed = changed; }
        internal (nint Handle, int ProcessId, string? ExecutablePath, string ClassName) Identity => source.RefreshIdentity;
        internal WindowSelection? Selection => IsEligible
            ? new((long)Identity.Handle, Identity.ProcessId, Identity.ExecutablePath!, Identity.ClassName) : null;
        public bool IsEligible => source.IsCandidate && Identity.Handle != 0 && Identity.ProcessId > 0
            && !string.IsNullOrWhiteSpace(Identity.ExecutablePath) && !string.IsNullOrWhiteSpace(Identity.ClassName);
        public string ProcessName => source.ProcessName;
        public string Title => source.Title;
        public string State => source.State;
        public string Reason => IsEligible ? "Доступно для добавления" : source.IsCandidate ? "Для допуска нужен проверенный путь приложения и класс окна." : source.Reasons;
        public bool IsChecked
        {
            get => isChecked;
            set
            {
                var next = value && IsEligible;
                if (isChecked == next) return;
                isChecked = next; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); changed();
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
