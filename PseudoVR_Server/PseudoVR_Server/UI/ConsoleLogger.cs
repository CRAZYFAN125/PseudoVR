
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

    private static readonly object _lock = new();

    public static void Write(
        string message,
        MessageType type = MessageType.Info)
    {
        lock (_lock)
        {
            ConsoleColor oldForeground = Console.ForegroundColor;
            ConsoleColor oldBackground = Console.BackgroundColor;

            try
            {
                string prefix;

                switch (type)
                {
                    case MessageType.Info:
                        prefix = "[i] ";
                        Console.ForegroundColor = ConsoleColor.Gray;
                        break;

                    case MessageType.Warning:
                        prefix = "[!] ";
                        Console.ForegroundColor = ConsoleColor.Yellow;
                        break;

                    case MessageType.Error:
                        prefix = "[ERROR] ";
                        Console.ForegroundColor = ConsoleColor.Red;
                        break;

                    case MessageType.Network:
                        prefix = "[NET] ";
                        Console.ForegroundColor = ConsoleColor.Cyan;
                        break;

                    default:
                        prefix = "";
                        break;
                }

                Console.WriteLine(prefix + message);
            }
            finally
            {
                Console.ForegroundColor = oldForeground;
                Console.BackgroundColor = oldBackground;
            }
        }
    }
}
