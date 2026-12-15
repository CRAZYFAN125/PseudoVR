using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace PseudoVR_Server.Network
{
    public sealed class Connection : IAsyncDisposable
    {
        private readonly IPAddress _address;
        private readonly int _port;

        private TcpListener? _listener;
        private TcpClient? _client;
        private StreamWriter? _writer;

        private CancellationTokenSource? _shutdown;
        private Task? _acceptTask;

        // Zapobiega jednoczesnemu zapisywaniu do jednego strumienia.
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        // Informacje przekazywane do Program.cs
        public event Action<string>? ClientConnected;
        public event Action<string>? ClientDisconnected;
        public event Action<string>? MessageReceived;
        public event Action<string>? ConnectionError;

        public event Action<IPAddress, string>? UdpSessionCreated;
        // Konfiguracja heartbeat
        private static readonly TimeSpan HeartbeatInterval =
            TimeSpan.FromSeconds(5);

        private static readonly TimeSpan HeartbeatTimeout =
            TimeSpan.FromSeconds(15);

        // Synchronizacja odpowiedzi PONG
        private readonly object _heartbeatLock = new();

        private string? _pendingPingId;
        private long _pendingPingTimestamp;

        private TaskCompletionSource<TimeSpan>? _pendingPong;
        public event Action<string, TimeSpan>? HeartbeatSucceeded;
        public event Action<string>? HeartbeatTimeoutReached;

        public Connection(IPAddress address, int port)
        {
            _address = address;
            _port = port;
        }

        /// <summary>
        /// Starts the TCP server.
        /// </summary>
        public void Start()
        {
            if (_listener != null)
                throw new InvalidOperationException("Server is already running.");

            _shutdown = new CancellationTokenSource();

            _listener = new TcpListener(_address, _port);
            _listener.Start();

            _acceptTask = AcceptLoopAsync(_shutdown.Token);
        }


        private bool TryHandlePong(string message)
        {
            string[] parts = message.Split(
                new[] { ':' },
                3,
                StringSplitOptions.None
            );

            if (parts.Length != 3 ||
                parts[0] != "SYS" ||
                parts[1] != "PONG")
            {
                return false;
            }

            TaskCompletionSource<TimeSpan>? response;
            TimeSpan elapsed;

            lock (_heartbeatLock)
            {
                // Nie ma oczekującego PING albo ID jest nieprawidłowe.
                if (_pendingPong == null ||
                    _pendingPingId != parts[2])
                {
                    return false;
                }

                response = _pendingPong;

                elapsed = Stopwatch.GetElapsedTime(
                    _pendingPingTimestamp
                );

                _pendingPong = null;
                _pendingPingId = null;
            }

            response.TrySetResult(elapsed);

            return true;
        }


        private async Task HeartbeatLoopAsync(
            CancellationTokenSource sessionCts)
        {
            CancellationToken token = sessionCts.Token;

            int sequence = 0;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    // Odczekanie 5 sekund.
                    await Task.Delay(HeartbeatInterval, token);

                    // Generowanie kolejnego ID.
                    string pingId = (++sequence).ToString("D6");

                    var response = new TaskCompletionSource<TimeSpan>(
                        TaskCreationOptions.RunContinuationsAsynchronously
                    );

                    // Rejestrujemy oczekującą odpowiedź PRZED wysłaniem PING.
                    lock (_heartbeatLock)
                    {
                        _pendingPingId = pingId;
                        _pendingPingTimestamp = Stopwatch.GetTimestamp();
                        _pendingPong = response;
                    }

                    try
                    {
                        await SendAsync($"SYS:PING:{pingId}");

                        // Oczekiwanie maksymalnie 15 sekund.
                        TimeSpan rtt = await response.Task.WaitAsync(
                            HeartbeatTimeout,
                            token
                        );

                        HeartbeatSucceeded?.Invoke(pingId, rtt);
                    }
                    catch (TimeoutException)
                    {
                        HeartbeatTimeoutReached?.Invoke(pingId);

                        // Informujemy pozostałe operacje o zakończeniu sesji.
                        sessionCts.Cancel();

                        return;
                    }
                    finally
                    {
                        // Usuwamy oczekującą odpowiedź.
                        lock (_heartbeatLock)
                        {
                            if (ReferenceEquals(_pendingPong, response))
                            {
                                _pendingPong = null;
                                _pendingPingId = null;
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Normalne zakończenie pętli.
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    ConnectionError?.Invoke(
                        $"Heartbeat error: {ex.Message}"
                    );

                    sessionCts.Cancel();
                    // client.Close(); - Generowanie błedu Disposable
                }
            }
        }


        /// <summary>
        /// Waits for clients and handles their connections.
        /// </summary>
        private async Task AcceptLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;

                try
                {
                    client = await _listener!.AcceptTcpClientAsync(token);
                }
                catch (OperationCanceledException)
                    when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException)
                    when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (SocketException)
                    when (token.IsCancellationRequested)
                {
                    break;
                }

                using (client)
                {
                    string remoteAddress =
                        client.Client.RemoteEndPoint?.ToString() ?? "Unknown";

                    NetworkStream stream = client.GetStream();

                    using var reader = new StreamReader(
                        stream,
                        Encoding.UTF8,
                        false,
                        1024,
                        leaveOpen: true
                    );

                    using var writer = new StreamWriter(
                        stream,
                        new UTF8Encoding(false),
                        1024,
                        leaveOpen: true
                    )
                    {
                        AutoFlush = true
                    };

                    // Rejestrujemy aktualnego klienta.
                    await _sendLock.WaitAsync();

                    try
                    {
                        _client = client;
                        _writer = writer;
                    }
                    finally
                    {
                        _sendLock.Release();
                    }


                    ClientConnected?.Invoke(remoteAddress);

                    // Token przypisany do tej konkretnej sesji.
                    using var sessionCts =
                        CancellationTokenSource.CreateLinkedTokenSource(token);

                    // Uruchamiamy heartbeat.
                    Task heartbeatTask = HeartbeatLoopAsync(sessionCts);

                    try
                    {

                        // Jedyna pętla odbierania wiadomości.

                        bool udpSessionPrepared = false;

                        while (!sessionCts.IsCancellationRequested)
                        {
                            string? message = await reader.ReadLineAsync(
                                sessionCts.Token
                            );

                            if (message == null)
                                break;

                            // Odpowiedzi heartbeat obsługujemy wewnętrznie.
                            if (TryHandlePong(message))
                                continue;

                            MessageReceived?.Invoke(message);

                            // Inicjalizacja UDP dopiero po HELLO przez TCP.
                            if (message == "HELLO" && !udpSessionPrepared)
                            {
                                IPEndPoint remoteEndpoint =
                                    (IPEndPoint)client.Client.RemoteEndPoint!;

                                IPAddress clientAddress = remoteEndpoint.Address;

                                // Normalizacja adresu IPv4.
                                if (clientAddress.IsIPv4MappedToIPv6)
                                    clientAddress = clientAddress.MapToIPv4();

                                // Generowanie tokenu 128-bitowego.
                                string udpToken = Convert.ToHexString(
                                    RandomNumberGenerator.GetBytes(16)
                                );

                                // Rejestracja oczekiwanego klienta po stronie UDP.
                                UdpSessionCreated?.Invoke(
                                    clientAddress,
                                    udpToken
                                );

                                // Przekazanie tokenu przez TCP.
                                await SendAsync($"SYS:UDP_INIT:{udpToken}");

                                udpSessionPrepared = true;

                            }
                        }

                    }

                    catch (OperationCanceledException)
                        when (sessionCts.IsCancellationRequested)
                    {
                        // Normalne zakończenie sesji.
                    }
                    catch (IOException ex)
                        when (!sessionCts.IsCancellationRequested)
                    {
                        ConnectionError?.Invoke(ex.Message);
                    }
                    catch (SocketException ex)
                        when (!sessionCts.IsCancellationRequested)
                    {
                        ConnectionError?.Invoke(ex.Message);
                    }
                    catch (ObjectDisposedException)
                        when (sessionCts.IsCancellationRequested)
                    {
                        // Zasoby zamknięte podczas zakończenia sesji.
                    }
                    finally
                    {
                        // 1. Zatrzymujemy heartbeat.
                        sessionCts.Cancel();

                        // 2. Czekamy na zakończenie heartbeat.
                        await heartbeatTask;

                        // 3. Czyścimy referencje i zamykamy klienta.
                        await _sendLock.WaitAsync();

                        try
                        {
                            if (ReferenceEquals(_writer, writer))
                                _writer = null;

                            if (ReferenceEquals(_client, client))
                                _client = null;

                            client.Close();
                        }
                        finally
                        {
                            _sendLock.Release();
                        }

                        // 4. Informujemy o rozłączeniu dokładnie raz.
                        ClientDisconnected?.Invoke(remoteAddress);
                    }
                }

                // Po zakończeniu using(client) pętla wraca
                // do AcceptTcpClientAsync i czeka na kolejnego klienta.
            }
        }


        /// <summary>
        /// Sends one line of text to the connected client.
        /// </summary>
        public async Task SendAsync(string message)
        {
            ArgumentNullException.ThrowIfNull(message);

            if (message.Contains('\n') || message.Contains('\r'))
                throw new ArgumentException("Message must contain only one line.");

            await _sendLock.WaitAsync();

            try
            {
                if (_writer == null)
                    throw new InvalidOperationException("No client is connected.");

                await _writer.WriteLineAsync(message);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        /// <summary>
        /// Stops the server and closes the active connection.
        /// </summary>
        public async Task StopAsync()
        {
            if (_shutdown == null)
                return;

            _shutdown.Cancel();

            _listener?.Stop();

            // Nie zamykamy tutaj bezpośrednio klienta.
            // AcceptLoopAsync zakończy sesję i posprząta zasoby.

            try
            {
                if (_acceptTask != null)
                    await _acceptTask;
            }
            finally
            {
                _acceptTask = null;
                _listener = null;
                _client = null;
                _writer = null;

                _shutdown.Dispose();
                _shutdown = null;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            _sendLock.Dispose();
        }
    }
}