using System.IO;

namespace VolumeFlyout.Services;

/// <summary>
/// Минималистичный файловый лог: %LocalAppData%\VolumeFlyout\app.log.
/// Никогда не бросает исключений — лог не должен ронять приложение.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static readonly string Dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VolumeFlyout");
    private static readonly string FilePath = Path.Combine(Dir, "app.log");
    private const long MaxBytes = 512 * 1024;

    public static void Info(string message) => Write("INFO", message, null);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);

                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes)
                {
                    File.Delete(FilePath);
                }

                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
                if (ex is not null)
                {
                    line += Environment.NewLine + ex;
                }

                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
        }
        catch
        {
            // намеренно молчим
        }
    }
}
