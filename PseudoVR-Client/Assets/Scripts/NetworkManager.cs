using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using PseudoVR.Client.Network;
using PseudoVR.Client.Diagnostics;

public class NetworkManager : MonoBehaviour
{
    [Header("Connection Settings")]
    [SerializeField] private int serverPort = 5000;
    [SerializeField] private int udpPort = 5001;

    private IPAddress currentServerAddress;

    private TcpConnection tcp;
    private UdpConnection udp;
    private MessageHandler messageHandler;

    [Header("Video")]
    [SerializeField] private H264Decoder videoDecoder;
    [SerializeField] private RawImage videoDisplay;
    [SerializeField] private RawImage videoDisplayRight;
    [Tooltip("Enable only when the incoming encoded frame already contains left/right SBS views.")]
    [SerializeField] private bool sourceIsSideBySide = false;
    private VideoPacketReceiver videoPacketReceiver;
    private DiagnosticLogger diagnosticLogger;

    private bool isConnecting;
    private bool tcpConnected;
    private bool isShuttingDown;

    private TaskCompletionSource<bool> udpHandshake;

    private float nextVideoStatsLogTime;
    private long lastVideoDatagrams;
    private long lastCompletedVideoUnits;
    private long lastRejectedVideoPackets;
    private long lastIncompleteVideoUnits;

    public event Action<string> StatusChanged;

    private void Awake()
    {
        diagnosticLogger = GetComponent<DiagnosticLogger>();
        if (diagnosticLogger == null)
            diagnosticLogger = gameObject.AddComponent<DiagnosticLogger>();

        diagnosticLogger.DiagnosticRaised += OnDiagnosticRaised;

        if (videoDecoder == null)
            videoDecoder = GetComponent<H264Decoder>();

        if (videoDecoder == null)
            videoDecoder = gameObject.AddComponent<H264Decoder>();

        videoDecoder.SetDisplayTargets(videoDisplay, videoDisplayRight, sourceIsSideBySide);
        videoDecoder.SetTransportConnected(false);

        videoPacketReceiver = new VideoPacketReceiver();
        videoPacketReceiver.FrameCompleted += OnVideoUnitCompleted;
        videoPacketReceiver.PacketRejected += message =>
        {
            videoDecoder?.NotifyInvalidPacket();
            Debug.LogWarning($"[VIDEO] Packet rejected: {message}");
        };
    }

    private void OnVideoPacketReceived(byte[] packet)
    {
        videoPacketReceiver?.ProcessPacket(packet);
    }

    private void Update()
    {
        if (udp == null || videoPacketReceiver == null)
            return;

        if (Time.unscaledTime < nextVideoStatsLogTime)
            return;

        nextVideoStatsLogTime = Time.unscaledTime + 2f;

        long datagrams = udp.VideoDatagramsReceived;
        long completed = videoPacketReceiver.CompletedUnits;
        long rejected = videoPacketReceiver.RejectedPackets;
        long incomplete = videoPacketReceiver.IncompleteUnits;

        Debug.Log(
            $"[VIDEO STATS] Last 2s | " +
            $"UDP datagrams: +{datagrams - lastVideoDatagrams} | " +
            $"Completed units: +{completed - lastCompletedVideoUnits} | " +
            $"Rejected packets: +{rejected - lastRejectedVideoPackets} | " +
            $"Incomplete units: +{incomplete - lastIncompleteVideoUnits}"
        );

        lastVideoDatagrams = datagrams;
        lastCompletedVideoUnits = completed;
        lastRejectedVideoPackets = rejected;
        lastIncompleteVideoUnits = incomplete;
    }

    private void OnVideoUnitCompleted(uint unitId, long timestamp, byte[] data)
    {
        videoDecoder?.EnqueueSample(unitId, timestamp, data);
    }

    private void OnDiagnosticRaised(string level, string message)
    {
        if (!tcpConnected || tcp == null)
            return;

        _ = SendDiagnosticAsync(level, message);
    }

    private async Task SendDiagnosticAsync(string level, string message)
    {
        try
        {
            // Single-line diagnostic protocol; payload is already sanitized.
            await tcp.SendAsync($"DIAG|{level}|{message}");
        }
        catch
        {
            // Diagnostics must never create another error or interrupt video.
        }
    }

