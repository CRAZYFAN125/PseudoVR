using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

#if UNITY_ANDROID && !UNITY_EDITOR
using System.Threading;
#endif

namespace PseudoVR.Client.Network
{
    /// <summary>
    /// Android H.264 decoder using MediaCodec.
    /// Input samples are Annex-B access units received from the UDP reassembler.
    /// Decoded YUV_420_888 images are converted to RGBA and displayed by RawImage.
    /// </summary>
    public sealed class H264Decoder : MonoBehaviour
    {
        [Header("Video")]
        [SerializeField] private int fallbackWidth = 1920;
        [SerializeField] private int fallbackHeight = 1088;
        [SerializeField] private int maxSamplesPerUpdate = 4;

        private sealed class EncodedSample
        {
            public uint Id;
            public long Timestamp100Ns;
            public byte[] Data;
        }

        private readonly ConcurrentQueue<EncodedSample> _samples =
            new ConcurrentQueue<EncodedSample>();

        private byte[] _sps;
        private byte[] _pps;
        private bool _warnedUnsupportedPlatform;
        private bool _warnedMissingDisplay;
        private RawImage _leftRawImage;
        private RawImage _rightRawImage;
        private bool _splitSbsTexture;
        private int _diagnosticUnitsSeen;
        private bool _warnedMissingConfiguration;
        private bool _loggedFirstQueuedInput;
        private bool _loggedFirstDecodedImage;
        private bool _warnedInputQueueFull;
        private readonly List<EncodedSample> _startupSamples = new List<EncodedSample>();
        private const int MaxStartupSamples = 30;
        private bool _startedOnIdr;
        private int _transportConnected;
        private int _packetError;
        private bool _wasTransportConnected;

#if UNITY_ANDROID && !UNITY_EDITOR
        private const string MimeType = "video/avc";
        private const int ColorFormatYuv420Flexible = 0x7F420888;
        private const int InfoTryAgainLater = -1;
        private const int InfoOutputFormatChanged = -2;
        private const int InfoOutputBuffersChanged = -3;

        private AndroidJavaObject _codec;
        private AndroidJavaObject _bufferInfo;
        private Texture2D _texture;
        private bool _decoderStarted;
        private bool _loggedOutputFormat;
        private int _textureWidth;
        private int _textureHeight;
#endif

        /// <summary>
        /// Safe to call from the UDP receive thread. Unity and MediaCodec work
        /// is performed later by Update() on Unity's main thread.
        /// </summary>
        public void EnqueueSample(uint id, long timestamp100Ns, byte[] data)
        {
            if (data == null || data.Length == 0)
                return;

            _samples.Enqueue(new EncodedSample
            {
                Id = id,
                Timestamp100Ns = timestamp100Ns,
                Data = data
            });
        }

        /// <summary>
        /// Assigns the RawImage that belongs to the UI created in the Unity scene.
        /// The target may be inside an inactive panel; it will receive the texture
        /// as soon as the first decoded frame is available.
        /// </summary>
        public void SetDisplayTargets(RawImage left, RawImage right, bool sourceIsSideBySide)
        {
            _leftRawImage = left;
            _rightRawImage = right;
            _splitSbsTexture = sourceIsSideBySide && right != null;

            ConfigureDisplayTarget(_leftRawImage, GetLeftUvRect());
            ConfigureDisplayTarget(_rightRawImage, GetRightUvRect());
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_texture != null) AssignTextureToDisplays();
#endif
        }

        private Rect GetLeftUvRect()
        {
            return _splitSbsTexture
                ? new Rect(0f, 0f, 0.5f, 1f)
                : new Rect(0f, 0f, 1f, 1f);
        }

        private Rect GetRightUvRect()
        {
            return _splitSbsTexture
                ? new Rect(0.5f, 0f, 0.5f, 1f)
                : new Rect(0f, 0f, 1f, 1f);
        }

        public void SetTransportConnected(bool connected)
        {
            System.Threading.Interlocked.Exchange(ref _transportConnected, connected ? 1 : 0);
            if (!connected)
                System.Threading.Interlocked.Exchange(ref _packetError, 0);
        }

