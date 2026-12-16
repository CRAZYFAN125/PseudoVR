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

    /// <summary>
    /// Adds a log message to the console manager's thread-safe queue.
    /// This method is safe to call from network/background threads.
    /// </summary>
    public static void Write(
        string message,
        MessageType type = MessageType.Info)
    {
        ConsoleManager.EnqueueLog(message, type);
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
