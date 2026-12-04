using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Nexus.Services
{
    /// <summary>
    /// Thread-safe, best-effort rolling file logger storing daily diagnostic logs under DatabaseService.DataDir\logs.
    /// Never throws to callers so logging failures cannot disrupt user workflows.
    /// </summary>
    public static class AppLogger
    {
        private static readonly object SyncLock = new();
        private static readonly string LogsDir = Path.Combine(DatabaseService.DataDir, "logs");
        private static DateTime _lastCleanupDate = DateTime.MinValue;
        private const int RetentionDays = 14;

        /// <summary>Writes an informational entry to the daily log file.</summary>
        public static void Info(string category, string message)
        {
            Write("INFO", category, message, null);
        }

        /// <summary>Writes a warning entry to the daily log file.</summary>
        public static void Warn(string category, string message, Exception? ex = null)
        {
            Write("WARN", category, message, ex);
        }

        /// <summary>Writes an error entry and optional exception details to the daily log file.</summary>
        public static void Error(string category, string message, Exception? ex = null)
        {
            Write("ERROR", category, message, ex);
        }

        private static void Write(string level, string category, string message, Exception? ex)
        {
            try
            {
                var now = DateTime.Now;
                var sb = new StringBuilder();
                sb.Append('[').Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ")
                  .Append('[').Append(level).Append("] ")
                  .Append('[').Append(string.IsNullOrWhiteSpace(category) ? "App" : category).Append("] ")
                  .AppendLine(message ?? "");

                if (ex != null)
                {
                    sb.Append("  Exception: ").Append(ex.GetType().FullName).Append(": ").AppendLine(ex.Message);
                    if (ex.InnerException != null)
                    {
                        sb.Append("  Inner: ").Append(ex.InnerException.GetType().FullName).Append(": ").AppendLine(ex.InnerException.Message);
                    }
                    if (!string.IsNullOrWhiteSpace(ex.StackTrace))
                    {
                        sb.AppendLine(ex.StackTrace);
                    }
                }

                string line = sb.ToString();
                System.Diagnostics.Debug.Write(line);

                lock (SyncLock)
                {
                    Directory.CreateDirectory(LogsDir);
                    string filePath = Path.Combine(LogsDir, $"ditiria-{now:yyyyMMdd}.log");
                    File.AppendAllText(filePath, line, Encoding.UTF8);

                    if (_lastCleanupDate.Date != now.Date)
                    {
                        _lastCleanupDate = now.Date;
                        CleanupOldLogs(now.Date);
                    }
                }
            }
            catch
            {
                // Logging must never crash the application.
            }
        }

        private static void CleanupOldLogs(DateTime today)
        {
            try
            {
                DateTime cutoff = today.AddDays(-RetentionDays);
                foreach (var file in Directory.EnumerateFiles(LogsDir, "ditiria-*.log").ToList())
                {
                    try
                    {
                        if (File.GetLastWriteTime(file).Date < cutoff)
                        {
                            File.Delete(file);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }
    }
}
