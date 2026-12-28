using System.IO;

namespace MegoSuite.Client.Engine;

/// <summary>
/// Minimal adapter for the Download engine in this read-only integration.
/// Same signature and append/rotation behaviour as the full MegoSuite
/// OpLog, with one intentional difference: the log file is
/// AppData/AMGAD-School-Tablet-Tool/operations.log here, not
/// AppData/MegoSuite/operations.log, so this tool never writes into the
/// other program's folder. Logging must never break the app.
/// </summary>
public static class OpLog
{
    private static readonly object Gate = new();

    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AMGAD-School-Tablet-Tool", "operations.log");

    public static void Write(string area, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 512 * 1024)
                    File.Move(LogPath, LogPath + ".old", overwrite: true);
                File.AppendAllText(LogPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{area}] {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never break the app */ }
    }
}
