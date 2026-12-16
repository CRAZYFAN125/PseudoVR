
using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PseudoVR.Client.Network
{
    public sealed class UdpConnection : IDisposable
    {
        private UdpClient _client;
        private IPEndPoint _serverEndpoint;

        private Task _receiveTask;

        private bool _stopping;

        public event Action<string> DatagramReceived;
        public event Action<string> ConnectionError;
        public event Action<byte[]> VideoPacketReceived;

        private long _videoDatagramsReceived;

        public long VideoDatagramsReceived =>
            Interlocked.Read(ref _videoDatagramsReceived);

        /// <summary>
        /// Creates a local UDP socket and starts communication.
        /// </summary>
        public async Task StartAsync(
            IPAddress serverAddress,
            int serverPort,
            string sessionToken)
        {
            if (_client != null)
                throw new InvalidOperationException(
                    "UDP client is already running."
                );

            _stopping = false;

            // Port 0: operating system selects a free local port.
            _client = new UdpClient(0);

            _serverEndpoint = new IPEndPoint(
                serverAddress,
                serverPort
            );

            UnityEngine.Debug.Log(
                $"[UDP] Local endpoint: {_client.Client.LocalEndPoint}"
            );

            // Start listening before sending the first datagram.
            _receiveTask = ReceiveLoopAsync();

            await SendAsync($"UDP:HELLO:{sessionToken}");
            //await SendAsync($"UDP:HELLO:00000000000000000000000000000000");
        }

        /// <summary>
        /// Receives incoming UDP datagrams.
        /// </summary>
        private async Task ReceiveLoopAsync()
        {
            while (!_stopping)
            {
                try
                {
                    UdpReceiveResult result =
                        await _client.ReceiveAsync();

                    // Accept packets only from the selected server.
                    if (!_serverEndpoint.Equals(result.RemoteEndPoint))
                        continue;

                    byte[] datagram = result.Buffer;

                    // Rozpoznawanie binarnych pakietów obrazu PVR1.
                    if (datagram.Length >= 4 &&
                        datagram[0] == 'P' &&
                        datagram[1] == 'V' &&
                        datagram[2] == 'R' &&
                        datagram[3] == '1')
                    {
                        Interlocked.Increment(ref _videoDatagramsReceived);
                        VideoPacketReceived?.Invoke(datagram);
                        continue;
                    }

                    // Pozostałe wiadomości nadal są tekstowe.
                    string message = Encoding.UTF8.GetString(datagram);

                    DatagramReceived?.Invoke(message);

                    // Initial handshake completed.
                    if (message == "UDP:ACK")
                    {
                        await SendAsync(
                            "UDP:TEST:HELLO_FROM_UNITY"
                        );
                    }
                }
                catch (ObjectDisposedException) when (_stopping)
                {
                    break;
                }
                catch (SocketException) when (_stopping)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (!_stopping)
                        ConnectionError?.Invoke(ex.Message);

                    break;
                }
            }
        }

        /// <summary>
        /// Sends one UDP datagram to the server.
        /// </summary>
        public async Task SendAsync(string message)
        {
            if (_client == null || _stopping)
                throw new InvalidOperationException(
                    "UDP client is not running."
                );

            byte[] data = Encoding.UTF8.GetBytes(message);

            await _client.SendAsync(
                data,
                data.Length,
                _serverEndpoint
            );
            if (message.StartsWith(
                "UDP:HELLO:",
                StringComparison.Ordinal))
            {
                UnityEngine.Debug.Log(
                    "[UDP] Sent: UDP:HELLO:[REDACTED]"
                );
            }
            else
            {
                UnityEngine.Debug.Log($"[UDP] Sent: {message}");
            }
        }

        public void Dispose()
        {
            _stopping = true;

            _client?.Close();
            _client?.Dispose();

            _client = null;
        }
    }
}