        public void NotifyInvalidPacket()
        {
            System.Threading.Interlocked.Exchange(ref _packetError, 1);
        }

        private static void ConfigureDisplayTarget(RawImage target, Rect uvRect)
        {
            if (target == null) return;
            target.raycastTarget = false;
            target.uvRect = uvRect;
            target.color = Color.white;
        }

        private void SetDisplayColor(Color color)
        {
            if (_leftRawImage != null) _leftRawImage.color = color;
            if (_rightRawImage != null) _rightRawImage.color = color;
        }

        private void Update()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            int transportState =
                System.Threading.Interlocked.CompareExchange(ref _transportConnected, 0, 0);

            if (_wasTransportConnected && transportState == 0)
                ResetVideoState();

            _wasTransportConnected = transportState != 0;

            if (System.Threading.Interlocked.Exchange(ref _packetError, 0) != 0)
                SetDisplayColor(new Color(120f / 255f, 0f, 0f, 1f));

            if (transportState == 0 && _samples.IsEmpty)
                SetDisplayColor(Color.white);

            if (!_startedOnIdr)
                ProcessSamplesUntilConfiguration();
            else
            {
                int processed = 0;
                while (processed < maxSamplesPerUpdate &&
                       _samples.TryDequeue(out EncodedSample sample))
                {
                    processed++;
                    ProcessEncodedSample(sample);
                }
            }

            if (_decoderStarted)
                DrainDecoderOutput();
#else
            if (!_warnedUnsupportedPlatform && !_samples.IsEmpty)
            {
                _warnedUnsupportedPlatform = true;
                Debug.LogWarning(
                    "[VIDEO] H264Decoder currently requires an Android device. " +
                    "The Windows Editor build does not decode video."
                );
            }

            while (_samples.TryDequeue(out _))
            {
            }
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void ResetVideoState()
        {
            ReleaseDecoder();
            _sps = null;
            _pps = null;
            _startupSamples.Clear();
            _startedOnIdr = false;
            _diagnosticUnitsSeen = 0;
            _warnedMissingConfiguration = false;
            _loggedFirstQueuedInput = false;
            _loggedFirstDecodedImage = false;
            _warnedInputQueueFull = false;
            _loggedOutputFormat = false;

            while (_samples.TryDequeue(out _))
            {
            }

            if (_leftRawImage != null)
                _leftRawImage.texture = null;
            if (_rightRawImage != null)
                _rightRawImage.texture = null;

            if (_texture != null)
            {
                Destroy(_texture);
                _texture = null;
            }

            _textureWidth = 0;
            _textureHeight = 0;
            SetDisplayColor(Color.white);
        }

        private void ProcessSamplesUntilConfiguration()
        {
            int processed = 0;
            while (processed < maxSamplesPerUpdate &&
                   _samples.TryDequeue(out EncodedSample sample))
            {
                processed++;
                SetDisplayColor(new Color(0.78f, 0.55f, 0f, 1f));
                List<byte[]> nals = ExtractAnnexBNals(sample.Data);
                _diagnosticUnitsSeen++;

                if (_diagnosticUnitsSeen <= 20)
                    Debug.Log($"[VIDEO] Unit {sample.Id}: {sample.Data.Length} bytes; " +
                              $"prefix={DescribePrefix(sample.Data)}; NAL types={DescribeNalTypes(nals)}");

                if (nals.Count == 0)
                {
                    SetDisplayColor(new Color(120f / 255f, 0f, 0f, 1f));
                    Debug.LogWarning($"[VIDEO] Unit {sample.Id} has no Annex-B NAL start codes. " +
                                     $"First bytes: {DescribePrefix(sample.Data)}");
                    continue;
                }

                for (int i = 0; i < nals.Count; i++)
                {
                    int type = GetNalType(nals[i]);
                    if (type == 7) _sps = nals[i];
                    else if (type == 8) _pps = nals[i];
                }

                _startupSamples.Add(sample);
                if (_startupSamples.Count > MaxStartupSamples)
                    _startupSamples.RemoveAt(0);

                if ((_sps == null || _pps == null) &&
                    _diagnosticUnitsSeen >= 12 && !_warnedMissingConfiguration)
                {
                    _warnedMissingConfiguration = true;
                    Debug.LogWarning("[VIDEO] SPS/PPS not found in first 12 units; continuing search.");
                }

                if (!_decoderStarted && _sps != null && _pps != null)
                {
                    if (!StartDecoder())
                    {
                        SetDisplayColor(new Color(120f / 255f, 0f, 0f, 1f));
                        Debug.LogError("[VIDEO] Could not initialize MediaCodec.");
                        return;
                    }
                    SetDisplayColor(Color.green);
                    Debug.Log("[VIDEO] SPS/PPS accepted; waiting for IDR.");
                }

                if (_decoderStarted)
                {
                    int idrIndex = FindFirstIdrSample();
                    if (idrIndex >= 0)
                    {
                        for (int i = idrIndex; i < _startupSamples.Count; i++)
                            ProcessNals(_startupSamples[i], ExtractAnnexBNals(_startupSamples[i].Data));

                        _startupSamples.Clear();
                        _startedOnIdr = true;
                        SetDisplayColor(Color.green);
                        Debug.Log("[VIDEO] Initial IDR submitted; waiting for decoded output.");
                        break;
                    }
                }
            }
        }

