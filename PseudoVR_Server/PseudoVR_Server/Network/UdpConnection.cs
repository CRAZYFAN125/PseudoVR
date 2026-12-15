using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace PseudoVR_Server.Network
{
    public sealed class UdpConnection : IAsyncDisposable
    {
        private readonly IPAddress _address;
        private readonly int _port;

        private UdpClient? _udpClient;
        private Task? _receiveTask;

        private readonly object _sessionLock = new object();
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);

        private IPAddress? _expectedClientAddress;
        private string? _sessionToken;
        private IPEndPoint? _clientEndpoint;

        private volatile bool _stopping;

        public event Action<string>? ClientEndpointDiscovered;
        public event Action<string>? DatagramReceived;
        public event Action<string>? ConnectionError;
        public event Action<string>? AuthenticationRejected;

        public UdpConnection(IPAddress address, int port)
        {
            _address = address;
            _port = port;
        }

        public void Start()
        {
            if (_udpClient != null)
                throw new InvalidOperationException(
                    "UDP server is already running."
                );

            _stopping = false;

            _udpClient = new UdpClient(
                new IPEndPoint(_address, _port)
            );

            _receiveTask = ReceiveLoopAsync();
        }

        /// <summary>
        /// Registers an expected client from an active TCP session.
        /// </summary>
        public void RegisterPendingSession(
            IPAddress clientAddress,
            string token)
        {
            lock (_sessionLock)
            {
                _expectedClientAddress = clientAddress;
                _sessionToken = token;
                _clientEndpoint = null;
            }
        }

        /// <summary>
        /// Invalidates the current UDP session.
        /// </summary>
        public void ClearSession()
        {
            lock (_sessionLock)
            {
                _expectedClientAddress = null;
                _sessionToken = null;
                _clientEndpoint = null;
            }
        }

        private bool TryAuthenticateHello(
            string message,
            IPEndPoint sender)
        {
            string[] parts = message.Split(
                new[] { ':' },
                3,
                StringSplitOptions.None
            );

            if (parts.Length != 3 ||
                parts[0] != "UDP" ||
                parts[1] != "HELLO")
            {
                return false;
            }

            byte[] suppliedToken = Encoding.ASCII.GetBytes(parts[2]);

            lock (_sessionLock)
            {
                if (_expectedClientAddress == null ||
                    _sessionToken == null)
                    return false;

                // Adres IP musi odpowiadać klientowi TCP.
                if (!_expectedClientAddress.Equals(sender.Address))
                    return false;

                byte[] expectedToken =
                    Encoding.ASCII.GetBytes(_sessionToken);

                // Porównanie tokenów bez zwykłego porównywania bajt po bajcie.
                if (!CryptographicOperations.FixedTimeEquals(
                    expectedToken,
                    suppliedToken))
                {
                    return false;
                }

                // Nie pozwalamy zmieniać endpointu po rejestracji.
                if (_clientEndpoint != null &&
                    !_clientEndpoint.Equals(sender))
                {
                    return false;
                }

                _clientEndpoint = sender;
                return true;
            }
        }

        private async Task ReceiveLoopAsync()
        {
            while (!_stopping)
            {
                try
                {
                    UdpReceiveResult result =
                        await _udpClient!.ReceiveAsync();

                    string message = Encoding.UTF8.GetString(
                        result.Buffer
                    );

                    IPEndPoint sender = result.RemoteEndPoint;

                    // Próba uwierzytelnienia nowego endpointu.
                    if (message.StartsWith(
                        "UDP:HELLO:",
                        StringComparison.Ordinal))
                    {
                        if (TryAuthenticateHello(message, sender))
                        {
                            ClientEndpointDiscovered?.Invoke(
                                sender.ToString()
                            );

                            await SendToAsync("UDP:ACK", sender);
                        }
                        else
                        {
                            AuthenticationRejected?.Invoke(
                                sender.ToString()
                            );
                        }

                        continue;
                    }

                    // Nie przyjmujemy kolejnych nieprawidłowych HELLO.
                    if (message.StartsWith(
                        "UDP:HELLO:",
                        StringComparison.Ordinal))
                    {
                        continue;
                    }

                    bool authorized;

                    lock (_sessionLock)
                    {
                        authorized =
                            _clientEndpoint != null &&
                            _clientEndpoint.Equals(sender);
                    }

                    if (!authorized)
                        continue;

                    DatagramReceived?.Invoke(message);

                    // Wiadomość testowa.
                    if (message == "UDP:TEST:HELLO_FROM_UNITY")
                    {
                        await SendToAsync(
                            "UDP:TEST:HELLO_FROM_SERVER",
                            sender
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

        public async Task SendAsync(string message)
        {
            IPEndPoint? endpoint;

            lock (_sessionLock)
            {
                endpoint = _clientEndpoint;
            }

            if (endpoint == null)
                throw new InvalidOperationException(
                    "No authenticated UDP client."
                );

            await SendToAsync(message, endpoint);
        }

        private async Task SendToAsync(
            string message,
            IPEndPoint endpoint)
        {
            byte[] data = Encoding.UTF8.GetBytes(message);

            await _sendLock.WaitAsync();

            try
            {
                if (_stopping || _udpClient == null)
                    return;

                await _udpClient.SendAsync(
                    data,
                    data.Length,
                    endpoint
                );
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public async Task StopAsync()
        {
            if (_udpClient == null)
                return;

            _stopping = true;

            _udpClient.Close();

            if (_receiveTask != null)
                await _receiveTask;

            _udpClient.Dispose();
            _udpClient = null;

            _receiveTask = null;

            ClearSession();
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            _sendLock.Dispose();
        }
    }
}