    public async Task<bool> ConnectAsync(string address)
    {
        if (isConnecting)
            return false;

        if (tcpConnected)
        {
            SetStatus("Połączenie już istnieje.");
            return false;
        }

        if (!IPAddress.TryParse(address?.Trim(), out IPAddress parsedAddress) ||
            parsedAddress.AddressFamily != AddressFamily.InterNetwork)
        {
            SetStatus("Nieprawidłowy adres IPv4.");
            return false;
        }

        isConnecting = true;
        currentServerAddress = parsedAddress;

        try
        {
            udp?.Dispose();
            udp = null;

            tcp?.Dispose();
            tcp = null;

            tcp = new TcpConnection();
            messageHandler = new MessageHandler();

            // TCP events
            tcp.MessageReceived += OnServerMessage;
            tcp.Disconnected += OnDisconnected;
            tcp.ConnectionError += OnConnectionError;

            // Protocol events
            messageHandler.PongReceived += id =>
                Debug.Log($"[PROTOCOL] PONG received! ID: {id}");

            messageHandler.TextMessageReceived += message =>
                Debug.Log($"[SERVER] {message}");

            messageHandler.ProtocolWarning += warning =>
                Debug.LogWarning($"[PROTOCOL] {warning}");

            // UDP initialization token
            messageHandler.UdpInitReceived += token =>
            {
                Debug.Log("[PROTOCOL] UDP_INIT received!");
                _ = StartUdpAsync(token);
            };

            udpHandshake = new TaskCompletionSource<bool>();

            SetStatus("Łączenie TCP...");

            await tcp.ConnectAsync(currentServerAddress, serverPort);

            tcpConnected = true;

            Debug.Log("[TCP] Connected!");
            SetStatus("TCP połączone. Inicjalizacja UDP...");

            await SendMessageAsync("HELLO");

            // Czekamy maksymalnie 10 sekund na UDP:ACK.
            Task timeoutTask = Task.Delay(10000);
            Task completedTask = await Task.WhenAny(
                udpHandshake.Task,
                timeoutTask
            );

            if (completedTask != udpHandshake.Task)
            {
                throw new TimeoutException(
                    "Przekroczono czas oczekiwania na uwierzytelnienie UDP."
                );
            }

            await udpHandshake.Task;

            videoDisplay.GetComponentInParent<Image>(true).gameObject.SetActive(true);
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[NETWORK] Connection failed: {ex.Message}");

            tcpConnected = false;
            videoDecoder?.SetTransportConnected(false);

            udp?.Dispose();
            udp = null;

            tcp?.Dispose();
            tcp = null;

            SetStatus($"Błąd połączenia: {ex.Message}");

            return false;
        }
        finally
        {
            isConnecting = false;
            udpHandshake = null;
        }
    }

    private async Task StartUdpAsync(string token)
    {
        try
        {
            udp?.Dispose();
            udp = new UdpConnection();

            nextVideoStatsLogTime = Time.unscaledTime + 2f;
            lastVideoDatagrams = 0;
            lastCompletedVideoUnits = videoPacketReceiver?.CompletedUnits ?? 0;
            lastRejectedVideoPackets = videoPacketReceiver?.RejectedPackets ?? 0;
            lastIncompleteVideoUnits = videoPacketReceiver?.IncompleteUnits ?? 0;

            udp.VideoPacketReceived += OnVideoPacketReceived;

            udp.DatagramReceived += message =>
            {
                Debug.Log($"[UDP] Received: {message}");

                if (message == "UDP:ACK")
                {
                    Debug.Log("[UDP] Endpoint authenticated!");

                    udpHandshake?.TrySetResult(true);

                    videoDecoder?.SetTransportConnected(true);
                    SetStatus("Połączono (TCP + UDP)");
                }
            };

            udp.ConnectionError += error =>
                Debug.LogError($"[UDP] Error: {error}");

            SetStatus("TCP połączone. Uwierzytelnianie UDP...");

            await udp.StartAsync(
                currentServerAddress,
                udpPort,
                token
            );

            Debug.Log("[UDP] HELLO sent; waiting for ACK.");
        }
        catch (Exception ex)
        {
            Debug.LogError($"[UDP] Initialization failed: {ex.Message}");

            udpHandshake?.TrySetException(ex);

            udp?.Dispose();
            udp = null;
        }
    }

    private async void OnServerMessage(string message)
    {
        try
        {
            await messageHandler.HandleAsync(
                message,
                SendMessageAsync
            );
        }
        catch (Exception ex)
        {
            Debug.LogError($"[PROTOCOL] Error: {ex.Message}");
        }
    }

    public async Task SendMessageAsync(string message)
    {
        if (tcp == null)
            throw new InvalidOperationException("TCP not initialized.");

        await tcp.SendAsync(message);

        Debug.Log($"[CLIENT] Sent: {message}");
    }

    private void OnDisconnected()
    {
        tcpConnected = false;
        videoDecoder?.SetTransportConnected(false);

        udp?.Dispose();
        udp = null;
        videoPacketReceiver?.Clear();

        udpHandshake?.TrySetException(
            new Exception("Serwer rozłączył połączenie TCP.")
        );

        videoDisplay.GetComponentInParent<Image>(true).gameObject.SetActive(false);
        if (!isConnecting && !isShuttingDown)
            SetStatus("Serwer rozłączył połączenie.");
    }

    private void OnConnectionError(Exception ex)
    {
        videoDecoder?.SetTransportConnected(false);
        Debug.LogError($"[TCP] Network error: {ex.Message}");

        udpHandshake?.TrySetException(ex);

        if (!isConnecting)
            SetStatus($"Błąd TCP: {ex.Message}");
    }

    private void SetStatus(string status)
    {
        Debug.Log($"[STATUS] {status}");
        StatusChanged?.Invoke(status);
    }

    private void OnDestroy()
    {
        isShuttingDown = true;

        if (diagnosticLogger != null)
            diagnosticLogger.DiagnosticRaised -= OnDiagnosticRaised;

        udpHandshake?.TrySetCanceled();

        tcp?.Dispose();
        udp?.Dispose();
        videoPacketReceiver?.Clear();
    }
}