        private int FindFirstIdrSample()
        {
            for (int i = 0; i < _startupSamples.Count; i++)
            {
                List<byte[]> nals = ExtractAnnexBNals(_startupSamples[i].Data);
                for (int n = 0; n < nals.Count; n++)
                    if (GetNalType(nals[n]) == 5) return i;
            }
            return -1;
        }

        private static string DescribePrefix(byte[] data)
        {
            if (data == null || data.Length == 0) return "empty";
            int count = Math.Min(8, data.Length);
            string[] values = new string[count];
            for (int i = 0; i < count; i++) values[i] = data[i].ToString("X2");
            return string.Join(" ", values);
        }

        private void ProcessEncodedSample(EncodedSample sample)
        {
            List<byte[]> nals = ExtractAnnexBNals(sample.Data);

            if (nals.Count == 0)
            {
                SetDisplayColor(new Color(120f / 255f, 0f, 0f, 1f));
                Debug.LogWarning($"[VIDEO] Unit {sample.Id} does not contain Annex-B NAL start codes. " +
                                 $"First bytes: {DescribePrefix(sample.Data)}");
                return;
            }

            for (int i = 0; i < nals.Count; i++)
            {
                int type = GetNalType(nals[i]);

                if (type == 7)
                    _sps = nals[i];
                else if (type == 8)
                    _pps = nals[i];
            }

            if (!_decoderStarted && _sps != null && _pps != null)
            {
                if (!StartDecoder())
                    return;
            }

            if (_decoderStarted)
                ProcessNals(sample, nals);
        }

        private void ProcessNals(EncodedSample sample, List<byte[]> nals)
        {
            int totalLength = 0;

            for (int i = 0; i < nals.Count; i++)
            {
                int type = GetNalType(nals[i]);

                // SPS/PPS are supplied through MediaFormat CSD.
                if (type == 7 || type == 8)
                    continue;

                totalLength += 4 + nals[i].Length;
            }

            if (totalLength == 0)
                return;

            byte[] accessUnit = new byte[totalLength];
            int offset = 0;

            for (int i = 0; i < nals.Count; i++)
            {
                byte[] nal = nals[i];
                int type = GetNalType(nal);

                if (type == 7 || type == 8)
                    continue;

                accessUnit[offset++] = 0;
                accessUnit[offset++] = 0;
                accessUnit[offset++] = 0;
                accessUnit[offset++] = 1;

                Buffer.BlockCopy(nal, 0, accessUnit, offset, nal.Length);
                offset += nal.Length;
            }

            QueueDecoderInput(accessUnit, sample.Timestamp100Ns);
        }

