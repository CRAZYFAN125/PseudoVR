
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PseudoVR.Client.Network
{

    public sealed class TcpConnection : IDisposable
    {
        private TcpClient _client;
        private StreamReader _reader;
        private StreamWriter _writer;

        private readonly SemaphoreSlim _sendLock = new(1, 1);

        private bool _disposed;
        private volatile bool _closing;

        public event Action<string> MessageReceived;
        public event Action Disconnected;
        public event Action<Exception> ConnectionError;

        public async Task ConnectAsync(IPAddress address, int port)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(TcpConnection));

            if (_client != null)
                throw new InvalidOperationException("Connection already exists.");

            var client = new TcpClient();

            try
            {
                await client.ConnectAsync(address, port);

                _client = client;

                NetworkStream stream = client.GetStream();

                _reader = new StreamReader(
                    stream,
                    Encoding.UTF8,
                    false,
                    1024,
                    true
                );

                _writer = new StreamWriter(
                    stream,
                    new UTF8Encoding(false),
                    1024,
                    true
                )
                {
                    AutoFlush = true
                };

                _closing = false;

                // Uruchamiamy odbieranie bez blokowania ConnectAsync.
                _ = ReceiveLoopAsync();
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        private async Task ReceiveLoopAsync()
        {
            try
            {
                while (!_closing)
                {
                    string message = await _reader.ReadLineAsync();

                    if (message == null)
                        break;

                    MessageReceived?.Invoke(message);
                }
            }
            catch (Exception ex) when (
                ex is IOException ||
                ex is SocketException ||
                ex is ObjectDisposedException)
            {
                if (!_closing)
                    ConnectionError?.Invoke(ex);
            }
            finally
            {
                bool notify = !_closing;

                Cleanup();

                if (notify)
                    Disconnected?.Invoke();
            }
        }

        public async Task SendAsync(string message)
        {
            if (message == null)
            {
                throw new ArgumentNullException(nameof(message));
            }

            if (message.Contains('\n') || message.Contains('\r'))
                throw new ArgumentException("Message must contain one line.");

            await _sendLock.WaitAsync();

            try
            {
                if (_writer == null)
                    throw new InvalidOperationException("Not connected.");

                await _writer.WriteLineAsync(message);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        private void Cleanup()
        {
            _reader?.Dispose();
            _reader = null;

            _writer?.Dispose();
            _writer = null;

            _client?.Close();
            _client?.Dispose();
            _client = null;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            _closing = true;

            Cleanup();
        }
    }
}