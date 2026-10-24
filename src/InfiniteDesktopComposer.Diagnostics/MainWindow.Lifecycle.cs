using System.Windows.Threading;

namespace InfiniteDesktopComposer.Diagnostics;

public partial class MainWindow
{
    private DispatcherTimer? _candidateRefresh;

    private void StartCandidateRefresh()
    {
        if (_closed || _options.SmokeTest || _candidateRefresh is not null) return;
        _candidateRefresh = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _candidateRefresh.Tick += OnCandidateRefreshTick;
        _candidateRefresh.Start();
    }

    private async void OnCandidateRefreshTick(object? sender, EventArgs e)
    {
        if (_closed) { StopCandidateRefresh(); return; }
        // RefreshAsync has one dispatcher-owned admission gate. A slow scan drops ticks;
        // neither new windows nor repeated ticks enqueue management commands.
        await RefreshAsync(automatic: true);
    }

    private void StopCandidateRefresh()
    {
        if (_candidateRefresh is not { } timer) return;
        timer.Stop();
        timer.Tick -= OnCandidateRefreshTick;
        _candidateRefresh = null;
    }
}
