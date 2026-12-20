using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using NLog;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using SESensorView.Replay;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;

namespace SensorViewServer
{
    /// <summary>
    /// Server-side background .svreplay recorder (Phase 4C).
    /// Records server-truth entity transforms, speeds, block counts, and B1/missile impact events
    /// past client sync range with negligible simulation-thread overhead and buffered async file I/O.
    /// </summary>
    internal sealed class ServerReplayRecorder
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        private const double FixedDt = 1.0 / 60.0;
        private const int KeyframeIntervalSeconds = 2;

        private struct QueuedItem
        {
            public ReplayEntityDef EntityDef;
            public ReplayFrame Frame;
        }

        private sealed class TrackedMeta
        {
            public float LastSpeed;
            public int LastBlocksCount;
            public int ImpactCooldownTicks;
            public bool IsSmallGrid;
            public bool IsVanillaMissile;
            public byte Relation;
            public ReplayVec3D LastPos;
        }

        private readonly ServerConfig _config;
        private readonly string _defaultStoragePath;

        private readonly object _lifecycleLock = new object();
        private readonly object _queueLock = new object();
        private readonly Queue<QueuedItem> _writeQueue = new Queue<QueuedItem>(256);
        private readonly AutoResetEvent _queueSignal = new AutoResetEvent(false);

        private readonly HashSet<long> _registeredEntities = new HashSet<long>();
        private readonly Dictionary<long, ReplayEntityState> _lastStates = new Dictionary<long, ReplayEntityState>(128);
        private readonly Dictionary<long, TrackedMeta> _meta = new Dictionary<long, TrackedMeta>(128);
        private readonly HashSet<long> _seenThisSample = new HashSet<long>();
        private readonly List<long> _deadIds = new List<long>(32);
        private readonly List<MyEntity> _missileScratch = new List<MyEntity>(64);

        private ReplayWriter _writer;
        private Thread _writerThread;
        private volatile bool _isRecording;
        private volatile bool _stopRequested;

        private int _recordRateHz = 15;
        private int _tickAccumulator;
        private int _recordedTickIndex;
        private int _framesSinceKeyframe;
        private double _elapsedSeconds;

        public bool IsRecording => _isRecording;
        public string CurrentFileName { get; private set; }
        public string CurrentFilePath { get; private set; }
        public double ElapsedSeconds => _elapsedSeconds;
        public int EntityCount => _registeredEntities.Count;
        public int FrameCount => _writer != null ? _writer.FrameCount : 0;
        public long BytesWritten => _writer != null ? _writer.BytesWritten : 0L;

        public ServerReplayRecorder(ServerConfig config, string torchStoragePath)
        {
            _config = config;
            _defaultStoragePath = torchStoragePath ?? string.Empty;
        }

        public string GetReplaysDirectory()
        {
            if (!string.IsNullOrWhiteSpace(_config.ReplayStoragePath))
                return _config.ReplayStoragePath.Trim();

            return Path.Combine(_defaultStoragePath, "SensorViewReplays");
        }

