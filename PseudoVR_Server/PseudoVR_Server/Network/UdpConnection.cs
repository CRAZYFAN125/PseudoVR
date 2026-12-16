using System.Buffers.Binary;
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

        public bool IsClientAuthenticated
        {
            get
            {
                lock (_sessionLock)
                    return _clientEndpoint != null;
            }
        }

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

        private const int VideoHeaderSize = 28;
        private const int MaxDatagramSize = 1200;
        private const int VideoPayloadSize =
            MaxDatagramSize - VideoHeaderSize;

        private const int MaxVideoFrameSize = 16 * 1024 * 1024;

        public async Task SendVideoFrameAsync(
            byte[] frame,
            uint frameId,
            long timestamp,
            CancellationToken cancellationToken = default)
        {
            if (frame == null)
                throw new ArgumentNullException(nameof(frame));

            if (frame.Length == 0)
                return;

            if (frame.Length > MaxVideoFrameSize)
                throw new ArgumentException(
                    "Video frame exceeds the maximum allowed size.",
                    nameof(frame)
                );

            IPEndPoint? endpoint;

            lock (_sessionLock)
            {
                endpoint = _clientEndpoint;
            }

            if (endpoint == null)
                throw new InvalidOperationException(
                    "No authenticated UDP client."
                );

            int fragmentCount =
                (frame.Length + VideoPayloadSize - 1) /
                VideoPayloadSize;

            if (fragmentCount > ushort.MaxValue)
                throw new InvalidOperationException(
                    "Too many video fragments."
                );

            await _sendLock.WaitAsync(cancellationToken);

            try
            {
                if (_stopping || _udpClient == null)
                    throw new InvalidOperationException(
                        "UDP server is not running."
                    );

                for (int i = 0; i < fragmentCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    int sourceOffset = i * VideoPayloadSize;

                    int payloadLength = Math.Min(
                        VideoPayloadSize,
                        frame.Length - sourceOffset
                    );

                    byte[] packet = new byte[
                        VideoHeaderSize + payloadLength
                    ];

                    // Magic: PVR1
                    packet[0] = (byte)'P';
                    packet[1] = (byte)'V';
                    packet[2] = (byte)'R';
                    packet[3] = (byte)'1';

                    packet[4] = 1; // Protocol version
                    packet[5] = 0; // Reserved flags

                    BinaryPrimitives.WriteUInt16LittleEndian(
                        packet.AsSpan(6, 2),
                        VideoHeaderSize
                    );

                    BinaryPrimitives.WriteUInt32LittleEndian(
                        packet.AsSpan(8, 4),
                        frameId
                    );

                    BinaryPrimitives.WriteUInt16LittleEndian(
                        packet.AsSpan(12, 2),
                        (ushort)i
                    );

                    BinaryPrimitives.WriteUInt16LittleEndian(
                        packet.AsSpan(14, 2),
                        (ushort)fragmentCount
                    );

                    BinaryPrimitives.WriteUInt32LittleEndian(
                        packet.AsSpan(16, 4),
                        (uint)frame.Length
                    );

                    BinaryPrimitives.WriteInt64LittleEndian(
                        packet.AsSpan(20, 8),
                        timestamp
                    );

                    Buffer.BlockCopy(
                        frame,
                        sourceOffset,
                        packet,
                        VideoHeaderSize,
                        payloadLength
                    );

                    await _udpClient.SendAsync(
                        packet,
                        packet.Length,
                        endpoint
                    );
                }
            }
            finally
            {
                _sendLock.Release();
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
