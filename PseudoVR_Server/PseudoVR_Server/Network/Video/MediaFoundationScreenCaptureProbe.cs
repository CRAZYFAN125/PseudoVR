
using PseudoVR_Server.Network.Video;
using SharpMediaFoundationInterop;
using SharpMediaFoundationInterop.Codecs;
using System.Diagnostics;

namespace PseudoVR_Server.Network.Capture
{
    internal static class MediaFoundationScreenCaptureProbe
    {
        public static void Run(MonitorInfo monitor)
        {
            if (monitor == null)
                throw new ArgumentNullException(nameof(monitor));

            Console.WriteLine();
            Console.WriteLine("=== Media Foundation Capture + Conversion ===");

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

                using (var capture =
                    MediaDevices.CreateScreenCapture(
                        screen,
                        topDown: true))
                {
                    capture.Initialize();

                    Console.WriteLine(
                        "[SCREEN] Capture initialized."
                    );

                    byte[] bgraBuffer =
                        new byte[capture.OutputSize];

                    bool frameReceived = false;
                    long timestamp = 0;

                    var stopwatch = Stopwatch.StartNew();

                    Console.WriteLine(
                        "[SCREEN] Waiting for a changed frame..."
                    );

                    while (stopwatch.ElapsedMilliseconds < 10000)
                    {
                        if (capture.ReadSample(
                            bgraBuffer,
                            out timestamp))
                        {
                            frameReceived = true;
                            break;
                        }

                        Thread.Sleep(10);
                    }

                    if (!frameReceived)
                    {
                        Console.WriteLine(
                            "[SCREEN] No frame received."
                        );

                        return;
                    }

                    Console.WriteLine(
                        $"[SCREEN] BGRA received: {bgraBuffer.Length} bytes"
                    );

                    // Konfiguracja konwersji BGRA -> NV12.
                    var converterOptions = new ColorConverterOptions
                    {
                        Width = (uint)monitor.Width,
                        Height = (uint)monitor.Height,

                        Matrix = ColorMatrix.Default,
                        FullRange = false,
                        TopDown = true
                    };

                    using (var converter =
                        MediaCodecs.CreateColorConverter(
                            MediaFormats.RGB32,
                            MediaFormats.NV12,
                            converterOptions))
                    {
                        converter.Initialize();

                        Console.WriteLine(
                            "[CONVERTER] Initialized."
                        );

                        byte[] nv12Buffer =
                            new byte[converter.OutputSize];

                        // Przekazujemy rzeczywistą klatkę monitora.
                        bool accepted = converter.ProcessInput(
                            bgraBuffer,
                            timestamp
                        );

                        Console.WriteLine(
                            $"[CONVERTER] Input accepted: {accepted}"
                        );

                        if (!accepted)
                        {
                            Console.WriteLine(
                                "[CONVERTER] Input rejected."
                            );

                            return;
                        }

                        bool produced = converter.ProcessOutput(
                            ref nv12Buffer,
                            out _
                        );

                        Console.WriteLine(
                            $"[CONVERTER] Output produced: {produced}"
                        );

                        if (!produced)
                        {
                            Console.WriteLine(
                                "[CONVERTER] No NV12 output."
                            );

                            return;
                        }

                        Console.WriteLine(
                            $"[CONVERTER] NV12 size: {nv12Buffer.Length} bytes"
                        );

                        Console.WriteLine(
                            "[SUCCESS] BGRA -> NV12 conversion completed."
                        );
                        H264EncoderProbe.EncodeTestFrames(
                            nv12Buffer,
                            monitor.Width,
                            monitor.Height,
                            timestamp
                            //0
                        );
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine();
                Console.WriteLine(
                    $"[CAPTURE / CONVERSION ERROR] {ex}"
                );
            }

            Console.WriteLine();
        }
    }
}