        public bool Start(string optionalName, out string message)
        {
            lock (_lifecycleLock)
            {
                if (_isRecording)
                {
                    message = "Already recording: " + CurrentFileName + " (" + FormatElapsed(_elapsedSeconds) + ")";
                    return false;
                }

                MySession session = MySession.Static;
                if (session == null || session.IsUnloading)
                {
                    message = "Cannot start recording: no active world session.";
                    return false;
                }

                try
                {
                    _recordRateHz = Math.Max(5, Math.Min(60, _config.ReplayRecordRateHz));

                    string worldName = string.IsNullOrEmpty(session.Name) ? "ServerWorld" : session.Name;
                    string baseName = string.IsNullOrWhiteSpace(optionalName) ? worldName : optionalName.Trim();
                    string safeName = SanitizeFileName(baseName);
                    string fileName = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss") + "_" + safeName + ".svreplay";
                    string dir = GetReplaysDirectory();
                    if (!Directory.Exists(dir))
                        Directory.CreateDirectory(dir);
                    string fullPath = Path.Combine(dir, fileName);

                    var header = new ReplayHeader
                    {
                        WorldName = worldName,
                        RecordRateHz = _recordRateHz,
                        StartUtcTicks = DateTime.UtcNow.Ticks
                    };

                    CollectPlanets(header);

                    _registeredEntities.Clear();
                    _lastStates.Clear();
                    _meta.Clear();
                    lock (_queueLock) _writeQueue.Clear();

                    _tickAccumulator = 60;
                    _recordedTickIndex = 0;
                    _framesSinceKeyframe = int.MaxValue;
                    _elapsedSeconds = 0.0;
                    _stopRequested = false;

                    _writer = new ReplayWriter(fullPath, header);
                    CurrentFileName = fileName;
                    CurrentFilePath = fullPath;

                    _writerThread = new Thread(WriterLoop)
                    {
                        Name = "SensorViewServer.ReplayWriter",
                        IsBackground = true
                    };
                    _isRecording = true;
                    _writerThread.Start();

                    Log.Info("Started server replay recording: {0} ({1} Hz)", fullPath, _recordRateHz);
                    message = string.Format("Started recording ({0} Hz): {1}", _recordRateHz, fullPath);
                    return true;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Failed to start server replay recording.");
                    string dummy;
                    StopInternal("failed to start", out dummy);
                    message = "Failed to start recording: " + ex.Message;
                    return false;
                }
            }
        }

        public bool Stop(string reason, out string summary)
        {
            lock (_lifecycleLock)
            {
                return StopInternal(reason, out summary);
            }
        }

        private bool StopInternal(string reason, out string summary)
        {
            if (!_isRecording && _writer == null)
            {
                summary = "Not currently recording.";
                return false;
            }

            _isRecording = false;
            _stopRequested = true;
            _queueSignal.Set();

            Thread t = _writerThread;
            _writerThread = null;
            if (t != null && t.IsAlive)
            {
                try { t.Join(5000); }
                catch { }
            }

            ReplayWriter w = _writer;
            _writer = null;

            string savedName = CurrentFileName ?? string.Empty;
            string savedPath = CurrentFilePath ?? string.Empty;
            double duration = _elapsedSeconds;
            int frames = 0;
            int entities = _registeredEntities.Count;
            long bytes = 0L;

            if (w != null)
            {
                try
                {
                    w.FinalizeFile();
                    frames = w.FrameCount;
                    duration = w.DurationSeconds > 0.0 ? w.DurationSeconds : duration;
                    bytes = w.BytesWritten;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Error finalizing server replay file.");
                }
                finally
                {
                    try { w.Dispose(); }
                    catch { }
                }
            }

            _registeredEntities.Clear();
            _lastStates.Clear();
            _meta.Clear();
            lock (_queueLock) _writeQueue.Clear();
            CurrentFileName = null;
            CurrentFilePath = null;

            summary = string.Format("Saved {0} ({1}, {2} frames, {3} entities, {4}) [{5}]",
                savedName, FormatElapsed(duration), frames, entities, FormatBytes(bytes), reason ?? "stopped");
            Log.Info("Stopped server replay recording: {0} -> {1}", summary, savedPath);
            return true;
        }

        public string GetStatusSummary()
        {
            if (!_isRecording)
                return "Idle. Replay folder: " + GetReplaysDirectory();

            return string.Format("RECORDING {0} | Elapsed: {1} | Entities: {2} | Frames: {3} | Size: {4} | Rate: {5} Hz",
                CurrentFileName,
                FormatElapsed(_elapsedSeconds),
                _registeredEntities.Count,
                FrameCount,
                FormatBytes(BytesWritten),
                _recordRateHz);
        }

        public void Update()
        {
            if (!_isRecording)
                return;

            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return;

            _elapsedSeconds += FixedDt;
            _tickAccumulator += _recordRateHz;
            if (_tickAccumulator < 60)
                return;
            _tickAccumulator -= 60;

            try
            {
                SampleWorldFrame();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ServerReplayRecorder.SampleWorldFrame");
            }
        }