        private bool StartDecoder()
        {
            if (_decoderStarted)
                return true;

            AndroidJavaObject format = null;
            AndroidJavaClass codecClass = null;
            AndroidJavaClass formatClass = null;
            AndroidJavaClass byteBufferClass = null;
            AndroidJavaObject spsBuffer = null;
            AndroidJavaObject ppsBuffer = null;

            try
            {
                codecClass = new AndroidJavaClass("android.media.MediaCodec");
                formatClass = new AndroidJavaClass("android.media.MediaFormat");
                byteBufferClass = new AndroidJavaClass("java.nio.ByteBuffer");

                format = formatClass.CallStatic<AndroidJavaObject>(
                    "createVideoFormat",
                    MimeType,
                    fallbackWidth,
                    fallbackHeight
                );

                format.Call(
                    "setInteger",
                    "color-format",
                    ColorFormatYuv420Flexible
                );

                spsBuffer = byteBufferClass.CallStatic<AndroidJavaObject>(
                    "wrap",
                    ToJavaByteArray(AddAnnexBStartCode(_sps))
                );

                ppsBuffer = byteBufferClass.CallStatic<AndroidJavaObject>(
                    "wrap",
                    ToJavaByteArray(AddAnnexBStartCode(_pps))
                );

                format.Call("setByteBuffer", "csd-0", spsBuffer);
                format.Call("setByteBuffer", "csd-1", ppsBuffer);

                _codec = codecClass.CallStatic<AndroidJavaObject>(
                    "createDecoderByType",
                    MimeType
                );

                _codec.Call(
                    "configure",
                    format,
                    null,
                    null,
                    0
                );

                _codec.Call("start");

                _bufferInfo = new AndroidJavaObject(
                    "android.media.MediaCodec$BufferInfo"
                );

                _decoderStarted = true;

                Debug.Log(
                    $"[VIDEO] MediaCodec started ({fallbackWidth}x{fallbackHeight})."
                );

                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[VIDEO] MediaCodec initialization failed: {ex}");
                ReleaseDecoder();
                return false;
            }
            finally
            {
                spsBuffer?.Dispose();
                ppsBuffer?.Dispose();
                format?.Dispose();
                codecClass?.Dispose();
                formatClass?.Dispose();
                byteBufferClass?.Dispose();
            }
        }

        private void QueueDecoderInput(byte[] accessUnit, long timestamp100Ns)
        {
            if (_codec == null)
                return;

            int inputIndex;

            try
            {
                inputIndex = _codec.Call<int>("dequeueInputBuffer", 0L);

                if (inputIndex < 0)
                {
                    // Input queue is temporarily full. Drop this real-time sample
                    // instead of blocking the Unity main thread.
                    if (!_warnedInputQueueFull)
                    {
                        _warnedInputQueueFull = true;
                        Debug.LogWarning(
                            "[VIDEO] MediaCodec input queue is full; encoded sample dropped."
                        );
                    }
                    return;
                }

                AndroidJavaObject inputBuffer =
                    _codec.Call<AndroidJavaObject>("getInputBuffer", inputIndex);

                if (inputBuffer == null)
                {
                    _codec.Call(
                        "queueInputBuffer",
                        inputIndex,
                        0,
                        0,
                        Math.Max(0L, timestamp100Ns / 10),
                        0
                    );
                    return;
                }

                // MediaCodec returns a cleared input buffer with position 0.
                // Do not call clear() as a void JNI method: ByteBuffer.clear()
                // returns a ByteBuffer object.
                int capacity = inputBuffer.Call<int>("capacity");

                if (accessUnit.Length > capacity)
                {
                    inputBuffer.Dispose();

                    _codec.Call(
                        "queueInputBuffer",
                        inputIndex,
                        0,
                        0,
                        Math.Max(0L, timestamp100Ns / 10),
                        0
                    );

                    Debug.LogWarning(
                        $"[VIDEO] H.264 sample too large for MediaCodec input buffer " +
                        $"({accessUnit.Length} > {capacity})."
                    );
                    return;
                }

                AndroidJavaObject writtenBuffer = null;
                try
                {
                    writtenBuffer = inputBuffer.Call<AndroidJavaObject>(
                        "put",
                        ToJavaByteArray(accessUnit)
                    );
                }
                finally
                {
                    writtenBuffer?.Dispose();
                    inputBuffer.Dispose();
                }

                // Media Foundation timestamps are in 100 ns units;
                // MediaCodec expects microseconds.
                long presentationTimeUs = Math.Max(0L, timestamp100Ns / 10);

                _codec.Call(
                    "queueInputBuffer",
                    inputIndex,
                    0,
                    accessUnit.Length,
                    presentationTimeUs,
                    0
                );

                if (!_loggedFirstQueuedInput)
                {
                    _loggedFirstQueuedInput = true;
                    Debug.Log(
                        $"[VIDEO] First H.264 input queued: {accessUnit.Length} bytes, " +
                        $"PTS={presentationTimeUs} us."
                    );
                }
            }
            catch (Exception ex)
            {
                SetDisplayColor(new Color(120f / 255f, 0f, 0f, 1f));
                Debug.LogError($"[VIDEO] Failed to queue H.264 input: {ex.Message}");
            }
        }

