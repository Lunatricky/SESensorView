using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SESensorView.Replay
{
    internal sealed class ReplayWriter : IDisposable
    {
        private readonly FileStream _stream;
        private readonly BinaryWriter _writer;
        private readonly List<ReplaySeekEntry> _seekIndex = new List<ReplaySeekEntry>(256);
        private bool _finalized;
        private bool _disposed;

        public string FilePath { get; }
        public int FrameCount { get; private set; }
        public int EntityCount { get; private set; }
        public double DurationSeconds { get; private set; }
        public long BytesWritten => _stream != null && _stream.CanSeek ? _stream.Length : 0L;

        public ReplayWriter(string filePath, ReplayHeader header)
        {
            if (string.IsNullOrEmpty(filePath))
                throw new ArgumentNullException(nameof(filePath));
            if (header == null)
                throw new ArgumentNullException(nameof(header));

            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            FilePath = filePath;
            _stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read, 65536);
            _writer = new BinaryWriter(_stream, Encoding.UTF8, leaveOpen: true);

            WriteHeader(header);
        }

        private void WriteHeader(ReplayHeader header)
        {
            _writer.Write(ReplayHeader.Magic);
            _writer.Write(ReplayHeader.FormatVersion);
            _writer.Write(header.WorldName ?? string.Empty);
            _writer.Write(header.RecordRateHz);
            _writer.Write(header.StartUtcTicks);

            int planetCount = header.Planets != null ? header.Planets.Count : 0;
            _writer.Write(planetCount);
            for (int i = 0; i < planetCount; i++)
            {
                ReplayPlanetInfo p = header.Planets[i];
                _writer.Write(p.Name ?? string.Empty);
                ReplayBinaryIo.WriteVec3D(_writer, p.Center);
                _writer.Write(p.AverageRadius);
                _writer.Write(p.AtmosphereRadius);
            }
        }

        public void WriteEntityDef(ReplayEntityDef def)
        {
            if (_finalized || _disposed || def == null)
                return;

            _writer.Write((byte)ReplayRecordTag.EntityDef);
            ReplayBinaryIo.WriteEntityDef(_writer, def);
            EntityCount++;
        }

        public void WriteFrame(ReplayFrame frame)
        {
            if (_finalized || _disposed || frame == null)
                return;

            _writer.Flush();
            long offset = _stream.Position;

            if (frame.IsKeyframe)
            {
                _seekIndex.Add(new ReplaySeekEntry
                {
                    TimeSeconds = frame.TimeSeconds,
                    TickIndex = frame.TickIndex,
                    ByteOffset = offset
                });
            }

            _writer.Write((byte)(frame.IsKeyframe ? ReplayRecordTag.Keyframe : ReplayRecordTag.DeltaFrame));
            _writer.Write(frame.TickIndex);
            _writer.Write(frame.TimeSeconds);

            int stateCount = frame.States != null ? frame.States.Count : 0;
            _writer.Write(stateCount);
            for (int i = 0; i < stateCount; i++)
                ReplayBinaryIo.WriteEntityState(_writer, frame.States[i]);

            int evCount = frame.Events != null ? frame.Events.Count : 0;
            _writer.Write(evCount);
            for (int i = 0; i < evCount; i++)
                ReplayBinaryIo.WriteEvent(_writer, frame.Events[i]);

            FrameCount++;
            if (frame.TimeSeconds > DurationSeconds)
                DurationSeconds = frame.TimeSeconds;
        }

        public void FinalizeFile()
        {
            if (_finalized || _disposed)
                return;

            _finalized = true;
            _writer.Flush();
            long seekIndexOffset = _stream.Position;

            _writer.Write((byte)ReplayRecordTag.SeekIndex);
            _writer.Write(_seekIndex.Count);
            for (int i = 0; i < _seekIndex.Count; i++)
            {
                ReplaySeekEntry entry = _seekIndex[i];
                _writer.Write(entry.TimeSeconds);
                _writer.Write(entry.TickIndex);
                _writer.Write(entry.ByteOffset);
            }

            // Fixed-size 48-byte trailer at EOF for O(1) footer lookup:
            // 8 (offset) + 4 (seekCount) + 4 (frameCount) + 4 (entityCount) + 8 (duration) + 14 (reserved) + 2 (version) + 4 (magic) = 48 bytes
            _writer.Write(seekIndexOffset);
            _writer.Write(_seekIndex.Count);
            _writer.Write(FrameCount);
            _writer.Write(EntityCount);
            _writer.Write(DurationSeconds);
            _writer.Write((long)0);
            _writer.Write((int)0);
            _writer.Write((short)0);
            _writer.Write(ReplayHeader.FormatVersion);
            _writer.Write(ReplayHeader.Magic);
            _writer.Flush();
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            try
            {
                if (!_finalized)
                    FinalizeFile();
            }
            catch
            {
                // Best-effort flush on dispose
            }

            _disposed = true;
            _writer.Dispose();
            _stream.Dispose();
        }
    }
}
