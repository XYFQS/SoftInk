using System.IO;
using System.Text;

namespace SoftInk.Services;

/// <summary>
/// Minimal, zero-telemetry local crash & error logger.
/// Writes only when an unhandled exception or subsystem failure occurs — zero disk IO during normal usage.
/// </summary>
public static class CrashLogger
{
    private const long MaxLogBytes = 2 * 1024 * 1024; // 2 MB cap
    private static readonly object WriteLock = new();

    public static string LogFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SoftInk",
        "logs",
        "error.log");

    public static void Log(string context, Exception ex, string? customLogPath = null)
    {
        try
        {
            var path = string.IsNullOrWhiteSpace(customLogPath) ? LogFilePath : customLogPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            lock (WriteLock)
            {
                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    var backup = path + ".old";
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(path, backup);
                }

                var entry = new StringBuilder();
                entry.Append('[')
                    .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                    .Append("] [")
                    .Append(context)
                    .Append("] ")
                    .AppendLine(ex.GetType().FullName)
                    .AppendLine(ex.Message)
                    .AppendLine(ex.StackTrace)
                    .AppendLine(new string('-', 60));

                File.AppendAllText(path, entry.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Never throw from the crash logger itself
        }
    }
}
