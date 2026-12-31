using System.Text.Json;
using Avalonia.Controls;

namespace PDFDesk.Desktop.Services;

public sealed record SavedWindowState(
    string WindowState,
    double Width,
    double Height);

/// <summary>
/// Persists the main window's Normal / Maximized / FullScreen state and dimensions locally
/// in %LOCALAPPDATA%/PDFDesk/window-state.json so PDFDesk reopens exactly as you left it.
/// </summary>
public static class WindowStateService
{
    private static readonly string StateFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PDFDesk",
        "window-state.json");

    public static SavedWindowState Load()
    {
        try
        {
            if (File.Exists(StateFilePath))
            {
                var json = File.ReadAllText(StateFilePath);
                var parsed = JsonSerializer.Deserialize<SavedWindowState>(json);
                if (parsed is not null)
                {
                    return parsed;
                }
            }
        }
        catch
        {
            // Ignore malformed/corrupt state file and fall back to default
        }

        // First launch defaults to Maximized for a full-workspace PDF reading & editing experience
        return new SavedWindowState(nameof(WindowState.Maximized), 1380, 860);
    }

    public static void Save(WindowState state, double normalWidth, double normalHeight)
    {
        try
        {
            // Never persist Minimized — reopen Normal instead
            var effectiveState = state == WindowState.Minimized ? WindowState.Normal : state;
            var payload = new SavedWindowState(
                effectiveState.ToString(),
                Math.Clamp(normalWidth, 960, 4096),
                Math.Clamp(normalHeight, 580, 2160));

            var dir = Path.GetDirectoryName(StateFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(StateFilePath, JsonSerializer.Serialize(payload));
        }
        catch
        {
            // Non-fatal if disk is read-only
        }
    }
}
