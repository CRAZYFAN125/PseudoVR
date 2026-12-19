#undef DEBUGTESTS
using PseudoVR_Server.Network;
using PseudoVR_Server.Network.Capture;
using PseudoVR_Server.Network.Video;
using PseudoVR_Server.UI;
using System.Net;

namespace PseudoVR_Server;

internal class Program
{
    static async Task Main(string[] args)
    {
        ConsoleLogger.Initialize();

        Console.WriteLine();
        Console.WriteLine("=== Monitor Discovery ===");

        Console.WriteLine(
            $"Windows Graphics Capture supported: {MonitorCapture.IsSupported()}"
        );

        var monitors = MonitorCapture.GetMonitors();

        foreach (var monitor in monitors)
        {
            string primary = monitor.IsPrimary ? "PRIMARY" : "SECONDARY";

            Console.WriteLine(
                $"[{monitor.Index}] {monitor.DeviceName} | " +
                $"{monitor.Width}x{monitor.Height} | " +
                $"Position: ({monitor.X}, {monitor.Y}) | {primary}"
            );
        }

#if DEBUGTESTS
        if (monitors.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("=== First Frame Capture Test ===");

            try
            {
                string imagePath =
                    await MonitorCaptureTest.CaptureOnePngAsync(
                        monitors[0]
                    );

                Console.WriteLine();
                Console.WriteLine("Capture completed successfully.");
                Console.WriteLine($"Image: {imagePath}");
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine($"CAPTURE FAILED: {ex}");
            }
        }

        Console.WriteLine();

        Console.WriteLine();
        Console.WriteLine("=== Direct3D 11 Device Test ===");

        using (var d3dDevice = D3D11CaptureDevice.Create())
        {
            Console.WriteLine("Native Direct3D 11 device: OK");
            Console.WriteLine("WinRT IDirect3DDevice: OK");
        }

        Console.WriteLine();

        H264EncoderProbe.Run();
#endif
        System.Threading.Thread.Sleep(TimeSpan.FromSeconds(5));

        var interfaces = NetworkDiscovery.GetActiveInterfaces();

        var choices = new List<(string Label, IPAddress Address)>();

        foreach (var nic in interfaces)
        {
            var addresses = NetworkDiscovery.GetIPv4Addresses(nic);

            foreach (var address in addresses)
            {
                string label = $"{nic.Name} - {address}";
                choices.Add((label, address));
            }
        }

#if DEBUG
        choices.Add((
            "Loopback - 127.0.0.1 [TEST]",
            IPAddress.Loopback
        ));
#endif

        if (choices.Count == 0)
        {
            Console.WriteLine("No available network interfaces!");
            return;
        }

        string[] menuOptions = choices
            .Select(choice => choice.Label)
            .ToArray();

        var menu = new FancyConsoleMenu(
            "\t=== PseudoVR Network Discovery ===\n\tSelect network interface:",
            menuOptions
        );

        int selectedIndex = menu.Run();

        if (selectedIndex == -1)
        {
            Console.WriteLine("Selection cancelled.");
            return;
        }

        IPAddress selectedAddress = choices[selectedIndex].Address;
        await using var udpServer = new UdpConnection(
            selectedAddress,
            5001
        );

        udpServer.ClientEndpointDiscovered += endpoint =>
            ConsoleLogger.Write(
                $"UDP endpoint discovered: {endpoint}",
                ConsoleLogger.MessageType.Network
            );

        udpServer.DatagramReceived += message =>
            ConsoleLogger.Write(
                $"UDP received: {message}",
                ConsoleLogger.MessageType.Info
            );

        udpServer.ConnectionError += error =>
            ConsoleLogger.Write(
                $"UDP error: {error}",
                ConsoleLogger.MessageType.Error
            );
        udpServer.AuthenticationRejected += endpoint =>
            ConsoleLogger.Write(
                $"UDP authentication rejected: {endpoint}",
                ConsoleLogger.MessageType.Warning
            );

        // Tworzymy serwer TCP.
        await using var server = new Connection(selectedAddress, 5000);

        // Podpinamy zdarzenia.

        server.ClientConnected += address =>
            ConsoleLogger.Write(
                $"Client connected: {address}",
                ConsoleLogger.MessageType.Network
            );

        server.ClientDisconnected += address =>
        {
            udpServer.ClearSession();

            ConsoleLogger.Write(
                $"Client disconnected: {address}",
                ConsoleLogger.MessageType.Network
            );
        };

        server.MessageReceived += message =>
        {
            if (message.StartsWith("DIAG|WARN|", StringComparison.Ordinal))
            {
                ConsoleLogger.Write(
                    "CLIENT WARNING: " + message.Substring("DIAG|WARN|".Length),
                    ConsoleLogger.MessageType.Warning
                );
            }
            else if (message.StartsWith("DIAG|ERROR|", StringComparison.Ordinal))
            {
                ConsoleLogger.Write(
                    "CLIENT ERROR: " + message.Substring("DIAG|ERROR|".Length),
                    ConsoleLogger.MessageType.Error
                );
            }
            else
            {
                ConsoleLogger.Write(
                    $"Received: {message}",
                    ConsoleLogger.MessageType.Info
                );
            }
        };

        server.ConnectionError += error =>
            ConsoleLogger.Write(
                error,
                ConsoleLogger.MessageType.Error
            );
        server.HeartbeatSucceeded += (id, rtt) =>
            ConsoleLogger.Write(
                $"PONG {id} received | RTT: {rtt.TotalMilliseconds:F2} ms",
                ConsoleLogger.MessageType.Network
            );

        server.HeartbeatTimeoutReached += id =>
            ConsoleLogger.Write(
                $"Heartbeat timeout! PING ID: {id}",
                ConsoleLogger.MessageType.Warning
            );

        server.UdpSessionCreated += (address, token) =>
        {
            udpServer.RegisterPendingSession(address, token);

            ConsoleLogger.Write(
                $"UDP session prepared for: {address}",
                ConsoleLogger.MessageType.Network
            );
        };

        // Uruchamiamy nasłuchiwanie.
        // Uruchamiamy TCP.
        server.Start();

        Console.WriteLine($"Listening on {selectedAddress}:5000");
        Console.WriteLine("Type a message to send it to the client.");
        Console.WriteLine("Enter /exit to stop the server.");

        // Uruchamiamy nasłuchiwanie UDP.
        udpServer.Start();

        // Uruchamiamy ciągłe przechwytywanie i kodowanie obrazu.
        using var captureCancellation = new CancellationTokenSource();

        Task? captureTask = null;

        if (monitors.Count > 0)
        {
            captureTask = Task.Run(() =>
                MediaFoundationScreenCaptureProbe.Run(
                    monitors[0],
                    udpServer,
                    captureCancellation.Token
                )
            );
        }

        ConsoleLogger.Write(
            $"UDP listening on {selectedAddress}:5001",
            ConsoleLogger.MessageType.Network
        );

        // ConsoleManager jest jedynym właścicielem wejścia i wyjścia interaktywnej konsoli.
        await ConsoleManager.RunCommandLoopAsync(async message =>
        {
            if (message.Equals("/exit", StringComparison.OrdinalIgnoreCase))
                return false;

            try
            {
                await server.SendAsync(message);

                ConsoleLogger.Write(
                    $"Sent: {message}",
                    ConsoleLogger.MessageType.Network
                );
            }
            catch (InvalidOperationException)
            {
                ConsoleLogger.Write(
                    "No client connected.",
                    ConsoleLogger.MessageType.Warning
                );
            }
            catch (IOException ex)
            {
                ConsoleLogger.Write(
                    $"Send failed: {ex.Message}",
                    ConsoleLogger.MessageType.Error
                );
            }

            return true;
        });

        // Zatrzymujemy pipeline przechwytywania i kodowania obrazu.
        captureCancellation.Cancel();

        if (captureTask != null)
            await captureTask;

        await server.StopAsync();
        await udpServer.StopAsync();

        ConsoleLogger.Write(
            "Server stopped.",
            ConsoleLogger.MessageType.Info
        );

        // Po zatrzymaniu źródeł zdarzeń opróżniamy ostatnie komunikaty.
        ConsoleManager.FlushPendingLogs();
    }
}
