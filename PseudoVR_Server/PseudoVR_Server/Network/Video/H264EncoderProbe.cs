
using System;
using System.Collections.Generic;
using System.Linq;
using SharpMediaFoundationInterop;
using SharpMediaFoundationInterop.Codecs;

namespace PseudoVR_Server.Network.Video
{
    /// <summary>
    /// Zarządza encoderem H.264 i przekazuje mu kolejne klatki NV12.
    /// </summary>
    public static class H264EncoderProbe
    {
        private const int TargetFps = 30;
        private const int Bitrate = 2_000_000;
        private static int _diagnosticOutputsLogged;

        public static IMediaVideoEncoder CreateEncoder(
            int width,
            int height)
        {
            if (width <= 0 || height <= 0)
                throw new ArgumentException("Invalid encoder dimensions.");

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

            IMediaVideoEncoder encoder =
                MediaCodecs.CreateVideoEncoder(
                    VideoCodec.H264,
                    options
                );

            encoder.Initialize();

            Console.WriteLine("[ENCODER] Initialized.");
            Console.WriteLine($"[ENCODER] Width: {encoder.Width}");
            Console.WriteLine($"[ENCODER] Height: {encoder.Height}");
            Console.WriteLine($"[ENCODER] Output buffer size: {encoder.OutputSize}");

            foreach (var setting in encoder.UnappliedSettings)
            {
                Console.WriteLine(
                    $"[ENCODER] Unapplied setting: {setting}"
                );
            }

            return encoder;
        }

        public static byte[] CreateInputBuffer(
            int width,
            int targetHeight)
        {
            int ySize = checked(width * targetHeight);

            return new byte[
                checked(ySize + ySize / 2)
            ];
        }

        public static void PrepareInputFrame(
            byte[] source,
            int width,
            int sourceHeight,
            int targetHeight,
            byte[] destination)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));

            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            if (targetHeight < sourceHeight)
                throw new ArgumentException(
                    "Target height cannot be smaller than source height."
                );

            int sourceYSize = checked(width * sourceHeight);
            int targetYSize = checked(width * targetHeight);

            int expectedSourceSize =
                checked(sourceYSize + sourceYSize / 2);

            int expectedTargetSize =
                checked(targetYSize + targetYSize / 2);

            if (source.Length != expectedSourceSize)
                throw new ArgumentException("Invalid source NV12 size.");

            if (destination.Length != expectedTargetSize)
                throw new ArgumentException("Invalid destination NV12 size.");

            // Y plane: ograniczony zakres, czarna wartość luma = 16.
            Array.Fill(
                destination,
                (byte)16,
                0,
                targetYSize
            );

            Buffer.BlockCopy(
                source,
                0,
                destination,
                0,
                sourceYSize
            );

            // UV plane: neutralna chroma = 128.
            Array.Fill(
                destination,
                (byte)128,
                targetYSize,
                targetYSize / 2
            );

            Buffer.BlockCopy(
                source,
                sourceYSize,
                destination,
                targetYSize,
                sourceYSize / 2
            );
        }

        /// <summary>
        /// Przekazuje klatkę do encodera i zwraca wszystkie
        /// aktualnie dostępne jednostki danych H.264.
        /// </summary>
        public static List<byte[]> EncodeFrame(
            IMediaVideoEncoder encoder,
            byte[] inputBuffer,
            long timestamp,
            ref byte[] outputBuffer,
            out bool accepted)
        {
            var outputUnits = new List<byte[]>();

            accepted = encoder.ProcessInput(
                inputBuffer,
                timestamp
            );

            if (!accepted)
                return outputUnits;

            while (encoder.ProcessOutput(
                ref outputBuffer,
                out var outputLength))
            {
                int bytes = Convert.ToInt32(outputLength);

                if (bytes <= 0 || bytes > outputBuffer.Length)
                {
                    Console.WriteLine(
                        $"[ENCODER] Invalid output length: {bytes}"
                    );

                    break;
                }

                // Kopiujemy dane, zanim encoder nadpisze outputBuffer.
                byte[] encodedData = new byte[bytes];

                Buffer.BlockCopy(
                    outputBuffer,
                    0,
                    encodedData,
                    0,
                    bytes
                );

                outputUnits.Add(encodedData);

                if (_diagnosticOutputsLogged < 20)
                {
                    _diagnosticOutputsLogged++;
                    Console.WriteLine(
                        $"[ENCODER] Output sample #{_diagnosticOutputsLogged}: " +
                        $"{bytes} bytes; {DescribeH264Output(encodedData)}"
                    );
                }
            }

            return outputUnits;
        }

        private static string DescribeH264Output(byte[] data)
        {
            if (data == null || data.Length < 4)
                return "too short";

            int first = -1;
            var nalTypes = new List<int>();

            for (int i = 0; i <= data.Length - 4; i++)
            {
                int startLength = 0;
                if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
                    startLength = 3;
                else if (data[i] == 0 && data[i + 1] == 0 &&
                         data[i + 2] == 0 && data[i + 3] == 1)
                    startLength = 4;

                if (startLength == 0)
                    continue;

                int nalOffset = i + startLength;
                if (nalOffset >= data.Length)
                    continue;

                if (first < 0)
                    first = i;

                int type = data[nalOffset] & 0x1F;
                if (nalTypes.Count == 0 || nalTypes[nalTypes.Count - 1] != type)
                    nalTypes.Add(type);
            }

            string prefix = string.Join(
                " ",
                data.Take(Math.Min(8, data.Length)).Select(value => value.ToString("X2"))
            );

            if (first < 0)
                return $"no Annex-B start code; prefix={prefix}";

            return $"Annex-B; NAL types={string.Join(",", nalTypes)}; prefix={prefix}";
        }
    }
}