        private void SampleWorldFrame()
        {
            int keyframeEvery = Math.Max(1, _recordRateHz * KeyframeIntervalSeconds);
            bool isKeyframe = _framesSinceKeyframe >= keyframeEvery;
            if (isKeyframe)
                _framesSinceKeyframe = 0;
            else
                _framesSinceKeyframe++;

            var frame = new ReplayFrame
            {
                IsKeyframe = isKeyframe,
                TickIndex = _recordedTickIndex++,
                TimeSeconds = _elapsedSeconds
            };

            _seenThisSample.Clear();

            // 1. Sample all server-truth cube grids
            var entities = MyEntities.GetEntities();
            if (entities != null)
            {
                foreach (MyEntity entity in entities)
                {
                    var grid = entity as MyCubeGrid;
                    if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview)
                        continue;

                    Vector3D vel = grid.Physics != null ? (Vector3D)grid.Physics.LinearVelocity : Vector3D.Zero;
                    float speed = (float)vel.Length();
                    bool alreadyTracked = _registeredEntities.Contains(grid.EntityId);
                    if (!alreadyTracked)
                    {
                        if (_registeredEntities.Count >= _config.MaxTrackedObjects)
                            continue;
                        if (!grid.IsStatic && speed < _config.MinSpeedMetersPerSec)
                            continue;
                        if (grid.IsStatic && grid.BlocksCount < 5)
                            continue;
                    }

                    long entityId = grid.EntityId;
                    _seenThisSample.Add(entityId);

                    byte relation = ClassifyGridRelation(grid);
                    bool isSmall = grid.GridSizeEnum == MyCubeSize.Small;

                    if (!alreadyTracked)
                    {
                        _registeredEntities.Add(entityId);
                        EnqueueEntityDef(BuildGridDef(grid, relation));
                    }

                    MatrixD wm = grid.WorldMatrix;
                    Vector3D pos = wm.Translation;
                    Quaternion q = Quaternion.CreateFromRotationMatrix(wm.GetOrientation());
                    int blocks = grid.BlocksCount;

                    var state = new ReplayEntityState
                    {
                        EntityId = entityId,
                        Position = new ReplayVec3D(pos.X, pos.Y, pos.Z),
                        Orientation = new ReplayQuat(q.X, q.Y, q.Z, q.W),
                        LinearVelocity = new ReplayVec3((float)vel.X, (float)vel.Y, (float)vel.Z),
                        BlockCount = blocks,
                        Relation = relation,
                        IsAlive = true
                    };

                    TrackedMeta meta;
                    if (!_meta.TryGetValue(entityId, out meta))
                    {
                        meta = new TrackedMeta
                        {
                            LastSpeed = speed,
                            LastBlocksCount = blocks,
                            ImpactCooldownTicks = 0,
                            IsSmallGrid = isSmall,
                            IsVanillaMissile = false,
                            Relation = relation,
                            LastPos = state.Position
                        };
                        _meta[entityId] = meta;
                    }
                    else
                    {
                        if (meta.ImpactCooldownTicks > 0)
                            meta.ImpactCooldownTicks--;

                        // B1 impact heuristic for small dynamic grids (e.g., PB missiles / shells)
                        if (isSmall && meta.ImpactCooldownTicks == 0)
                        {
                            float speedDrop = meta.LastSpeed - speed;
                            bool sharpDecel = meta.LastSpeed > 40.0f && speedDrop >= _config.ImpactDecelThresholdMps;
                            bool blockDrop = meta.LastBlocksCount > 0 && meta.LastSpeed > 15.0f &&
                                             (meta.LastBlocksCount - blocks) >= _config.ImpactBlockDropThreshold;
                            if (sharpDecel || blockDrop)
                            {
                                meta.ImpactCooldownTicks = Math.Max(1, _recordRateHz + (_recordRateHz / 2)); // ~1.5s cooldown
                                frame.Events.Add(new ReplayEvent
                                {
                                    Kind = ReplayEventKind.Impact,
                                    EntityId = entityId,
                                    Position = state.Position,
                                    HalfExtents = new ReplayVec3(meta.LastSpeed, 0f, 0f),
                                    Relation = relation,
                                    IntParam = Math.Max(0, meta.LastBlocksCount - blocks)
                                });
                            }
                        }

                        meta.LastSpeed = speed;
                        meta.LastBlocksCount = blocks;
                        meta.Relation = relation;
                        meta.LastPos = state.Position;
                    }

                    if (isKeyframe || HasStateChanged(entityId, state))
                        frame.States.Add(state);

                    _lastStates[entityId] = state;
                }
            }

