using System.Text;

namespace PseudoVR_Server.UI;

public static class ConsoleLogger
{
    public enum MessageType
    {
        Info,
        Warning,
        Error,
        Network
    }

    private static readonly object FileLock = new();
    private static string? _logPath;

    /// <summary>
    /// Starts a fresh latest.log for this server session.
    /// </summary>
    public static void Initialize()
    {
        try
        {
            string directory = Path.Combine(
                AppContext.BaseDirectory,
                "logs"
            );

            Directory.CreateDirectory(directory);
            _logPath = Path.Combine(directory, "latest.log");

            lock (FileLock)
            {
                File.WriteAllText(
                    _logPath,
                    "=== PseudoVR server log ===" + Environment.NewLine,
                    Encoding.UTF8
                );
            }
        }
        catch
        {
            _logPath = null;
        }
    }

    /// <summary>
    /// Adds a log message to the console manager's thread-safe queue
    /// and appends it to the server's latest.log file.
    /// </summary>
    public static void Write(
        string message,
        MessageType type = MessageType.Info)
    {
        message ??= string.Empty;

        WriteFile(message, type);
        ConsoleManager.EnqueueLog(message, type);
    }

    private static void WriteFile(string message, MessageType type)
    {
        if (_logPath == null)
            return;

        try
        {
            string clean = message
                .Replace("\r", " ")
                .Replace("\n", " | ");

            string line =
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] " +
                $"{Format(message, type).Text}{Environment.NewLine}";

            lock (FileLock)
                File.AppendAllText(_logPath, line, Encoding.UTF8);
        }
        catch
        {
            // Logging must not interrupt networking or capture.
        }
    }

    /// <summary>
    /// Formats a message. Actual console output is owned by ConsoleManager.
    /// </summary>
    internal static (string Text, ConsoleColor Color) Format(
        string message,
        MessageType type)
    {
        switch (type)
        {
            case MessageType.Warning:
                return ("[!] " + message, ConsoleColor.Yellow);

            case MessageType.Error:
                return ("[ERROR] " + message, ConsoleColor.Red);

            case MessageType.Network:
                return ("[NET] " + message, ConsoleColor.Cyan);

            case MessageType.Info:
            default:
                return ("[i] " + message, ConsoleColor.Gray);
        }
    }

    /// <summary>
    /// Renders one already-dequeued log entry. Called only by ConsoleManager.
    /// </summary>
    internal static void Render(
        string message,
        MessageType type)
    {
        var formatted = Format(message, type);
        ConsoleColor previousColor = Console.ForegroundColor;

        try
        {
            Console.ForegroundColor = formatted.Color;
            Console.WriteLine(formatted.Text);
        }
        finally
        {
            Console.ForegroundColor = previousColor;
        }
    }
}
