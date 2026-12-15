using Windows.Foundation;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PseudoVR_Server.Network.Capture
{
    internal static class MonitorCaptureTest
    {
        public static async Task<string> CaptureOnePngAsync(
            MonitorInfo monitor)
        {
            if (monitor == null)
                throw new ArgumentNullException(nameof(monitor));

            // Tworzymy urządzenie Direct3D 11.
            using var d3dDevice = D3D11CaptureDevice.Create();

            // Tworzymy obiekt reprezentujący wybrany monitor.
            var captureItem = MonitorCapture.CreateItemForMonitor(monitor);

            // Tworzymy pulę dwóch buforów na przechwycone klatki.
            using var framePool =
                Direct3D11CaptureFramePool.CreateFreeThreaded(
                    d3dDevice.WinRTDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    2,
                    captureItem.Size
                );

            using var captureSession =
                framePool.CreateCaptureSession(captureItem);

            var frameSource = new TaskCompletionSource<SoftwareBitmap>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );

            int frameClaimed = 0;

            // Obsługa nadejścia pierwszej klatki.
            TypedEventHandler<Direct3D11CaptureFramePool, object>
                frameHandler = async (sender, args) =>
                {
                    // Przetwarzamy tylko jedną klatkę.
                    if (Interlocked.Exchange(ref frameClaimed, 1) != 0)
                        return;

                    try
                    {
                        using var frame = sender.TryGetNextFrame();

                        if (frame == null)
                        {
                            Interlocked.Exchange(ref frameClaimed, 0);
                            return;
                        }

                        Console.WriteLine(
                            $"[CAPTURE] Frame received: " +
                            $"{frame.ContentSize.Width}x" +
                            $"{frame.ContentSize.Height}"
                        );

                        // Kopiujemy powierzchnię Direct3D do SoftwareBitmap.
                        SoftwareBitmap bitmap =
                            await SoftwareBitmap.CreateCopyFromSurfaceAsync(
                                frame.Surface
                            );

                        if (!frameSource.TrySetResult(bitmap))
                            bitmap.Dispose();
                    }
                    catch (Exception ex)
                    {
                        frameSource.TrySetException(ex);
                    }
                };

            framePool.FrameArrived += frameHandler;

            try
            {
                Console.WriteLine("[CAPTURE] Starting capture...");

                captureSession.StartCapture();

                // Czekamy maksymalnie 15 sekund na pierwszą klatkę.
                using SoftwareBitmap bitmap =
                    await frameSource.Task.WaitAsync(
                        TimeSpan.FromSeconds(15)
                    );

                Console.WriteLine(
                    $"[CAPTURE] Bitmap: " +
                    $"{bitmap.PixelWidth}x{bitmap.PixelHeight}"
                );

                // Folder Obrazy/PseudoVR.
                string picturesPath =
                    Environment.GetFolderPath(
                        Environment.SpecialFolder.MyPictures
                    );

                if (string.IsNullOrWhiteSpace(picturesPath))
                {
                    picturesPath =
                        Environment.GetFolderPath(
                            Environment.SpecialFolder.UserProfile
                        );
                }

                string outputDirectory =
                    Path.Combine(picturesPath, "PseudoVR");

                Directory.CreateDirectory(outputDirectory);

                string outputPath =
                    Path.Combine(outputDirectory, "capture-test.png");

                await SavePngAsync(bitmap, outputPath);

                Console.WriteLine(
                    $"[CAPTURE] PNG saved: {outputPath}"
                );

                return outputPath;
            }
            finally
            {
                framePool.FrameArrived -= frameHandler;
            }
        }

        private static async Task SavePngAsync(
            SoftwareBitmap bitmap,
            string outputPath)
        {
            using var stream = new InMemoryRandomAccessStream();

            // Tworzymy enkoder PNG.
            var encoder = await BitmapEncoder.CreateAsync(
                BitmapEncoder.PngEncoderId,
                stream
            );

            encoder.SetSoftwareBitmap(bitmap);

            await encoder.FlushAsync();

            // Pobieramy zakodowane bajty.
            stream.Seek(0);

            ulong streamSize = stream.Size;

            if (streamSize == 0 || streamSize > int.MaxValue)
            {
                throw new InvalidOperationException(
                    $"Invalid PNG size: {streamSize}"
                );
            }

            byte[] imageData = new byte[(int)streamSize];

            using var reader = new DataReader(
                stream.GetInputStreamAt(0)
            );

            await reader.LoadAsync((uint)imageData.Length);
            reader.ReadBytes(imageData);

            // Zapisujemy gotowy PNG.
            await File.WriteAllBytesAsync(
                outputPath,
                imageData
            );
        }
    }
}
