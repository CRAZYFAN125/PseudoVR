
using SharpMediaFoundationInterop;
using SharpMediaFoundationInterop.Codecs;
using System;

namespace PseudoVR_Server.Network.Video
{
    internal static class H264EncoderProbe
    {
        public static void Run()
        {
            Console.WriteLine();
            Console.WriteLine("=== H.264 Encoder Test ===");

            try
            {
                // Sprawdzamy dostępność kodowania H.264.
                bool canEncode = MediaCodecs.CanEncode(
                    VideoCodec.H264
                );

                Console.WriteLine(
                    $"H.264 encoding available: {canEncode}"
                );

                if (!canEncode)
                {
                    Console.WriteLine(
                        "[ENCODER] H.264 encoding is unavailable."
                    );

                    return;
                }

                // Początkowa konfiguracja testowa.
                var options = new VideoEncoderOptions
                {
                    Width = 1920,
                    Height = 1080,

                    FpsNom = 15,
                    FpsDenom = 1,

                    Bitrate = 3_000_000,

                    RateControl =
                        RateControlMode.ConstantBitrate,

                    LowLatency = true,

                    KeyFrameInterval = 30
                };

                Console.WriteLine(
                    "[ENCODER] Creating H.264 encoder..."
                );

                using var encoder =
                    MediaCodecs.CreateVideoEncoder(
                        VideoCodec.H264,
                        options
                    );

                // Inicjalizacja Media Foundation.
                encoder.Initialize();

                Console.WriteLine(
                    "[ENCODER] Initialization successful!"
                );

                Console.WriteLine(
                    $"Output buffer size: {encoder.OutputSize} bytes"
                );

                // Ustawienia, których enkoder nie zaakceptował.
                foreach (var setting in encoder.UnappliedSettings)
                {
                    Console.WriteLine(
                        $"[ENCODER] Unapplied setting: {setting}"
                    );
                }

                Console.WriteLine(
                    "[ENCODER] Test completed."
                );
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"[ENCODER ERROR] {ex}"
                );
            }

            Console.WriteLine();
        }
    }
}