        private void DrainDecoderOutput()
        {
            if (_codec == null || _bufferInfo == null)
                return;

            for (int i = 0; i < 4; i++)
            {
                int outputIndex;

                try
                {
                    outputIndex = _codec.Call<int>(
                        "dequeueOutputBuffer",
                        _bufferInfo,
                        0L
                    );
                }
                catch (Exception ex)
                {
                    SetDisplayColor(new Color(120f / 255f, 0f, 0f, 1f));
                    Debug.LogError($"[VIDEO] MediaCodec output error: {ex.Message}");
                    return;
                }

                if (outputIndex == InfoTryAgainLater)
                    break;

                if (outputIndex == InfoOutputFormatChanged)
                {
                    if (!_loggedOutputFormat)
                    {
                        _loggedOutputFormat = true;
                        AndroidJavaObject outputFormat = null;
                        try
                        {
                            outputFormat = _codec.Call<AndroidJavaObject>("getOutputFormat");
                            Debug.Log("[VIDEO] MediaCodec output format: " + outputFormat);
                        }
                        finally
                        {
                            outputFormat?.Dispose();
                        }
                    }

                    continue;
                }

                if (outputIndex == InfoOutputBuffersChanged)
                    continue;

                if (outputIndex < 0)
                    break;

                AndroidJavaObject image = null;

                try
                {
                    int size = _bufferInfo.Get<int>("size");

                    if (size > 0)
                    {
                        image = _codec.Call<AndroidJavaObject>(
                            "getOutputImage",
                            outputIndex
                        );

                        if (image != null)
                            RenderDecodedImage(image);
                        else
                            Debug.LogWarning(
                                "[VIDEO] MediaCodec returned no output Image. " +
                                "The selected decoder may not expose flexible YUV output."
                            );
                    }
                }
                catch (Exception ex)
                {
                    SetDisplayColor(new Color(120f / 255f, 0f, 0f, 1f));
                    Debug.LogError($"[VIDEO] Failed to read decoded image: {ex.Message}");
                }
                finally
                {
                    image?.Call("close");
                    image?.Dispose();

                    try
                    {
                        _codec.Call("releaseOutputBuffer", outputIndex, false);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning(
                            $"[VIDEO] Could not release decoder output buffer: {ex.Message}"
                        );
                    }
                }
            }
        }

