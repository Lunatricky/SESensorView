using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SESensorView.Replay
{
    internal sealed class ReplayInterpolatedSnapshot
    {
        public double TimeSeconds;
        public readonly Dictionary<long, ReplayEntityState> Entities = new Dictionary<long, ReplayEntityState>(64);
        public readonly List<ReplayEvent> RecentEvents = new List<ReplayEvent>(32);
    }

    internal sealed class ReplayReader : IDisposable
    {
        private readonly FileStream _stream;
        private readonly BinaryReader _reader;
        private readonly long _streamDataStartOffset;
        private bool _disposed;

        public string FilePath { get; }
        public ReplayHeader Header { get; }
        public ReplayFooter Footer { get; }
        public Dictionary<long, ReplayEntityDef> Entities { get; } = new Dictionary<long, ReplayEntityDef>(64);
        public List<ReplaySeekEntry> SeekIndex { get; } = new List<ReplaySeekEntry>(256);

        public ReplayReader(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                throw new ArgumentNullException(nameof(filePath));

            FilePath = filePath;
            _stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);
            _reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);

            if (_stream.Length < ReplayHeader.TrailerSizeBytes + 16)
                throw new InvalidDataException("Replay file is too small or corrupted.");

            Header = ReadHeader();
            _streamDataStartOffset = _stream.Position;
            Footer = ReadFooter();
            ReadSeekIndex();
            LoadAllEntityDefs();
        }

        private ReplayHeader ReadHeader()
        {
            _stream.Seek(0, SeekOrigin.Begin);
            uint magic = _reader.ReadUInt32();
            if (magic != ReplayHeader.Magic)
                throw new InvalidDataException("Invalid .svreplay magic header.");

            ushort version = _reader.ReadUInt16();
            if (version < ReplayHeader.MinReadableVersion || version > ReplayHeader.FormatVersion)
                throw new InvalidDataException("Unsupported .svreplay format version: " + version);

            var h = new ReplayHeader
            {
                Version = version,
                WorldName = _reader.ReadString(),
                RecordRateHz = _reader.ReadInt32(),
                StartUtcTicks = _reader.ReadInt64()
            };

            int planetCount = _reader.ReadInt32();
            for (int i = 0; i < planetCount; i++)
            {
                h.Planets.Add(new ReplayPlanetInfo
                {
                    Name = _reader.ReadString(),
                    Center = ReplayBinaryIo.ReadVec3D(_reader),
                    AverageRadius = _reader.ReadSingle(),
                    AtmosphereRadius = _reader.ReadSingle()
                });
            }

            return h;
        }

        private ReplayFooter ReadFooter()
        {
            _stream.Seek(-ReplayHeader.TrailerSizeBytes, SeekOrigin.End);
            long seekIndexOffset = _reader.ReadInt64();
            int seekCount = _reader.ReadInt32();
            int frameCount = _reader.ReadInt32();
            int entityCount = _reader.ReadInt32();
            double duration = _reader.ReadDouble();
            _reader.ReadInt64();
            _reader.ReadInt32();
            _reader.ReadInt16();
            ushort version = _reader.ReadUInt16();
            uint magic = _reader.ReadUInt32();

            if (magic != ReplayHeader.Magic)
                throw new InvalidDataException("Invalid .svreplay trailer magic (file may not have been finalized).");

            return new ReplayFooter
            {
                SeekIndexOffset = seekIndexOffset,
                SeekIndexCount = seekCount,
                FrameCount = frameCount,
                EntityCount = entityCount,
                DurationSeconds = duration,
                Version = version,
                Magic = magic
            };
        }

        private void ReadSeekIndex()
        {
            _stream.Seek(Footer.SeekIndexOffset, SeekOrigin.Begin);
            ReplayRecordTag tag = (ReplayRecordTag)_reader.ReadByte();
            if (tag != ReplayRecordTag.SeekIndex)
                throw new InvalidDataException("Expected SeekIndex record at footer offset.");

            int count = _reader.ReadInt32();
            SeekIndex.Capacity = Math.Max(SeekIndex.Capacity, count);
            for (int i = 0; i < count; i++)
            {
                SeekIndex.Add(new ReplaySeekEntry
                {
                    TimeSeconds = _reader.ReadDouble(),
                    TickIndex = _reader.ReadInt32(),
                    ByteOffset = _reader.ReadInt64()
                });
            }
        }

        private void LoadAllEntityDefs()
        {
            _stream.Seek(_streamDataStartOffset, SeekOrigin.Begin);
            while (_stream.Position < Footer.SeekIndexOffset)
            {
                ReplayRecordTag tag = (ReplayRecordTag)_reader.ReadByte();
                if (tag == ReplayRecordTag.EntityDef)
                {
                    ReplayEntityDef def = ReplayBinaryIo.ReadEntityDef(_reader);
                    Entities[def.EntityId] = def;
                }
                else if (tag == ReplayRecordTag.Keyframe || tag == ReplayRecordTag.DeltaFrame)
                {
                    SkipFrameBody();
                }
                else
                {
                    break;
                }
            }
        }

        private void SkipFrameBody()
        {
            _reader.ReadInt32();  // TickIndex
            _reader.ReadDouble(); // TimeSeconds
            int stateCount = _reader.ReadInt32();
            // Each ReplayEntityState = 8 + 24 + 16 + 12 + 4 + 1 + 1 = 66 bytes
            _stream.Seek(stateCount * 66L, SeekOrigin.Current);
            int evCount = _reader.ReadInt32();
            // Each ReplayEvent = 1 + 8 + 24 + 12 + 1 + 4 = 50 bytes
            _stream.Seek(evCount * 50L, SeekOrigin.Current);
        }

        private ReplayFrame ReadFrameBody(bool isKeyframe)
        {
            var f = new ReplayFrame
            {
                IsKeyframe = isKeyframe,
                TickIndex = _reader.ReadInt32(),
                TimeSeconds = _reader.ReadDouble()
            };

            int stateCount = _reader.ReadInt32();
            for (int i = 0; i < stateCount; i++)
                f.States.Add(ReplayBinaryIo.ReadEntityState(_reader));

            int evCount = _reader.ReadInt32();
            for (int i = 0; i < evCount; i++)
                f.Events.Add(ReplayBinaryIo.ReadEvent(_reader));

            return f;
        }

        /// <summary>
        /// O(log K) seek to the nearest keyframe at or before targetTimeSeconds, then reconstructs
        /// and linearly/SLERP-interpolates entity states at targetTimeSeconds.
        /// </summary>
        public ReplayInterpolatedSnapshot InterpolateAt(double targetTimeSeconds, double eventWindowSeconds = 0.5)
        {
            var result = new ReplayInterpolatedSnapshot
            {
                TimeSeconds = Math.Max(0.0, Math.Min(Footer.DurationSeconds, targetTimeSeconds))
            };

            if (SeekIndex.Count == 0 || Footer.FrameCount == 0)
                return result;

            int keyIdx = FindKeyframeIndex(result.TimeSeconds);
            _stream.Seek(SeekIndex[keyIdx].ByteOffset, SeekOrigin.Begin);

            var prevStates = new Dictionary<long, ReplayEntityState>(64);
            var nextStates = new Dictionary<long, ReplayEntityState>(64);
            double prevTime = SeekIndex[keyIdx].TimeSeconds;
            double nextTime = prevTime;
            bool foundBracket = false;

            while (_stream.Position < Footer.SeekIndexOffset)
            {
                ReplayRecordTag tag = (ReplayRecordTag)_reader.ReadByte();
                if (tag == ReplayRecordTag.EntityDef)
                {
                    ReplayEntityDef def = ReplayBinaryIo.ReadEntityDef(_reader);
                    Entities[def.EntityId] = def;
                    continue;
                }

                if (tag != ReplayRecordTag.Keyframe && tag != ReplayRecordTag.DeltaFrame)
                    break;

                ReplayFrame frame = ReadFrameBody(tag == ReplayRecordTag.Keyframe);

                if (frame.TimeSeconds <= result.TimeSeconds)
                {
                    if (frame.IsKeyframe)
                        prevStates.Clear();

                    for (int i = 0; i < frame.States.Count; i++)
                        prevStates[frame.States[i].EntityId] = frame.States[i];

                    prevTime = frame.TimeSeconds;

                    if (result.TimeSeconds - frame.TimeSeconds <= eventWindowSeconds)
                    {
                        for (int i = 0; i < frame.Events.Count; i++)
                            result.RecentEvents.Add(frame.Events[i]);
                    }
                }
                else
                {
                    // First frame strictly after targetTimeSeconds -> bracket [prevTime, nextTime]
                    nextStates.Clear();
                    foreach (KeyValuePair<long, ReplayEntityState> kv in prevStates)
                        nextStates[kv.Key] = kv.Value;

                    if (frame.IsKeyframe)
                        nextStates.Clear();

                    for (int i = 0; i < frame.States.Count; i++)
                        nextStates[frame.States[i].EntityId] = frame.States[i];

                    nextTime = frame.TimeSeconds;
                    foundBracket = true;
                    break;
                }
            }

            if (!foundBracket || nextTime <= prevTime + 1e-6)
            {
                foreach (KeyValuePair<long, ReplayEntityState> kv in prevStates)
                    result.Entities[kv.Key] = kv.Value;
                return result;
            }

            double alpha = Math.Max(0.0, Math.Min(1.0, (result.TimeSeconds - prevTime) / (nextTime - prevTime)));
            float alphaF = (float)alpha;

            foreach (KeyValuePair<long, ReplayEntityState> kv in prevStates)
            {
                ReplayEntityState a = kv.Value;
                ReplayEntityState b;
                if (nextStates.TryGetValue(kv.Key, out b) && a.IsAlive && b.IsAlive)
                {
                    result.Entities[kv.Key] = new ReplayEntityState
                    {
                        EntityId = a.EntityId,
                        Position = ReplayVec3D.Lerp(a.Position, b.Position, alpha),
                        Orientation = ReplayQuat.Slerp(a.Orientation, b.Orientation, alphaF),
                        LinearVelocity = ReplayVec3.Lerp(a.LinearVelocity, b.LinearVelocity, alphaF),
                        BlockCount = alpha < 0.5 ? a.BlockCount : b.BlockCount,
                        Relation = alpha < 0.5 ? a.Relation : b.Relation,
                        IsAlive = true
                    };
                }
                else
                {
                    result.Entities[kv.Key] = a;
                }
            }

            return result;
        }

        private int FindKeyframeIndex(double targetTime)
        {
            int lo = 0;
            int hi = SeekIndex.Count - 1;
            int best = 0;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (SeekIndex[mid].TimeSeconds <= targetTime)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return best;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _reader.Dispose();
            _stream.Dispose();
        }
    }
}
