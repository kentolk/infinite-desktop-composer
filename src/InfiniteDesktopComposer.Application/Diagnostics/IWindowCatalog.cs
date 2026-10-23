namespace InfiniteDesktopComposer.Application.Diagnostics;

public interface IWindowCatalog
{
    WindowScanResult Scan(DiagnosticOptions options, CancellationToken cancellationToken = default);
}