        private void RenderDecodedImage(AndroidJavaObject image)
        {
            int width = image.Call<int>("getWidth");
            int height = image.Call<int>("getHeight");

            AndroidJavaObject[] planes =
                image.Call<AndroidJavaObject[]>("getPlanes");

            if (planes == null || planes.Length < 3)
                throw new InvalidOperationException(
                    "Decoder output does not contain three YUV planes."
                );

            byte[][] planeData = new byte[3][];
            int[] rowStrides = new int[3];
            int[] pixelStrides = new int[3];

            try
            {
                for (int i = 0; i < 3; i++)
                {
                    AndroidJavaObject plane = planes[i];
                    AndroidJavaObject buffer =
                        plane.Call<AndroidJavaObject>("getBuffer");

                    rowStrides[i] = plane.Call<int>("getRowStride");
                    pixelStrides[i] = plane.Call<int>("getPixelStride");

                    int remaining = buffer.Call<int>("remaining");
                    planeData[i] = new byte[remaining];

                    sbyte[] signedPlaneData = ToJavaByteArray(planeData[i]);
                    AndroidJavaObject readBuffer = null;
                    try
                    {
                        readBuffer = buffer.Call<AndroidJavaObject>(
                            "get",
                            signedPlaneData
                        );

                        Buffer.BlockCopy(
                            signedPlaneData,
                            0,
                            planeData[i],
                            0,
                            signedPlaneData.Length
                        );
                    }
                    finally
                    {
                        readBuffer?.Dispose();
                        buffer.Dispose();
                    }
                }
            }
            finally
            {
                for (int i = 0; i < planes.Length; i++)
                    planes[i]?.Dispose();
            }

            if (!_loggedFirstDecodedImage)
            {
                _loggedFirstDecodedImage = true;
                Debug.Log(
                    $"[VIDEO] First decoded image: {width}x{height}; " +
                    $"Y stride={rowStrides[0]}/{pixelStrides[0]}, " +
                    $"U stride={rowStrides[1]}/{pixelStrides[1]}, " +
                    $"V stride={rowStrides[2]}/{pixelStrides[2]}."
                );
            }

            byte[] rgba = ConvertYuv420ToRgba(
                width,
                height,
                planeData,
                rowStrides,
                pixelStrides
            );

            EnsureDisplay(width, height);

            _texture.LoadRawTextureData(rgba);
            _texture.Apply(false, false);
            AssignTextureToDisplays();
            SetDisplayColor(Color.white);
        }

        private static byte[] ConvertYuv420ToRgba(
            int width,
            int height,
            byte[][] planes,
            int[] rowStrides,
            int[] pixelStrides)
        {
            byte[] output = new byte[checked(width * height * 4)];

            byte[] yPlane = planes[0];
            byte[] uPlane = planes[1];
            byte[] vPlane = planes[2];

            int yRowStride = rowStrides[0];
            int uRowStride = rowStrides[1];
            int vRowStride = rowStrides[2];

            int yPixelStride = pixelStrides[0];
            int uPixelStride = pixelStrides[1];
            int vPixelStride = pixelStrides[2];

            for (int y = 0; y < height; y++)
            {
                int yRow = y * yRowStride;
                int uvRow = (y >> 1);

                for (int x = 0; x < width; x++)
                {
                    int yIndex = yRow + x * yPixelStride;
                    int uIndex = uvRow * uRowStride + (x >> 1) * uPixelStride;
                    int vIndex = uvRow * vRowStride + (x >> 1) * vPixelStride;

                    if (yIndex >= yPlane.Length ||
                        uIndex >= uPlane.Length ||
                        vIndex >= vPlane.Length)
                        continue;

                    int c = Math.Max(0, (yPlane[yIndex] & 0xFF) - 16);
                    int d = (uPlane[uIndex] & 0xFF) - 128;
                    int e = (vPlane[vIndex] & 0xFF) - 128;

                    int r = (298 * c + 409 * e + 128) >> 8;
                    int g = (298 * c - 100 * d - 208 * e + 128) >> 8;
                    int b = (298 * c + 516 * d + 128) >> 8;

                    // Flip vertically because Android Image rows start at the top.
                    int destination = ((height - 1 - y) * width + x) * 4;

                    output[destination] = (byte)Mathf.Clamp(r, 0, 255);
                    output[destination + 1] = (byte)Mathf.Clamp(g, 0, 255);
                    output[destination + 2] = (byte)Mathf.Clamp(b, 0, 255);
                    output[destination + 3] = 255;
                }
            }

            return output;
        }

        private void EnsureDisplay(int width, int height)
        {
            if (_texture == null || _textureWidth != width || _textureHeight != height)
            {
                if (_texture != null) Destroy(_texture);
                _texture = new Texture2D(width, height, TextureFormat.RGBA32, false, false)
                {
                    name = "PseudoVR Decoded Video"
                };
                _textureWidth = width;
                _textureHeight = height;
            }

            AssignTextureToDisplays();
            if (_leftRawImage == null && _rightRawImage == null && !_warnedMissingDisplay)
            {
                _warnedMissingDisplay = true;
                Debug.LogWarning("[VIDEO] No RawImage targets assigned. Assign left/right SBS targets.");
            }
        }

