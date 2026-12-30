using System.Diagnostics;

namespace PDFDesk.Desktop.Services;

/// <summary>
/// Launches native OS printing for a PDF document.
/// </summary>
public static class PrintService
{
    public static void PrintPdfFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException($"PDF file not found for printing: '{filePath}'.", filePath);
        }

        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo
            {
                FileName = filePath,
                Verb = "print",
                UseShellExecute = true
            };
            Process.Start(psi);
        }
        else if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
        {
            var psi = new ProcessStartInfo
            {
                FileName = "lpr",
                UseShellExecute = false
            };
            psi.ArgumentList.Add(filePath);
            Process.Start(psi);
        }
        else
        {
            throw new PlatformNotSupportedException("Native OS printing is not supported on this platform.");
        }
    }
}
