
using System;
using System.Collections.Generic;
using System.Threading;

namespace PseudoVR.Client.Network
{
    public sealed class VideoPacketReceiver
    {
        private const int HeaderSize = 28;
        private const int PayloadSize = 1172;
        private const int MaxFrameSize = 16 * 1024 * 1024;
        private const int MaxPendingFrames = 6;

        private const long MaxFrameAgeTicks =
            TimeSpan.TicksPerSecond;

        private sealed class PendingFrame
        {
            public uint FrameId;
            public long Timestamp;
            public int TotalSize;

            public byte[][] Fragments;

            public int ReceivedCount;
            public int ReceivedBytes;
            public long LastUpdate;
        }

        private readonly Dictionary<uint, PendingFrame> _frames =
            new Dictionary<uint, PendingFrame>();

        private long _completedUnits;
        private long _rejectedPackets;
        private long _incompleteUnits;

        public long CompletedUnits => Interlocked.Read(ref _completedUnits);
        public long RejectedPackets => Interlocked.Read(ref _rejectedPackets);
        public long IncompleteUnits => Interlocked.Read(ref _incompleteUnits);

        public event Action<uint, long, byte[]> FrameCompleted;
        public event Action<string> PacketRejected;

        public void ProcessPacket(byte[] packet)
        {
            if (packet == null || packet.Length < HeaderSize)
            {
                Reject("Datagram is shorter than the video header.");
                return;
            }

            // Magic: PVR1
            if (packet[0] != 'P' ||
                packet[1] != 'V' ||
                packet[2] != 'R' ||
                packet[3] != '1')
            {
                Reject("Invalid video packet magic.");
                return;
            }

            if (packet[4] != 1)
            {
                Reject("Unsupported video protocol version.");
                return;
            }

            ushort headerSize = ReadUInt16(packet, 6);

            if (headerSize != HeaderSize)
            {
                Reject("Invalid video header size.");
                return;
            }

            uint frameId = ReadUInt32(packet, 8);

            ushort fragmentIndex = ReadUInt16(packet, 12);
            ushort fragmentCount = ReadUInt16(packet, 14);

            uint totalSizeValue = ReadUInt32(packet, 16);

            long timestamp = ReadInt64(packet, 20);

            if (totalSizeValue == 0 ||
                totalSizeValue > MaxFrameSize ||
                fragmentCount == 0 ||
                fragmentIndex >= fragmentCount)
            {
                Reject("Invalid frame metadata.");
                return;
            }

            int totalSize = (int)totalSizeValue;

            int expectedCount =
                (totalSize + PayloadSize - 1) / PayloadSize;

            if (fragmentCount != expectedCount)
            {
                Reject("Invalid fragment count.");
                return;
            }

            int offset = fragmentIndex * PayloadSize;

            int expectedPayloadLength = Math.Min(
                PayloadSize,
                totalSize - offset
            );

            if (packet.Length != HeaderSize + expectedPayloadLength)
            {
                Reject("Invalid fragment length.");
                return;
            }

            long now = DateTime.UtcNow.Ticks;

            RemoveExpiredFrames(now);

            if (!_frames.TryGetValue(
                frameId,
                out PendingFrame frame))
            {
                if (_frames.Count >= MaxPendingFrames)
                    RemoveOldestFrame();

                frame = new PendingFrame
                {
                    FrameId = frameId,
                    Timestamp = timestamp,
                    TotalSize = totalSize,
                    Fragments = new byte[fragmentCount][],
                    LastUpdate = now
                };

                _frames.Add(frameId, frame);
            }
            else if (frame.TotalSize != totalSize ||
                     frame.Timestamp != timestamp ||
                     frame.Fragments.Length != fragmentCount)
            {
                _frames.Remove(frameId);
                Reject("Inconsistent frame metadata.");
                return;
            }

            frame.LastUpdate = now;

            // Ignorujemy duplikaty datagramów.
            if (frame.Fragments[fragmentIndex] != null)
                return;

            byte[] fragment = new byte[expectedPayloadLength];

            Buffer.BlockCopy(
                packet,
                HeaderSize,
                fragment,
                0,
                expectedPayloadLength
            );

            frame.Fragments[fragmentIndex] = fragment;
            frame.ReceivedCount++;
            frame.ReceivedBytes += fragment.Length;

            if (frame.ReceivedCount != fragmentCount)
                return;

            if (frame.ReceivedBytes != frame.TotalSize)
            {
                _frames.Remove(frameId);
                Reject("Incomplete frame.");
                return;
            }

            byte[] completedFrame = new byte[frame.TotalSize];

            int destinationOffset = 0;

            for (int i = 0; i < frame.Fragments.Length; i++)
            {
                byte[] part = frame.Fragments[i];

                Buffer.BlockCopy(
                    part,
                    0,
                    completedFrame,
                    destinationOffset,
                    part.Length
                );

                destinationOffset += part.Length;
            }

            _frames.Remove(frameId);

            Interlocked.Increment(ref _completedUnits);

            FrameCompleted?.Invoke(
                frameId,
                timestamp,
                completedFrame
            );
        }

        private void RemoveExpiredFrames(long now)
        {
            var expired = new List<uint>();

            foreach (var pair in _frames)
            {
                if (now - pair.Value.LastUpdate > MaxFrameAgeTicks)
                    expired.Add(pair.Key);
            }

            foreach (uint id in expired)
            {
                _frames.Remove(id);
                Interlocked.Increment(ref _incompleteUnits);
            }
        }

        private void RemoveOldestFrame()
        {
            uint oldestId = 0;
            long oldestTime = long.MaxValue;

            foreach (var pair in _frames)
            {
                if (pair.Value.LastUpdate < oldestTime)
                {
                    oldestTime = pair.Value.LastUpdate;
                    oldestId = pair.Key;
                }
            }

            if (_frames.Remove(oldestId))
                Interlocked.Increment(ref _incompleteUnits);
        }

        private void Reject(string message)
        {
            Interlocked.Increment(ref _rejectedPackets);
            PacketRejected?.Invoke(message);
        }

        private static ushort ReadUInt16(byte[] data, int offset)
        {
            return (ushort)(
                data[offset] |
                (data[offset + 1] << 8)
            );
        }

        private static uint ReadUInt32(byte[] data, int offset)
        {
            return
                (uint)data[offset] |
                ((uint)data[offset + 1] << 8) |
                ((uint)data[offset + 2] << 16) |
                ((uint)data[offset + 3] << 24);
        }

        private static long ReadInt64(byte[] data, int offset)
        {
            ulong value = 0;

            for (int i = 0; i < 8; i++)
                value |= (ulong)data[offset + i] << (i * 8);

            return unchecked((long)value);
        }

        public void Clear()
        {
            if (_frames.Count > 0)
                Interlocked.Add(ref _incompleteUnits, _frames.Count);

            _frames.Clear();
        }
    }
}
