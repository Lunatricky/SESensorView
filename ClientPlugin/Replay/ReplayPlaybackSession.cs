using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SESensorView.Replay
{
    internal enum DualRunAlignMode
    {
        StartTime = 0,
        FirstImpact = 1
    }

    internal struct ReplayFileSummary
    {
        public string FilePath;
        public string FileName;
        public string WorldName;
        public long StartUtcTicks;
        public double DurationSeconds;
        public int EntityCount;
        public int FrameCount;
        public int RecordRateHz;
        public long FileSizeBytes;
        public bool IsValid;
    }

    internal struct TimedEntityState
    {
        public double TimeSeconds;
        public int FrameIndex;
        public ReplayEntityState State;
        public uint PhaseRgba;
    }

    internal struct TimedPhaseChange
    {
        public double TimeSeconds;
        public uint PhaseRgba;
    }

    internal struct TimedProxyMesh
    {
        public double TimeSeconds;
        public ReplayProxyBox[] Boxes;
        public ReplayVec3 LocalAabbMin;
        public ReplayVec3 LocalAabbMax;
    }

    internal struct TimedReplayEvent
    {
        public double TimeSeconds;
        public ReplayEvent Event;
    }

    internal struct EvaluatedGhostEntity
    {
        public long EntityId;
        public string DisplayName;
        public ReplayEntityFlags Flags;
        public ReplayVec3D Position;
        public ReplayQuat Orientation;
        public ReplayVec3 LinearVelocity;
        public float Speed;
        public int BlockCount;
        public byte Relation;
        public bool IsAlive;
        public uint PhaseRgba;
        public ReplayProxyBox[] ProxyBoxes;
        public ReplayVec3 LocalAabbMin;
        public ReplayVec3 LocalAabbMax;
        public EntityTimeline Timeline;
        public int SampleIndexAtOrBefore;
    }

    internal sealed class EntityTimeline
    {
        public long EntityId;
        public ReplayEntityDef InitialDef;
        public readonly List<TimedEntityState> Samples = new List<TimedEntityState>(256);
        public readonly List<TimedPhaseChange> Phases = new List<TimedPhaseChange>(8);
        public readonly List<TimedProxyMesh> ProxyMeshes = new List<TimedProxyMesh>(2);
        public readonly List<TimedReplayEvent> BlockDamages = new List<TimedReplayEvent>(16);

        public uint GetPhaseAt(double timeSeconds)
        {
            if (Phases.Count == 0)
                return 0u;

            int lo = 0;
            int hi = Phases.Count - 1;
            int best = -1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (Phases[mid].TimeSeconds <= timeSeconds)
                {
                    best = mid;
                    lo = mid + 1;
                }
                else
                {
                    hi = mid - 1;
                }
            }
            return best >= 0 ? Phases[best].PhaseRgba : 0u;
        }

        public void GetProxyMeshAt(double timeSeconds, out ReplayProxyBox[] boxes, out ReplayVec3 aabbMin, out ReplayVec3 aabbMax)
        {
            if (ProxyMeshes.Count == 0)
            {
                boxes = InitialDef != null ? InitialDef.ProxyBoxes : null;
                aabbMin = InitialDef != null ? InitialDef.LocalAabbMin : new ReplayVec3(-1f, -1f, -1f);
                aabbMax = InitialDef != null ? InitialDef.LocalAabbMax : new ReplayVec3(1f, 1f, 1f);
                return;
            }

            int best = 0;
            for (int i = 0; i < ProxyMeshes.Count; i++)
            {
                if (ProxyMeshes[i].TimeSeconds <= timeSeconds)
                    best = i;
                else
                    break;
            }

            TimedProxyMesh m = ProxyMeshes[best];
            boxes = m.Boxes;
            aabbMin = m.LocalAabbMin;
            aabbMax = m.LocalAabbMax;
        }

        public int FindSampleAtOrBefore(double timeSeconds)
        {
            int count = Samples.Count;
            if (count == 0 || timeSeconds < Samples[0].TimeSeconds)
                return -1;

            int lo = 0;
            int hi = count - 1;
            int best = 0;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (Samples[mid].TimeSeconds <= timeSeconds)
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
    }

    internal sealed class ReplayEvaluatedFrame
    {
        public double TimeSeconds;
        public readonly List<EvaluatedGhostEntity> Entities = new List<EvaluatedGhostEntity>(64);
        public readonly List<TimedReplayEvent> ActiveImpacts = new List<TimedReplayEvent>(32);
        public readonly List<TimedReplayEvent> ActiveBallisticImpacts = new List<TimedReplayEvent>(64);

        public void Clear()
        {
            Entities.Clear();
            ActiveImpacts.Clear();
            ActiveBallisticImpacts.Clear();
        }
    }

    /// <summary>
    /// In-memory indexed .svreplay playback session. Pure C# (no Space Engineers dependencies)
    /// so it can be unit-tested directly and scrubbed forward/backward in O(log N) with zero disk I/O.
    /// </summary>
    internal sealed class ReplayPlaybackSession
    {
        public string FilePath { get; private set; }
        public string FileName { get; private set; }
        public ReplayHeader Header { get; private set; }
        public ReplayFooter Footer { get; private set; }
        public double DurationSeconds { get; private set; }
        public double? FirstImpactTimeSeconds { get; private set; }

        public readonly List<double> FrameTimes = new List<double>(1024);
        public readonly Dictionary<long, EntityTimeline> Timelines = new Dictionary<long, EntityTimeline>(64);
        public readonly List<EntityTimeline> TimelineList = new List<EntityTimeline>(64);
        public readonly List<TimedReplayEvent> ImpactEvents = new List<TimedReplayEvent>(64);
        public readonly List<TimedReplayEvent> BallisticImpactEvents = new List<TimedReplayEvent>(128);

        public static ReplayFileSummary ReadSummary(string filePath)
        {
            var summary = new ReplayFileSummary
            {
                FilePath = filePath,
                FileName = Path.GetFileName(filePath) ?? filePath,
                IsValid = false
            };

            try
            {
                var fi = new FileInfo(filePath);
                if (!fi.Exists || fi.Length < ReplayHeader.TrailerSizeBytes + 16)
                    return summary;

                summary.FileSizeBytes = fi.Length;

                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096))
                using (var r = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true))
                {
                    uint magic = r.ReadUInt32();
                    if (magic != ReplayHeader.Magic)
                        return summary;

                    ushort version = r.ReadUInt16();
                    if (version < ReplayHeader.MinReadableVersion || version > ReplayHeader.FormatVersion)
                        return summary;

                    summary.WorldName = r.ReadString();
                    summary.RecordRateHz = r.ReadInt32();
                    summary.StartUtcTicks = r.ReadInt64();

                    fs.Seek(-ReplayHeader.TrailerSizeBytes, SeekOrigin.End);
                    r.ReadInt64(); // seekIndexOffset
                    r.ReadInt32(); // seekCount
                    summary.FrameCount = r.ReadInt32();
                    summary.EntityCount = r.ReadInt32();
                    summary.DurationSeconds = r.ReadDouble();
                    r.ReadInt64();
                    r.ReadInt32();
                    r.ReadInt16();
                    r.ReadUInt16(); // footer version
                    uint footerMagic = r.ReadUInt32();
                    summary.IsValid = footerMagic == ReplayHeader.Magic;
                }
            }
            catch
            {
                summary.IsValid = false;
            }

            return summary;
        }

        public static ReplayPlaybackSession Load(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                throw new ArgumentNullException(nameof(filePath));

            var session = new ReplayPlaybackSession
            {
                FilePath = filePath,
                FileName = Path.GetFileName(filePath) ?? filePath
            };

            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536))
            using (var r = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true))
            {
                if (fs.Length < ReplayHeader.TrailerSizeBytes + 16)
                    throw new InvalidDataException("Replay file is too small or corrupted.");

                // Header
                uint magic = r.ReadUInt32();
                if (magic != ReplayHeader.Magic)
                    throw new InvalidDataException("Invalid .svreplay magic header.");

                ushort version = r.ReadUInt16();
                if (version < ReplayHeader.MinReadableVersion || version > ReplayHeader.FormatVersion)
                    throw new InvalidDataException("Unsupported .svreplay format version: " + version);

                var header = new ReplayHeader
                {
                    Version = version,
                    WorldName = r.ReadString(),
                    RecordRateHz = r.ReadInt32(),
                    StartUtcTicks = r.ReadInt64()
                };

                int planetCount = r.ReadInt32();
                for (int i = 0; i < planetCount; i++)
                {
                    header.Planets.Add(new ReplayPlanetInfo
                    {
                        Name = r.ReadString(),
                        Center = ReplayBinaryIo.ReadVec3D(r),
                        AverageRadius = r.ReadSingle(),
                        AtmosphereRadius = r.ReadSingle()
                    });
                }
                session.Header = header;
                long dataStart = fs.Position;

                // Footer
                fs.Seek(-ReplayHeader.TrailerSizeBytes, SeekOrigin.End);
                long seekIndexOffset = r.ReadInt64();
                int seekCount = r.ReadInt32();
                int frameCount = r.ReadInt32();
                int entityCount = r.ReadInt32();
                double duration = r.ReadDouble();
                r.ReadInt64();
                r.ReadInt32();
                r.ReadInt16();
                ushort footerVersion = r.ReadUInt16();
                uint footerMagic = r.ReadUInt32();
                if (footerMagic != ReplayHeader.Magic)
                    throw new InvalidDataException("Invalid .svreplay trailer magic.");

                session.Footer = new ReplayFooter
                {
                    SeekIndexOffset = seekIndexOffset,
                    SeekIndexCount = seekCount,
                    FrameCount = frameCount,
                    EntityCount = entityCount,
                    DurationSeconds = duration,
                    Magic = footerMagic,
                    Version = footerVersion
                };
                session.DurationSeconds = duration;

                // Stream all EntityDefs and Frames once into compact timelines
                fs.Seek(dataStart, SeekOrigin.Begin);
                var currentStates = new Dictionary<long, ReplayEntityState>(64);
                var currentPhases = new Dictionary<long, uint>(64);
                double lastFrameTime = 0.0;
                int frameIndex = 0;

                while (fs.Position < seekIndexOffset)
                {
                    ReplayRecordTag tag = (ReplayRecordTag)r.ReadByte();
                    if (tag == ReplayRecordTag.EntityDef)
                    {
                        ReplayEntityDef def = ReplayBinaryIo.ReadEntityDef(r);
                        EntityTimeline tl;
                        if (!session.Timelines.TryGetValue(def.EntityId, out tl))
                        {
                            tl = new EntityTimeline
                            {
                                EntityId = def.EntityId,
                                InitialDef = def
                            };
                            session.Timelines[def.EntityId] = tl;
                            session.TimelineList.Add(tl);
                        }
                        else if (tl.InitialDef == null)
                        {
                            tl.InitialDef = def;
                        }

                        tl.ProxyMeshes.Add(new TimedProxyMesh
                        {
                            TimeSeconds = frameIndex == 0 ? 0.0 : lastFrameTime,
                            Boxes = def.ProxyBoxes,
                            LocalAabbMin = def.LocalAabbMin,
                            LocalAabbMax = def.LocalAabbMax
                        });
                    }
                    else if (tag == ReplayRecordTag.Keyframe || tag == ReplayRecordTag.DeltaFrame)
                    {
                        bool isKey = tag == ReplayRecordTag.Keyframe;
                        int tickIdx = r.ReadInt32();
                        double timeSec = r.ReadDouble();
                        lastFrameTime = timeSec;
                        session.FrameTimes.Add(timeSec);

                        if (isKey)
                            currentStates.Clear();

                        int stateCount = r.ReadInt32();
                        for (int i = 0; i < stateCount; i++)
                        {
                            ReplayEntityState st = ReplayBinaryIo.ReadEntityState(r);
                            currentStates[st.EntityId] = st;
                        }

                        int evCount = r.ReadInt32();
                        for (int i = 0; i < evCount; i++)
                        {
                            ReplayEvent ev = ReplayBinaryIo.ReadEvent(r);
                            var timedEv = new TimedReplayEvent { TimeSeconds = timeSec, Event = ev };

                            switch (ev.Kind)
                            {
                                case ReplayEventKind.Impact:
                                    session.ImpactEvents.Add(timedEv);
                                    if (!session.FirstImpactTimeSeconds.HasValue)
                                        session.FirstImpactTimeSeconds = timeSec;
                                    break;

                                case ReplayEventKind.BallisticImpact:
                                    session.BallisticImpactEvents.Add(timedEv);
                                    break;

                                case ReplayEventKind.PhaseChange:
                                {
                                    uint rgba = unchecked((uint)ev.IntParam);
                                    currentPhases[ev.EntityId] = rgba;
                                    EntityTimeline ptl = GetOrCreateTimeline(session, ev.EntityId);
                                    ptl.Phases.Add(new TimedPhaseChange
                                    {
                                        TimeSeconds = timeSec,
                                        PhaseRgba = rgba
                                    });
                                    break;
                                }

                                case ReplayEventKind.BlockLightDamage:
                                case ReplayEventKind.BlockHeavyDamage:
                                case ReplayEventKind.BlockDestroyed:
                                {
                                    EntityTimeline dtl = GetOrCreateTimeline(session, ev.EntityId);
                                    dtl.BlockDamages.Add(timedEv);
                                    break;
                                }

                                case ReplayEventKind.EntityRemoved:
                                {
                                    ReplayEntityState existing;
                                    if (currentStates.TryGetValue(ev.EntityId, out existing))
                                    {
                                        existing.IsAlive = false;
                                        currentStates[ev.EntityId] = existing;
                                    }
                                    break;
                                }
                            }
                        }

                        // Record per-entity sample for every entity present in currentStates
                        foreach (KeyValuePair<long, ReplayEntityState> kv in currentStates)
                        {
                            EntityTimeline tl = GetOrCreateTimeline(session, kv.Key);
                            uint phase = 0u;
                            currentPhases.TryGetValue(kv.Key, out phase);
                            tl.Samples.Add(new TimedEntityState
                            {
                                TimeSeconds = timeSec,
                                FrameIndex = frameIndex,
                                State = kv.Value,
                                PhaseRgba = phase
                            });
                        }

                        frameIndex++;
                    }
                    else
                    {
                        break;
                    }
                }

                if (session.FrameTimes.Count > 0 && session.DurationSeconds < session.FrameTimes[session.FrameTimes.Count - 1])
                    session.DurationSeconds = session.FrameTimes[session.FrameTimes.Count - 1];
            }

            return session;
        }

        private static EntityTimeline GetOrCreateTimeline(ReplayPlaybackSession session, long entityId)
        {
            EntityTimeline tl;
            if (!session.Timelines.TryGetValue(entityId, out tl))
            {
                tl = new EntityTimeline
                {
                    EntityId = entityId,
                    InitialDef = new ReplayEntityDef
                    {
                        EntityId = entityId,
                        DisplayName = "Entity " + entityId,
                        LocalAabbMin = new ReplayVec3(-1f, -1f, -1f),
                        LocalAabbMax = new ReplayVec3(1f, 1f, 1f),
                        ProxyBoxes = new ReplayProxyBox[0]
                    }
                };
                session.Timelines[entityId] = tl;
                session.TimelineList.Add(tl);
            }
            return tl;
        }

        public double StepFrameTime(double currentTimeSeconds, int deltaFrames)
        {
            int count = FrameTimes.Count;
            if (count == 0)
                return 0.0;

            int idx = FindFrameIndexAtOrBefore(currentTimeSeconds);
            if (idx < 0)
                idx = 0;

            int target = idx + deltaFrames;
            if (target < 0) target = 0;
            if (target >= count) target = count - 1;
            return FrameTimes[target];
        }

        public int FindFrameIndexAtOrBefore(double timeSeconds)
        {
            int count = FrameTimes.Count;
            if (count == 0)
                return -1;
            if (timeSeconds <= FrameTimes[0])
                return 0;
            if (timeSeconds >= FrameTimes[count - 1])
                return count - 1;

            int lo = 0;
            int hi = count - 1;
            int best = 0;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (FrameTimes[mid] <= timeSeconds)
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

        /// <summary>
        /// Evaluates all ghost entities and active impact/ballistic-impact events at targetTimeSeconds.
        /// Reuses the supplied ReplayEvaluatedFrame buffer to avoid per-frame allocations.
        /// </summary>
        public void EvaluateAt(double targetTimeSeconds, double impactWindowSeconds, double ballisticWindowSeconds, ReplayEvaluatedFrame output)
        {
            output.Clear();
            output.TimeSeconds = targetTimeSeconds;

            if (targetTimeSeconds < 0.0 || targetTimeSeconds > DurationSeconds + 0.0001)
                return;

            for (int i = 0; i < TimelineList.Count; i++)
            {
                EntityTimeline tl = TimelineList[i];
                if (tl.Samples.Count == 0)
                    continue;

                int idx = tl.FindSampleAtOrBefore(targetTimeSeconds);
                if (idx < 0)
                    continue; // Not spawned yet

                TimedEntityState a = tl.Samples[idx];
                bool hasNext = idx + 1 < tl.Samples.Count;
                TimedEntityState b = hasNext ? tl.Samples[idx + 1] : a;

                ReplayEntityState state;
                bool isAlive;

                if (hasNext && a.State.IsAlive && b.State.IsAlive)
                {
                    double dt = b.TimeSeconds - a.TimeSeconds;
                    double alpha = dt > 1e-6 ? Math.Max(0.0, Math.Min(1.0, (targetTimeSeconds - a.TimeSeconds) / dt)) : 0.0;
                    float alphaF = (float)alpha;
                    state = new ReplayEntityState
                    {
                        EntityId = a.State.EntityId,
                        Position = ReplayVec3D.Lerp(a.State.Position, b.State.Position, alpha),
                        Orientation = ReplayQuat.Slerp(a.State.Orientation, b.State.Orientation, alphaF),
                        LinearVelocity = ReplayVec3.Lerp(a.State.LinearVelocity, b.State.LinearVelocity, alphaF),
                        BlockCount = alpha < 0.5 ? a.State.BlockCount : b.State.BlockCount,
                        Relation = alpha < 0.5 ? a.State.Relation : b.State.Relation,
                        IsAlive = true
                    };
                    isAlive = true;
                }
                else
                {
                    // Either last sample or transitioned to dead
                    state = a.State;
                    // If past last sample by more than 0.25s, treat as despawned/inactive unless still at end of replay
                    bool pastEnd = !hasNext && (targetTimeSeconds - a.TimeSeconds > 0.25) && (DurationSeconds - a.TimeSeconds > 0.25);
                    isAlive = a.State.IsAlive && !pastEnd;
                }

                ReplayProxyBox[] boxes;
                ReplayVec3 aabbMin, aabbMax;
                tl.GetProxyMeshAt(targetTimeSeconds, out boxes, out aabbMin, out aabbMax);

                float vx = state.LinearVelocity.X;
                float vy = state.LinearVelocity.Y;
                float vz = state.LinearVelocity.Z;
                float speed = (float)Math.Sqrt(vx * vx + vy * vy + vz * vz);

                output.Entities.Add(new EvaluatedGhostEntity
                {
                    EntityId = tl.EntityId,
                    DisplayName = tl.InitialDef != null ? tl.InitialDef.DisplayName : ("Entity " + tl.EntityId),
                    Flags = tl.InitialDef != null ? tl.InitialDef.Flags : ReplayEntityFlags.None,
                    Position = state.Position,
                    Orientation = state.Orientation,
                    LinearVelocity = state.LinearVelocity,
                    Speed = speed,
                    BlockCount = state.BlockCount,
                    Relation = state.Relation,
                    IsAlive = isAlive,
                    PhaseRgba = tl.GetPhaseAt(targetTimeSeconds),
                    ProxyBoxes = boxes,
                    LocalAabbMin = aabbMin,
                    LocalAabbMax = aabbMax,
                    Timeline = tl,
                    SampleIndexAtOrBefore = idx
                });
            }

            // Collect active impacts in [t - impactWindow, t]
            CollectEventsInWindow(ImpactEvents, targetTimeSeconds, impactWindowSeconds, output.ActiveImpacts);
            CollectEventsInWindow(BallisticImpactEvents, targetTimeSeconds, ballisticWindowSeconds, output.ActiveBallisticImpacts);
        }

        private static void CollectEventsInWindow(List<TimedReplayEvent> source, double targetTime, double windowSeconds, List<TimedReplayEvent> dest)
        {
            if (source.Count == 0)
                return;

            double minTime = targetTime - windowSeconds;
            // Binary search for first event with TimeSeconds >= minTime
            int lo = 0;
            int hi = source.Count - 1;
            int start = source.Count;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (source[mid].TimeSeconds >= minTime)
                {
                    start = mid;
                    hi = mid - 1;
                }
                else
                {
                    lo = mid + 1;
                }
            }

            for (int i = start; i < source.Count; i++)
            {
                if (source[i].TimeSeconds > targetTime)
                    break;
                dest.Add(source[i]);
            }
        }

        /// <summary>
        /// Computes Run B time offset: RunBTime = RunATime + offset.
        /// For FirstImpact alignment, offset = firstImpactB - firstImpactA so both impacts coincide at t = firstImpactA.
        /// </summary>
        public static double ComputeComparisonOffset(ReplayPlaybackSession primary, ReplayPlaybackSession comparison, DualRunAlignMode alignMode)
        {
            if (primary == null || comparison == null)
                return 0.0;

            if (alignMode == DualRunAlignMode.FirstImpact
                && primary.FirstImpactTimeSeconds.HasValue
                && comparison.FirstImpactTimeSeconds.HasValue)
            {
                return comparison.FirstImpactTimeSeconds.Value - primary.FirstImpactTimeSeconds.Value;
            }

            return 0.0;
        }
    }
}
