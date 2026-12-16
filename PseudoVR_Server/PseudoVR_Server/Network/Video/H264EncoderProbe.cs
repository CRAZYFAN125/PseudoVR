
using System;
using SharpMediaFoundationInterop;
using SharpMediaFoundationInterop.Codecs;

namespace PseudoVR_Server.Network.Video
{
    /// <summary>
    /// Diagnostyczny test kodowania obrazu NV12 do H.264.
    /// Wysyła tę samą klatkę 30 razy, aby sprawdzić,
    /// czy encoder rozpocznie generowanie danych wyjściowych.
    /// </summary>
    public static class H264EncoderProbe
    {
        private const int TargetFps = 30;
        private const int TestFrameCount = 30;
        private const int Bitrate = 2_000_000;

        // Czas trwania jednej klatki w jednostkach 100 ns.
        private const long FrameDuration = 10_000_000 / TargetFps;

        /// <summary>
        /// Inicjalizuje encoder H.264, dostosowuje bufor NV12
        /// do jego wymagań i wysyła serię testowych klatek.
        /// </summary>
        /// <param name="nv12Buffer">Dane obrazu w formacie NV12.</param>
        /// <param name="width">Szerokość obrazu.</param>
        /// <param name="height">Wysokość obrazu.</param>
        /// <param name="timestamp">Timestamp pierwszej klatki.</param>
        public static void EncodeTestFrames(
            byte[] nv12Buffer,
            int width,
            int height,
            long timestamp)
        {
            if (nv12Buffer == null)
                throw new ArgumentNullException(nameof(nv12Buffer));

            if (width <= 0 || height <= 0)
            {
                Console.WriteLine("[ENCODER] Invalid frame dimensions.");
                return;
            }

            if ((width & 1) != 0 || (height & 1) != 0)
            {
                Console.WriteLine("[ENCODER] NV12 requires even dimensions.");
                return;
            }

            int expectedSize;

            try
            {
                expectedSize = checked(width * height * 3 / 2);
            }
            catch (OverflowException)
            {
                Console.WriteLine("[ENCODER] Frame dimensions are too large.");
                return;
            }

            if (nv12Buffer.Length != expectedSize)
            {
                Console.WriteLine("[ENCODER] Invalid NV12 buffer size.");
                Console.WriteLine($"[ENCODER] Actual: {nv12Buffer.Length}");
                Console.WriteLine($"[ENCODER] Expected: {expectedSize}");
                return;
            }

            Console.WriteLine();
            Console.WriteLine("=== H.264 Encoder Test ===");
            Console.WriteLine($"[ENCODER] Source dimensions: {width}x{height}");
            Console.WriteLine($"[ENCODER] Source NV12 size: {nv12Buffer.Length} bytes");
            Console.WriteLine($"[ENCODER] Test frames: {TestFrameCount}");

            var options = new VideoEncoderOptions
            {
                Width = (uint)width,
                Height = (uint)height,
                FpsNom = TargetFps,
                FpsDenom = 1,
                Bitrate = Bitrate,
                RateControl = RateControlMode.Default,
                KeyFrameInterval = 0
            };

            try
            {
                using var encoder =
                    MediaCodecs.CreateVideoEncoder(VideoCodec.H264, options);

                encoder.Initialize();

                Console.WriteLine("[ENCODER] Initialized.");
                Console.WriteLine($"[ENCODER] Width: {encoder.Width}");
                Console.WriteLine($"[ENCODER] Height: {encoder.Height}");
                Console.WriteLine(
                    $"[ENCODER] Required input size: {encoder.Width * encoder.Height * 3 / 2}"
                );

                foreach (var setting in encoder.UnappliedSettings)
                {
                    Console.WriteLine(
                        $"[ENCODER] Unapplied setting: {setting}"
                    );
                }

                // Dopasowanie bufora NV12 do wyrównanej wysokości encodera.
                byte[] encoderBuffer = PadNv12(
                    nv12Buffer,
                    width,
                    height,
                    (int)encoder.Height
                );

                Console.WriteLine(
                    $"[ENCODER] Prepared buffer: {encoderBuffer.Length} bytes"
                );

                byte[] outputBuffer = new byte[encoder.OutputSize];

                int outputUnits = 0;
                int totalOutputBytes = 0;

                // Wysyłanie kolejnych klatek i odbieranie dostępnego wyjścia.
                for (int i = 0; i < TestFrameCount; i++)
                {
                    long frameTimestamp =
                        timestamp + (i * FrameDuration);

                    bool accepted = encoder.ProcessInput(
                        encoderBuffer,
                        frameTimestamp
                    );

                    if (!accepted)
                    {
                        Console.WriteLine(
                            $"[ENCODER] Frame {i + 1} rejected."
                        );

                        break;
                    }

                    Console.WriteLine(
                        $"[ENCODER] Frame {i + 1}/{TestFrameCount} accepted."
                    );

                    DrainEncoderOutput(
                        encoder,
                        ref outputBuffer,
                        ref outputUnits,
                        ref totalOutputBytes
                    );
                }

                Console.WriteLine();
                Console.WriteLine("=== H.264 Test Results ===");
                Console.WriteLine($"[ENCODER] Output units: {outputUnits}");
                Console.WriteLine(
                    $"[ENCODER] Total encoded bytes: {totalOutputBytes}"
                );

                if (outputUnits == 0)
                {
                    Console.WriteLine(
                        "[ENCODER] No output received during the test."
                    );
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine(
                    $"[ENCODER] Exception: {ex.GetType().Name}: {ex.Message}"
                );
            }
        }

        /// <summary>
        /// Dopasowuje wysokość obrazu NV12 do wymiarów wymaganych
        /// przez encoder. Brakujące wiersze Y uzupełnia czernią,
        /// a brakujące wiersze UV neutralną chromą.
        /// </summary>
        private static byte[] PadNv12(
            byte[] source,
            int width,
            int sourceHeight,
            int targetHeight)
        {
            int sourceYSize = checked(width * sourceHeight);
            int targetYSize = checked(width * targetHeight);

            if (targetHeight < sourceHeight)
                throw new ArgumentException(
                    "Target height cannot be smaller than source height."
                );

            byte[] result = new byte[
                checked(targetYSize + targetYSize / 2)
            ];

            // Płaszczyzna Y: domyślnie czarny obraz.
            Array.Fill(result, (byte)16, 0, targetYSize);

            // Kopiowanie oryginalnej płaszczyzny Y.
            Buffer.BlockCopy(
                source,
                0,
                result,
                0,
                sourceYSize
            );

            // Płaszczyzna UV: domyślnie neutralna chroma.
            Array.Fill(
                result,
                (byte)128,
                targetYSize,
                targetYSize / 2
            );

            // Kopiowanie oryginalnej płaszczyzny UV.
            Buffer.BlockCopy(
                source,
                sourceYSize,
                result,
                targetYSize,
                sourceYSize / 2
            );

            return result;
        }

        /// <summary>
        /// Odbiera wszystkie aktualnie dostępne jednostki wyjściowe
        /// z encodera i zlicza liczbę pakietów oraz bajtów.
        /// </summary>
        private static void DrainEncoderOutput(
             IMediaVideoEncoder encoder,
             ref byte[] outputBuffer,
             ref int outputUnits,
             ref int totalOutputBytes)
        {
            while (encoder.ProcessOutput(
                ref outputBuffer,
                out var outputLength))
            {
                int outputBytes = Convert.ToInt32(outputLength);

                if (outputBytes <= 0 ||
                    outputBytes > outputBuffer.Length)
                {
                    Console.WriteLine(
                        $"[ENCODER] Invalid output length: {outputBytes}"
                    );

                    break;
                }

                outputUnits++;
                totalOutputBytes = checked(
                    totalOutputBytes + outputBytes
                );

                Console.WriteLine(
                    $"[ENCODER] Output #{outputUnits}: {outputBytes} bytes"
                );

                int previewLength = Math.Min(outputBytes, 16);

                Console.WriteLine(
                    $"[ENCODER] H.264 data: " +
                    BitConverter.ToString(
                        outputBuffer,
                        0,
                        previewLength
                    )
                );
            }
        }
    }
}