            // 2. Sample all server-truth vanilla missiles / shells / torpedoes
            if (MyMissiles.Static != null)
            {
                _missileScratch.Clear();
                var sphere = new BoundingSphereD(Vector3D.Zero, 1000000.0);
                MyMissiles.Static.GetAllMissilesInSphere(ref sphere, _missileScratch);

                for (int i = 0; i < _missileScratch.Count; i++)
                {
                    var missile = _missileScratch[i] as MyMissile;
                    if (missile == null || missile.Closed || missile.MarkedForClose)
                        continue;

                    long entityId = missile.EntityId;
                    bool alreadyTracked = _registeredEntities.Contains(entityId);
                    if (!alreadyTracked && _registeredEntities.Count >= _config.MaxTrackedObjects)
                        continue;

                    _seenThisSample.Add(entityId);

                    byte relation = ClassifyOwnerRelation(missile.Owner);
                    MatrixD wm = missile.PositionComp != null ? missile.PositionComp.WorldMatrixRef : MatrixD.Identity;
                    Vector3D pos = wm.Translation;
                    Quaternion q = Quaternion.CreateFromRotationMatrix(wm.GetOrientation());
                    Vector3D vel = missile.LinearVelocity;
                    float speed = (float)vel.Length();

                    if (!alreadyTracked)
                    {
                        _registeredEntities.Add(entityId);
                        EnqueueEntityDef(BuildMissileDef(missile, relation));
                        frame.Events.Add(new ReplayEvent
                        {
                            Kind = ReplayEventKind.MissileSpawn,
                            EntityId = entityId,
                            Position = new ReplayVec3D(pos.X, pos.Y, pos.Z),
                            HalfExtents = new ReplayVec3(speed, 0f, 0f),
                            Relation = relation
                        });
                    }

                    var state = new ReplayEntityState
                    {
                        EntityId = entityId,
                        Position = new ReplayVec3D(pos.X, pos.Y, pos.Z),
                        Orientation = new ReplayQuat(q.X, q.Y, q.Z, q.W),
                        LinearVelocity = new ReplayVec3((float)vel.X, (float)vel.Y, (float)vel.Z),
                        BlockCount = 1,
                        Relation = relation,
                        IsAlive = true
                    };

                    TrackedMeta meta;
                    if (!_meta.TryGetValue(entityId, out meta))
                    {
                        meta = new TrackedMeta
                        {
                            LastSpeed = speed,
                            LastBlocksCount = 1,
                            IsSmallGrid = true,
                            IsVanillaMissile = true,
                            Relation = relation,
                            LastPos = state.Position
                        };
                        _meta[entityId] = meta;
                    }
                    else
                    {
                        meta.LastSpeed = speed;
                        meta.Relation = relation;
                        meta.LastPos = state.Position;
                    }

                    if (isKeyframe || HasStateChanged(entityId, state))
                        frame.States.Add(state);

                    _lastStates[entityId] = state;
                }
            }

            // 3. Detect disappeared / detonated entities
            _deadIds.Clear();
            foreach (var kv in _lastStates)
            {
                if (kv.Value.IsAlive && !_seenThisSample.Contains(kv.Key))
                    _deadIds.Add(kv.Key);
            }

