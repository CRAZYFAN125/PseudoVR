
using System;
using System.Threading.Tasks;

namespace PseudoVR.Client.Network
{
    public sealed class MessageHandler
    {
        public event Action<string> TextMessageReceived;
        public event Action<string> PongReceived;
        public event Action<string> ProtocolWarning;
        public event Action<string> UdpInitReceived;

        public async Task HandleAsync(
            string message,
            Func<string, Task> sendMessage)
        {
            if (string.IsNullOrEmpty(message))
            {
                ProtocolWarning?.Invoke("Empty message received.");
                return;
            }

            // Podział komunikatu na maksymalnie 3 części.
            string[] parts = message.Split(
                new[] { ':' },
                3,
                StringSplitOptions.None
            );

            if (parts.Length < 2)
            {
                ProtocolWarning?.Invoke(
                    $"Invalid message format: {message}"
                );
                return;
            }

            string category = parts[0];
            string type = parts[1];
            string data = parts.Length > 2 ? parts[2] : "";

            // Rozpoznawanie kategorii.
            switch (category)
            {
                case "SYS":
                    await HandleSystemMessage(
                        type,
                        data,
                        sendMessage
                    );
                    break;

                case "APP":
                    HandleApplicationMessage(type, data);
                    break;

                default:
                    ProtocolWarning?.Invoke(
                        $"Unknown category: {category}"
                    );
                    break;
            }
        }

        private async Task HandleSystemMessage(
            string type,
            string data,
            Func<string, Task> sendMessage)
        {
            switch (type)
            {
                case "PING":

                    if (string.IsNullOrEmpty(data))
                    {
                        ProtocolWarning?.Invoke(
                            "PING requires an ID."
                        );
                        return;
                    }

                    await sendMessage($"SYS:PONG:{data}");
                    break;

                case "PONG":

                    if (string.IsNullOrEmpty(data))
                    {
                        ProtocolWarning?.Invoke(
                            "PONG requires an ID."
                        );
                        return;
                    }

                    PongReceived?.Invoke(data);
                    break;

                case "UDP_INIT":

                    if (string.IsNullOrEmpty(data))
                    {
                        ProtocolWarning?.Invoke(
                            "UDP_INIT requires a token."
                        );

                        return;
                    }

                    UdpInitReceived?.Invoke(data);
                    break;

                default:
                    ProtocolWarning?.Invoke(
                        $"Unknown system message: {type}"
                    );
                    break;
            }
        }

        private void HandleApplicationMessage(
            string type,
            string data)
        {
            switch (type)
            {
                case "TEXT":
                    TextMessageReceived?.Invoke(data);
                    break;

                default:
                    ProtocolWarning?.Invoke(
                        $"Unknown application message: {type}"
                    );
                    break;
            }
        }
    }
}