        private void AssignTextureToDisplays()
        {
            if (_texture == null) return;
            if (_leftRawImage != null)
            {
                _leftRawImage.texture = _texture;
                _leftRawImage.uvRect = GetLeftUvRect();
            }
            if (_rightRawImage != null)
            {
                _rightRawImage.texture = _texture;
                _rightRawImage.uvRect = GetRightUvRect();
            }
        }

        private static List<byte[]> ExtractAnnexBNals(byte[] data)
        {
            var result = new List<byte[]>();

            if (data == null || data.Length < 4)
                return result;

            int start = FindStartCode(data, 0, out int startCodeLength);

            if (start < 0)
                return result;

            while (start >= 0)
            {
                int nalStart = start + startCodeLength;
                int nextStart = FindStartCode(
                    data,
                    nalStart,
                    out int nextStartCodeLength
                );

                int nalEnd = nextStart >= 0 ? nextStart : data.Length;

                // Annex-B may contain trailing_zero_8bits before the next start code.
                while (nalEnd > nalStart && data[nalEnd - 1] == 0)
                    nalEnd--;

                if (nalEnd > nalStart)
                {
                    byte[] nal = new byte[nalEnd - nalStart];
                    Buffer.BlockCopy(data, nalStart, nal, 0, nal.Length);
                    result.Add(nal);
                }

                start = nextStart;
                startCodeLength = nextStartCodeLength;
            }

            return result;
        }

        private static int FindStartCode(
            byte[] data,
            int offset,
            out int startCodeLength)
        {
            for (int i = Math.Max(0, offset); i <= data.Length - 3; i++)
            {
                if (data[i] != 0 || data[i + 1] != 0)
                    continue;

                if (data[i + 2] == 1)
                {
                    startCodeLength = 3;
                    return i;
                }

                if (i <= data.Length - 4 &&
                    data[i + 2] == 0 &&
                    data[i + 3] == 1)
                {
                    startCodeLength = 4;
                    return i;
                }
            }

            startCodeLength = 0;
            return -1;
        }

        private static string DescribeNalTypes(List<byte[]> nals)
        {
            if (nals == null || nals.Count == 0)
                return "none";

            var types = new List<string>();
            for (int i = 0; i < nals.Count; i++)
                types.Add(GetNalType(nals[i]).ToString());

            return string.Join(",", types.ToArray());
        }

        private static int GetNalType(byte[] nal)
        {
            return nal == null || nal.Length == 0
                ? -1
                : nal[0] & 0x1F;
        }

        private static sbyte[] ToJavaByteArray(byte[] data)
        {
            if (data == null)
                return null;

            sbyte[] result = new sbyte[data.Length];
            Buffer.BlockCopy(data, 0, result, 0, data.Length);
            return result;
        }

        private static byte[] AddAnnexBStartCode(byte[] nal)
        {
            byte[] result = new byte[nal.Length + 4];
            result[0] = 0;
            result[1] = 0;
            result[2] = 0;
            result[3] = 1;

            Buffer.BlockCopy(nal, 0, result, 4, nal.Length);
            return result;
        }

        private void ReleaseDecoder()
        {
            _decoderStarted = false;

            if (_codec != null)
            {
                try
                {
                    _codec.Call("stop");
                }
                catch
                {
                }

                try
                {
                    _codec.Call("release");
                }
                catch
                {
                }

                _codec.Dispose();
                _codec = null;
            }

            _bufferInfo?.Dispose();
            _bufferInfo = null;
        }
#endif

        private void OnDestroy()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            ReleaseDecoder();

            if (_leftRawImage != null && _leftRawImage.texture == _texture)
                _leftRawImage.texture = null;
            if (_rightRawImage != null && _rightRawImage.texture == _texture)
                _rightRawImage.texture = null;

            if (_texture != null)
            {
                Destroy(_texture);
                _texture = null;
            }
#endif

            while (_samples.TryDequeue(out _))
            {
            }
        }
    }
}