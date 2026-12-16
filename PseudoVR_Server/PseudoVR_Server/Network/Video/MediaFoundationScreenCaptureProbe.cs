
using PseudoVR_Server.Network;
using PseudoVR_Server.Network.Video;
using SharpMediaFoundationInterop;
using SharpMediaFoundationInterop.Codecs;
using System.Diagnostics;

namespace PseudoVR_Server.Network.Capture
{
    /// <summary>
    /// Przechwytywanie ekranu, konwersja BGRA -> NV12,
    /// kodowanie H.264 oraz wysyłanie przez UDP.
    /// </summary>
    internal static class MediaFoundationScreenCaptureProbe
    {
        private const int TargetFps = 30;
        private const long FrameDuration = 10_000_000 / TargetFps;

        public static async Task Run(
            MonitorInfo monitor,
            UdpConnection udpServer,
            CancellationToken cancellationToken)
        {
            if (monitor == null)
                throw new ArgumentNullException(nameof(monitor));

            if (udpServer == null)
                throw new ArgumentNullException(nameof(udpServer));

            Console.WriteLine();
            Console.WriteLine("=== Continuous Screen Capture + H.264 + UDP ===");

            try
            {
                var screens = MediaDevices.GetScreens().ToArray();

                Console.WriteLine(
                    $"[SCREEN] Detected screens: {screens.Length}"
                );

                if (screens.Length == 0)
                {
                    Console.WriteLine("[SCREEN] No screens detected.");
                    return;
                }

                var screen = screens[0];

                using var capture = MediaDevices.CreateScreenCapture(
                    screen,
                    topDown: true
                );

                capture.Initialize();

                Console.WriteLine("[SCREEN] Capture initialized.");

                byte[] bgraBuffer = new byte[capture.OutputSize];

                var converterOptions = new ColorConverterOptions
                {
                    Width = (uint)monitor.Width,
                    Height = (uint)monitor.Height,
                    Matrix = ColorMatrix.Default,
                    FullRange = false,
                    TopDown = true
                };

                using var converter = MediaCodecs.CreateColorConverter(
                    MediaFormats.RGB32,
                    MediaFormats.NV12,
                    converterOptions
                );

                converter.Initialize();

                Console.WriteLine("[CONVERTER] Initialized.");

                byte[] nv12Buffer = new byte[converter.OutputSize];

                using var encoder = H264EncoderProbe.CreateEncoder(
                    monitor.Width,
                    monitor.Height
                );

                byte[] encoderBuffer = H264EncoderProbe.CreateInputBuffer(
                    monitor.Width,
                    (int)encoder.Height
                );

                byte[] outputBuffer = new byte[encoder.OutputSize];

                Console.WriteLine(
                    $"[ENCODER] Input buffer: {encoderBuffer.Length} bytes"
                );

                Console.WriteLine();
                Console.WriteLine("[PIPELINE] Processing started.");
                Console.WriteLine("[PIPELINE] Waiting for frames...");

                long lastTimestamp = -1;

                uint nextUnitId = 0;

                int capturedFrames = 0;
                int encodedFrames = 0;
                int outputUnits = 0;

                long totalOutputBytes = 0;
                long sentUnits = 0;
                long sentBytes = 0;

                double conversionTimeMs = 0;
                double encodingTimeMs = 0;

                var statisticsTimer = Stopwatch.StartNew();

                while (!cancellationToken.IsCancellationRequested)
                {
                    if (!capture.ReadSample(
                        bgraBuffer,
                        out long timestamp))
                    {
                        Thread.Sleep(1);
                        continue;
                    }

                    capturedFrames++;

                    if (timestamp <= lastTimestamp)
                    {
                        timestamp = lastTimestamp + FrameDuration;
                    }

                    lastTimestamp = timestamp;

                    // BGRA -> NV12.
                    long conversionStart = Stopwatch.GetTimestamp();

                    bool inputAccepted = converter.ProcessInput(
                        bgraBuffer,
                        timestamp
                    );

                    if (!inputAccepted)
                    {
                        Console.WriteLine("[CONVERTER] Input rejected.");
                        continue;
                    }

                    bool outputProduced = converter.ProcessOutput(
                        ref nv12Buffer,
                        out _
                    );

                    conversionTimeMs +=
                        Stopwatch.GetElapsedTime(conversionStart).TotalMilliseconds;

                    if (!outputProduced)
                        continue;

                    // Dopasowanie NV12 do wysokości wymaganej przez encoder.
                    H264EncoderProbe.PrepareInputFrame(
                        nv12Buffer,
                        monitor.Width,
                        monitor.Height,
                        (int)encoder.Height,
                        encoderBuffer
                    );

                    // Kodowanie H.264.
                    long encodingStart = Stopwatch.GetTimestamp();

                    List<byte[]> encodedData = H264EncoderProbe.EncodeFrame(
                        encoder,
                        encoderBuffer,
                        timestamp,
                        ref outputBuffer,
                        out bool frameAccepted
                    );

                    encodingTimeMs +=
                        Stopwatch.GetElapsedTime(encodingStart).TotalMilliseconds;

                    if (!frameAccepted)
                    {
                        Console.WriteLine("[ENCODER] Frame rejected.");
                        continue;
                    }

                    encodedFrames++;

                    outputUnits += encodedData.Count;

                    foreach (byte[] unit in encodedData)
                    {
                        totalOutputBytes += unit.Length;

                        // Nie wysyłamy obrazu, dopóki klient
                        // nie przejdzie uwierzytelnienia UDP.
                        if (!udpServer.IsClientAuthenticated)
                            continue;

                        uint unitId = nextUnitId++;

                        try
                        {
                            await udpServer.SendVideoFrameAsync(
                                unit,
                                unitId,
                                timestamp,
                                cancellationToken
                            );

                            sentUnits++;
                            sentBytes += unit.Length;
                        }
                        catch (InvalidOperationException)
                            when (!udpServer.IsClientAuthenticated)
                        {
                            // Klient rozłączył się w trakcie wysyłania.
                            break;
                        }
                    }

                    // Statystyki co około sekundę.
                    if (statisticsTimer.ElapsedMilliseconds >= 1000)
                    {
                        double elapsedSeconds =
                            statisticsTimer.Elapsed.TotalSeconds;

                        double captureFps =
                            capturedFrames / elapsedSeconds;

                        double encodeFps =
                            encodedFrames / elapsedSeconds;

                        double averageConversion =
                            capturedFrames > 0
                                ? conversionTimeMs / capturedFrames
                                : 0;

                        double averageEncoding =
                            encodedFrames > 0
                                ? encodingTimeMs / encodedFrames
                                : 0;

                        Console.WriteLine();
                        Console.WriteLine("=== Pipeline Statistics ===");

                        Console.WriteLine(
                            $"[CAPTURE] FPS: {captureFps:F1}"
                        );

                        Console.WriteLine(
                            $"[ENCODER] FPS: {encodeFps:F1}"
                        );

                        Console.WriteLine(
                            $"[CONVERTER] Average: {averageConversion:F2} ms"
                        );

                        Console.WriteLine(
                            $"[ENCODER] Average: {averageEncoding:F2} ms"
                        );

                        Console.WriteLine(
                            $"[ENCODER] Output units: {outputUnits}"
                        );

                        Console.WriteLine(
                            $"[ENCODER] Output data: {totalOutputBytes:N0} bytes"
                        );

                        Console.WriteLine(
                            $"[UDP] Sent units: {sentUnits}"
                        );

                        Console.WriteLine(
                            $"[UDP] Sent data: {sentBytes:N0} bytes"
                        );

                        capturedFrames = 0;
                        encodedFrames = 0;
                        outputUnits = 0;

                        totalOutputBytes = 0;
                        sentUnits = 0;
                        sentBytes = 0;

                        conversionTimeMs = 0;
                        encodingTimeMs = 0;

                        statisticsTimer.Restart();
                    }
                }

                Console.WriteLine();
                Console.WriteLine("[PIPELINE] Capture stopped.");
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                Console.WriteLine();
                Console.WriteLine("[PIPELINE] Cancellation requested.");
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine($"[CAPTURE / ENCODING ERROR] {ex}");
            }
        }
    }
}
