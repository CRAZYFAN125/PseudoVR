
using static System.Console;

namespace PseudoVR_Server.UI
{

    public class FancyConsoleMenu
    {
        private int SelectedIndex;
        private readonly string[] Options;
        private readonly string Prompt;

        public FancyConsoleMenu(string prompt, string[] options)
        {
            ArgumentNullException.ThrowIfNull(options);

            if (options.Length == 0)
                throw new ArgumentException("Menu must contain at least one option.");

            Prompt = prompt;
            Options = options;
            SelectedIndex = 0;
        }

        private void DisplayText()
        {
            WriteLine(Prompt);
            WriteLine();

            for (int i = 0; i < Options.Length; i++)
            {
                if (SelectedIndex == i)
                {
                    ForegroundColor = ConsoleColor.Cyan;
                    WriteLine($">> {Options[i]} <<");
                }
                else
                {
                    ForegroundColor = ConsoleColor.Gray;
                    WriteLine($"   {Options[i]}");
                }
            }

            ResetColor();
        }

        /// <summary>
        /// Runs the menu.
        /// Returns selected option index, or -1 when cancelled.
        /// </summary>
        public int Run()
        {
            bool previousCursorVisibility = CursorVisible;
            CursorVisible = false;

            try
            {
                ConsoleKey keyPressed;

                do
                {
                    Clear();
                    DisplayText();

                    keyPressed = ReadKey(true).Key;

                    switch (keyPressed)
                    {
                        case ConsoleKey.DownArrow:
                            SelectedIndex++;

                            if (SelectedIndex >= Options.Length)
                                SelectedIndex = 0;

                            break;

                        case ConsoleKey.UpArrow:
                            SelectedIndex--;

                            if (SelectedIndex < 0)
                                SelectedIndex = Options.Length - 1;

                            break;

                        case ConsoleKey.Escape:
                            return -1;
                    }

                } while (keyPressed != ConsoleKey.Enter);

                return SelectedIndex;
            }
            finally
            {
                CursorVisible = previousCursorVisibility;
                ResetColor();
            }
        }
    }
}