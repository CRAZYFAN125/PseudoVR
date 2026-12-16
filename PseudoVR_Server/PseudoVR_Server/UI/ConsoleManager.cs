using System.Collections.Concurrent;
using System.Text;

namespace PseudoVR_Server.UI;

/// <summary>
/// Owns interactive console input and output.
/// Background components enqueue logs through ConsoleLogger; only this
/// class writes while the command prompt is active.
/// </summary>
public static class ConsoleManager
{
    private sealed class LogEntry
    {
        public string Message { get; }
        public ConsoleLogger.MessageType Type { get; }

        public LogEntry(string message, ConsoleLogger.MessageType type)
        {
            Message = message;
            Type = type;
        }
    }

    private static readonly ConcurrentQueue<LogEntry> LogQueue = new();

    internal static void EnqueueLog(
        string message,
        ConsoleLogger.MessageType type)
    {
        LogQueue.Enqueue(new LogEntry(message ?? string.Empty, type));
    }

    /// <summary>
    /// Runs the interactive command line until the handler returns false
    /// or Ctrl+C is pressed. Supports insertion, deletion and cursor movement.
    /// </summary>
    public static async Task RunCommandLoopAsync(
        Func<string, Task<bool>> commandHandler,
        string prompt = "> ",
        CancellationToken cancellationToken = default)
    {
        if (commandHandler == null)
            throw new ArgumentNullException(nameof(commandHandler));

        prompt ??= string.Empty;

        bool previousCursorVisibility = Console.CursorVisible;
        bool previousTreatControlCAsInput = Console.TreatControlCAsInput;
        var input = new StringBuilder();
        int cursorIndex = 0;

        try
        {
            Console.CursorVisible = true;
            Console.TreatControlCAsInput = true;
            DrawInputLine(prompt, input, cursorIndex);

            while (!cancellationToken.IsCancellationRequested)
            {
                FlushQueuedLogs(prompt, input, cursorIndex);

                if (!Console.KeyAvailable)
                {
                    await Task.Delay(10, cancellationToken);
                    continue;
                }

                ConsoleKeyInfo key = Console.ReadKey(true);

                if ((key.Modifiers & ConsoleModifiers.Control) != 0 &&
                    key.Key == ConsoleKey.C)
                {
                    break;
                }

                switch (key.Key)
                {
                    case ConsoleKey.Enter:
                    {
                        ClearInputLine();
                        Console.WriteLine();

                        string command = input.ToString();
                        input.Clear();
                        cursorIndex = 0;

                        bool keepRunning = await commandHandler(command);
                        if (!keepRunning)
                            return;

                        DrawInputLine(prompt, input, cursorIndex);
                        break;
                    }

                    case ConsoleKey.Backspace:
                        if (cursorIndex > 0)
                        {
                            input.Remove(cursorIndex - 1, 1);
                            cursorIndex--;
                            RedrawInputLine(prompt, input, cursorIndex);
                        }
                        break;

                    case ConsoleKey.Delete:
                        if (cursorIndex < input.Length)
                        {
                            input.Remove(cursorIndex, 1);
                            RedrawInputLine(prompt, input, cursorIndex);
                        }
                        break;

                    case ConsoleKey.LeftArrow:
                        if (cursorIndex > 0)
                        {
                            cursorIndex--;
                            RedrawInputLine(prompt, input, cursorIndex);
                        }
                        break;

                    case ConsoleKey.RightArrow:
                        if (cursorIndex < input.Length)
                        {
                            cursorIndex++;
                            RedrawInputLine(prompt, input, cursorIndex);
                        }
                        break;

                    case ConsoleKey.Home:
                        cursorIndex = 0;
                        RedrawInputLine(prompt, input, cursorIndex);
                        break;

                    case ConsoleKey.End:
                        cursorIndex = input.Length;
                        RedrawInputLine(prompt, input, cursorIndex);
                        break;

                    default:
                        if (!char.IsControl(key.KeyChar))
                        {
                            input.Insert(cursorIndex, key.KeyChar);
                            cursorIndex++;
                            RedrawInputLine(prompt, input, cursorIndex);
                        }
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normalne zakończenie pętli przez token anulowania.
        }
        finally
        {
            Console.CursorVisible = previousCursorVisibility;
            Console.TreatControlCAsInput = previousTreatControlCAsInput;
        }
    }

    /// <summary>
    /// Writes all remaining queued messages. Call after background producers
    /// have been stopped and the interactive input loop has ended.
    /// </summary>
    public static void FlushPendingLogs()
    {
        while (LogQueue.TryDequeue(out LogEntry? entry))
            ConsoleLogger.Render(entry.Message, entry.Type);
    }

    private static void FlushQueuedLogs(
        string prompt,
        StringBuilder input,
        int cursorIndex)
    {
        if (LogQueue.IsEmpty)
            return;

        ClearInputLine();

        while (LogQueue.TryDequeue(out LogEntry? entry))
            ConsoleLogger.Render(entry.Message, entry.Type);

        DrawInputLine(prompt, input, cursorIndex);
    }

    private static void RedrawInputLine(
        string prompt,
        StringBuilder input,
        int cursorIndex)
    {
        ClearInputLine();
        DrawInputLine(prompt, input, cursorIndex);
    }

    private static void ClearInputLine()
    {
        int width;

        try
        {
            width = Math.Max(1, Console.WindowWidth);
        }
        catch
        {
            width = 80;
        }

        Console.Write('\r');
        Console.Write(new string(' ', Math.Max(1, width - 1)));
        Console.Write('\r');
    }

    private static void DrawInputLine(
        string prompt,
        StringBuilder input,
        int cursorIndex)
    {
        int width;

        try
        {
            width = Math.Max(10, Console.WindowWidth);
        }
        catch
        {
            width = 80;
        }

        int available = Math.Max(1, width - prompt.Length - 1);
        int start = Math.Max(0, cursorIndex - available + 1);
        start = Math.Min(start, Math.Max(0, input.Length - available));

        int visibleLength = Math.Min(available, input.Length - start);
        string visibleInput = input.ToString(start, visibleLength);

        Console.Write(prompt);
        Console.Write(visibleInput);

        int targetColumn = prompt.Length + cursorIndex - start;
        targetColumn = Math.Clamp(targetColumn, 0, width - 1);

        try
        {
            Console.SetCursorPosition(targetColumn, Console.CursorTop);
        }
        catch
        {
            // Terminal może nie wspierać pozycjonowania kursora.
        }
    }
}