            for (int i = 0; i < _deadIds.Count; i++)
            {
                long deadId = _deadIds[i];
                ReplayEntityState prev = _lastStates[deadId];
                prev.IsAlive = false;
                prev.LinearVelocity = new ReplayVec3(0f, 0f, 0f);
                prev.BlockCount = 0;
                _lastStates[deadId] = prev;
                frame.States.Add(prev);

                TrackedMeta meta;
                if (_meta.TryGetValue(deadId, out meta) && (meta.IsVanillaMissile || (meta.IsSmallGrid && meta.LastSpeed > 15.0f)))
                {
                    frame.Events.Add(new ReplayEvent
                    {
                        Kind = ReplayEventKind.Impact,
                        EntityId = deadId,
                        Position = prev.Position,
                        HalfExtents = new ReplayVec3(meta.LastSpeed, 0f, 0f),
                        Relation = prev.Relation
                    });
                }

                frame.Events.Add(new ReplayEvent
                {
                    Kind = ReplayEventKind.EntityRemoved,
                    EntityId = deadId,
                    Position = prev.Position,
                    Relation = prev.Relation
                });

                _meta.Remove(deadId);
            }

            if (isKeyframe || frame.States.Count > 0 || frame.Events.Count > 0)
            {
                lock (_queueLock)
                {
                    _writeQueue.Enqueue(new QueuedItem { Frame = frame });
                }
                _queueSignal.Set();
            }
        }

        private void EnqueueEntityDef(ReplayEntityDef def)
        {
            lock (_queueLock)
            {
                _writeQueue.Enqueue(new QueuedItem { EntityDef = def });
            }
            _queueSignal.Set();
        }

        private void WriterLoop()
        {
            while (true)
            {
                QueuedItem item;
                bool hasItem = false;

                lock (_queueLock)
                {
                    if (_writeQueue.Count > 0)
                    {
                        item = _writeQueue.Dequeue();
                        hasItem = true;
                    }
                    else
                    {
                        item = default(QueuedItem);
                    }
                }

                if (hasItem)
                {
                    try
                    {
                        ReplayWriter w = _writer;
                        if (w != null)
                        {
                            if (item.EntityDef != null)
                                w.WriteEntityDef(item.EntityDef);
                            if (item.Frame != null)
                                w.WriteFrame(item.Frame);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "ServerReplayRecorder.WriterLoop");
                    }
                    continue;
                }

                if (_stopRequested)
                    break;

                _queueSignal.WaitOne(100);
            }
        }

        private bool HasStateChanged(long entityId, ReplayEntityState next)
        {
            ReplayEntityState prev;
            if (!_lastStates.TryGetValue(entityId, out prev))
                return true;

            if (prev.IsAlive != next.IsAlive || prev.BlockCount != next.BlockCount || prev.Relation != next.Relation)
                return true;

            double dx = next.Position.X - prev.Position.X;
            double dy = next.Position.Y - prev.Position.Y;
            double dz = next.Position.Z - prev.Position.Z;
            if (dx * dx + dy * dy + dz * dz > 0.0025) // > 5 cm
                return true;

            float qdot = Math.Abs(
                prev.Orientation.X * next.Orientation.X +
                prev.Orientation.Y * next.Orientation.Y +
                prev.Orientation.Z * next.Orientation.Z +
                prev.Orientation.W * next.Orientation.W);
            if (qdot < 0.9999f)
                return true;

            return false;
        }

        private static ReplayEntityDef BuildGridDef(MyCubeGrid grid, byte relation)
        {
            ReplayEntityFlags flags = ReplayEntityFlags.None;
            if (grid.GridSizeEnum == MyCubeSize.Small)
                flags |= ReplayEntityFlags.SmallGrid;
            if (grid.IsStatic)
                flags |= ReplayEntityFlags.StaticGrid;

            BoundingBox localBox = grid.PositionComp != null ? grid.PositionComp.LocalAABB : new BoundingBox(-Vector3.One, Vector3.One);
            string name = string.IsNullOrEmpty(grid.DisplayName) ? "Grid" : grid.DisplayName;
            if (name.Length > 48) name = name.Substring(0, 48);

            return new ReplayEntityDef
            {
                EntityId = grid.EntityId,
                DisplayName = name,
                Flags = flags,
                InitialRelation = relation,
                GridSize = grid.GridSize,
                LocalAabbMin = new ReplayVec3(localBox.Min.X, localBox.Min.Y, localBox.Min.Z),
                LocalAabbMax = new ReplayVec3(localBox.Max.X, localBox.Max.Y, localBox.Max.Z),
                ProxyBoxes = new ReplayProxyBox[0]
            };
        }

        private static ReplayEntityDef BuildMissileDef(MyMissile missile, byte relation)
        {
            string name = "Rocket";
            try
            {
                if (missile.AmmoDefinition != null && !string.IsNullOrEmpty(missile.AmmoDefinition.DisplayNameText))
                    name = missile.AmmoDefinition.DisplayNameText;
                else if (missile.AmmoDefinition != null && !string.IsNullOrEmpty(missile.AmmoDefinition.Id.SubtypeName))
                    name = missile.AmmoDefinition.Id.SubtypeName;
            }
            catch { }

            if (name.Length > 36) name = name.Substring(0, 36);

            return new ReplayEntityDef
            {
                EntityId = missile.EntityId,
                DisplayName = name,
                Flags = ReplayEntityFlags.SmallGrid | ReplayEntityFlags.VanillaMissile,
                InitialRelation = relation,
                GridSize = 0.5f,
                LocalAabbMin = new ReplayVec3(-0.35f, -0.35f, -0.9f),
                LocalAabbMax = new ReplayVec3(0.35f, 0.35f, 0.9f),
                ProxyBoxes = new ReplayProxyBox[0]
            };
        }

        private static byte ClassifyGridRelation(MyCubeGrid grid)
        {
            long ownerId = 0L;
            if (grid.BigOwners != null && grid.BigOwners.Count > 0)
                ownerId = grid.BigOwners[0];
            else if (grid.SmallOwners != null && grid.SmallOwners.Count > 0)
                ownerId = grid.SmallOwners[0];

            return ClassifyOwnerRelation(ownerId);
        }

        // Matches SESensorView.Core.SensorRelation: 0=Own, 1=Friendly, 2=Enemy, 3=Neutral
        private static byte ClassifyOwnerRelation(long ownerId)
        {
            if (ownerId == 0L || MySession.Static == null || MySession.Static.Players == null)
                return 3; // Neutral

            if (MySession.Static.Players.IdentityIsNpc(ownerId))
                return 2; // Enemy (NPC)

            return 1; // Friendly (Player-owned)
        }

        private static void CollectPlanets(ReplayHeader header)
        {
            try
            {
                List<MyPlanet> planets = MyPlanets.GetPlanets();
                if (planets == null)
                    return;

                for (int i = 0; i < planets.Count; i++)
                {
                    MyPlanet p = planets[i];
                    if (p == null || p.PositionComp == null)
                        continue;

                    Vector3D c = p.PositionComp.GetPosition();
                    header.Planets.Add(new ReplayPlanetInfo
                    {
                        Name = p.Name ?? p.StorageName ?? "Planet",
                        Center = new ReplayVec3D(c.X, c.Y, c.Z),
                        AverageRadius = p.AverageRadius,
                        AtmosphereRadius = p.AtmosphereRadius
                    });
                }
            }
            catch (Exception ex)
            {
                Log.Warn(ex, "Could not collect planets for replay header.");
            }
        }

        private static string SanitizeFileName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return "ServerReplay";

            char[] invalid = Path.GetInvalidFileNameChars();
            char[] chars = raw.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (char.IsWhiteSpace(c) || Array.IndexOf(invalid, c) >= 0)
                    chars[i] = '_';
            }

            string clean = new string(chars).Trim('_');
            if (clean.Length == 0)
                return "ServerReplay";
            if (clean.Length > 48)
                clean = clean.Substring(0, 48);
            return clean;
        }

        private static string FormatElapsed(double seconds)
        {
            if (seconds < 0.0) seconds = 0.0;
            int mins = (int)(seconds / 60.0);
            double rem = seconds - mins * 60.0;
            return string.Format("{0:00}:{1:00.0}", mins, rem);
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024L) return bytes + " B";
            if (bytes < 1024L * 1024L) return (bytes / 1024.0).ToString("0.0") + " KB";
            return (bytes / (1024.0 * 1024.0)).ToString("0.00") + " MB";
        }
    }
}
