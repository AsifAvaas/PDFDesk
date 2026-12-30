using System.Diagnostics;

namespace PDFDesk.Engines.Qpdf;

/// <summary>
/// Optional wrapper around the <c>qpdf</c> CLI binary for lossless structural PDF manipulation
/// (merge, split, linearization, and future Phase 8 AES-256 encryption).
/// </summary>
public sealed class QpdfCliRunner
{
    private readonly string? _qpdfExecutablePath;

    public QpdfCliRunner()
    {
        _qpdfExecutablePath = LocateQpdfExecutable();
    }

    public bool IsAvailable => !string.IsNullOrWhiteSpace(_qpdfExecutablePath);

    public async Task RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken = default)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(_qpdfExecutablePath))
        {
            throw new InvalidOperationException("qpdf CLI is not available on this system.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = _qpdfExecutablePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start qpdf process.");

        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var stderr = await stderrTask;

        // qpdf exit code 0 = success, 3 = success with warnings
        if (process.ExitCode is not (0 or 3))
        {
            throw new InvalidOperationException(
                $"qpdf failed with exit code {process.ExitCode}: {stderr.Trim()}");
        }
    }

    private static string? LocateQpdfExecutable()
    {
        var exeName = OperatingSystem.IsWindows() ? "qpdf.exe" : "qpdf";

        // 1. Check next to app binary (bundled deployment)
        var localPath = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(localPath))
        {
            return localPath;
        }

        // 2. Check PATH
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Ignore malformed PATH entries
            }
        }

        return null;
    }
}
