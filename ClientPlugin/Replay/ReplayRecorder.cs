using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using SESensorView.Core;
using VRage.FileSystem;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;

namespace SESensorView.Replay
{
    internal static class ReplayRecorder
    {
        private const double FixedDt = 1.0 / 60.0;
        private const int KeyframeIntervalSeconds = 2;

        private struct QueuedItem
        {
            public ReplayEntityDef EntityDef;
            public ReplayFrame Frame;
        }

        private static readonly object QueueLock = new object();
        private static readonly Queue<QueuedItem> WriteQueue = new Queue<QueuedItem>(256);
        private static readonly AutoResetEvent QueueSignal = new AutoResetEvent(false);

        private static readonly HashSet<long> RegisteredEntities = new HashSet<long>();
        private static readonly Dictionary<long, ReplayEntityState> LastRecordedStates = new Dictionary<long, ReplayEntityState>(128);
        private static readonly HashSet<long> SeenThisSample = new HashSet<long>();
        private static readonly List<long> DeadIds = new List<long>(32);
        private static readonly List<MyEntity> MissileScratch = new List<MyEntity>(64);
        private static readonly object EventLock = new object();
        private static readonly List<ReplayEvent> PendingEvents = new List<ReplayEvent>(64);

        private static ReplayWriter _writer;
        private static Thread _writerThread;
        private static volatile bool _stopRequested;
        private static volatile bool _isRecording;
        private static bool _autoStartAttempted;
        private static bool _eventsHooked;
        private static readonly Dictionary<long, uint> LastPhaseRgba = new Dictionary<long, uint>(64);

        private static int _recordRateHz = 30;
        private static int _tickAccumulator;
        private static int _recordedTickIndex;
        private static int _framesSinceKeyframe;
        private static double _elapsedSeconds;

        public static bool IsRecording => _isRecording;
        public static double ElapsedSeconds => _elapsedSeconds;
        public static int EntityCount => RegisteredEntities.Count;
        public static int FrameCount => _writer != null ? _writer.FrameCount : 0;
        public static long BytesWritten => _writer != null ? _writer.BytesWritten : 0L;
        public static string CurrentFileName { get; private set; }

        public static string GetReplaysDirectory()
        {
            return Path.Combine(MyFileSystem.UserDataPath, "Storage", "SensorViewReplays");
        }

        public static void ToggleRecording()
        {
            if (_isRecording)
            {
                Stop("stopped by user");
            }
            else
            {
                Start();
            }
        }

        public static bool Start()
        {
            if (_isRecording)
                return true;

            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return false;

            if (!session.IsServer)
            {
                Log.Hud("Replay recording is SP/Host only (server recording is Phase 4C)", 2500);
                return false;
            }

            try
            {
                Config cfg = Config.Current;
                _recordRateHz = Math.Max(15, Math.Min(60, cfg.ReplayRecordRateHz));

                string worldName = string.IsNullOrEmpty(session.Name) ? "World" : session.Name;
                string safeName = SanitizeFileName(worldName);
                string fileName = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + safeName + ".svreplay";
                string fullPath = Path.Combine(GetReplaysDirectory(), fileName);

                var header = new ReplayHeader
                {
                    WorldName = worldName,
                    RecordRateHz = _recordRateHz,
                    StartUtcTicks = DateTime.UtcNow.Ticks
                };

                try
                {
                    List<MyPlanet> planets = MyPlanets.GetPlanets();
                    if (planets != null)
                    {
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
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "ReplayRecorder.CollectPlanets");
                }

                RegisteredEntities.Clear();
                LastRecordedStates.Clear();
                LastPhaseRgba.Clear();
                lock (EventLock) PendingEvents.Clear();
                lock (QueueLock) WriteQueue.Clear();

                _tickAccumulator = 60; // Sample immediately on first tick
                _recordedTickIndex = 0;
                _framesSinceKeyframe = int.MaxValue;
                _elapsedSeconds = 0.0;
                _stopRequested = false;

                _writer = new ReplayWriter(fullPath, header);
                CurrentFileName = fileName;
                HookEvents();

                _writerThread = new Thread(WriterLoop)
                {
                    Name = "SensorView.ReplayWriter",
                    IsBackground = true
                };
                _isRecording = true;
                _writerThread.Start();

                Log.Info("Started replay recording: " + fullPath + " (" + _recordRateHz + " Hz)");
                Log.Hud("REC STARTED (" + _recordRateHz + " Hz): " + fileName, 2200);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ReplayRecorder.Start");
                Stop("failed to start");
                return false;
            }
        }

        public static void Stop(string reason)
        {
            if (!_isRecording && _writer == null)
                return;

            _isRecording = false;
            _stopRequested = true;
            UnhookEvents();
            QueueSignal.Set();

            Thread t = _writerThread;
            _writerThread = null;
            if (t != null && t.IsAlive)
            {
                try { t.Join(3000); } catch { }
            }

            ReplayWriter w = _writer;
            _writer = null;
            string savedName = CurrentFileName;
            int frames = 0;
            long bytes = 0;

            if (w != null)
            {
                try
                {
                    w.FinalizeFile();
                    frames = w.FrameCount;
                    bytes = w.BytesWritten;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "ReplayRecorder.Finalize");
                }
                finally
                {
                    w.Dispose();
                }
            }

            RegisteredEntities.Clear();
            LastRecordedStates.Clear();
                LastPhaseRgba.Clear();
            lock (EventLock) PendingEvents.Clear();
            CurrentFileName = null;

            if (!string.IsNullOrEmpty(savedName))
            {
                string msg = string.Format("REC SAVED: {0} ({1} frames, {2:0.0} KB)", savedName, frames, bytes / 1024.0);
                Log.Info(msg + " [" + reason + "]");
                if (reason == "stopped by user")
                    Log.Hud(msg, 2800);
            }
        }

        public static void UpdateSimulationTick()
        {
            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return;

            Config cfg = Config.Current;
            if (!_isRecording)
            {
                if (cfg.AutoRecordInSp && !_autoStartAttempted && session.IsServer)
                {
                    _autoStartAttempted = true;
                    Start();
                }
                return;
            }

            _elapsedSeconds += FixedDt;
            _tickAccumulator += _recordRateHz;
            if (_tickAccumulator < 60)
                return;

            _tickAccumulator -= 60;
            CaptureFrame(session, cfg);
        }

        private static void CaptureFrame(MySession session, Config cfg)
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

            SeenThisSample.Clear();

            // 1. Capture active grids
            var entities = MyEntities.GetEntities();
            if (entities != null)
            {
                foreach (MyEntity entity in entities)
                {
                    var grid = entity as MyCubeGrid;
                    if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview || grid.PositionComp == null)
                        continue;

                    long id = grid.EntityId;
                    SensorRelation rel = RelationHelper.ClassifyGrid(grid);
                    SeenThisSample.Add(id);

                    if (RegisteredEntities.Add(id))
                    {
                        BoundingBox aabb = grid.PositionComp.LocalAABB;
                        ReplayEntityFlags flags = ReplayEntityFlags.None;
                        if (grid.GridSizeEnum == MyCubeSize.Small) flags |= ReplayEntityFlags.SmallGrid;
                        if (grid.IsStatic) flags |= ReplayEntityFlags.StaticGrid;

                        var def = new ReplayEntityDef
                        {
                            EntityId = id,
                            DisplayName = string.IsNullOrEmpty(grid.DisplayName) ? "Grid " + id : grid.DisplayName,
                            Flags = flags,
                            InitialRelation = (byte)rel,
                            GridSize = grid.GridSize,
                            LocalAabbMin = new ReplayVec3(aabb.Min.X, aabb.Min.Y, aabb.Min.Z),
                            LocalAabbMax = new ReplayVec3(aabb.Max.X, aabb.Max.Y, aabb.Max.Z),
                            ProxyBoxes = cfg.IncludeReplayProxyMeshes ? ProxyMeshBuilder.Build(grid) : new ReplayProxyBox[0]
                        };
                        Enqueue(new QueuedItem { EntityDef = def });
                    }

                    MatrixD wm = grid.WorldMatrix;
                    Quaternion q = Quaternion.CreateFromRotationMatrix(wm);
                    Vector3 vel = grid.Physics != null ? grid.Physics.LinearVelocity : Vector3.Zero;

                    var state = new ReplayEntityState
                    {
                        EntityId = id,
                        Position = new ReplayVec3D(wm.Translation.X, wm.Translation.Y, wm.Translation.Z),
                        Orientation = new ReplayQuat(q.X, q.Y, q.Z, q.W),
                        LinearVelocity = new ReplayVec3(vel.X, vel.Y, vel.Z),
                        BlockCount = grid.BlocksCount,
                        Relation = (byte)rel,
                        IsAlive = true
                    };

                    if (isKeyframe || HasStateChanged(id, state))
                    {
                        frame.States.Add(state);
                        LastRecordedStates[id] = state;
                    }

                    uint phase = TrackManager.GetPhaseRgba(id);
                    uint lastPhase;
                    bool hadPhase = LastPhaseRgba.TryGetValue(id, out lastPhase);
                    if (hadPhase ? lastPhase != phase : phase != 0u)
                    {
                        LastPhaseRgba[id] = phase;
                        frame.Events.Add(new ReplayEvent
                        {
                            Kind = ReplayEventKind.PhaseChange,
                            EntityId = id,
                            Position = state.Position,
                            Relation = (byte)rel,
                            IntParam = unchecked((int)phase)
                        });
                    }
                }
            }

            // 2. Capture active vanilla missiles
            if (cfg.TrackVanillaMissiles && MyMissiles.Static != null && MySector.MainCamera != null)
            {
                MissileScratch.Clear();
                var sphere = new BoundingSphereD(MySector.MainCamera.Position, Math.Max(cfg.MaxTelemetryDistanceMeters, 10000.0));
                MyMissiles.Static.GetAllMissilesInSphere(ref sphere, MissileScratch);
                long localPlayerId = session.LocalPlayerId;

                for (int i = 0; i < MissileScratch.Count; i++)
                {
                    var missile = MissileScratch[i] as MyMissile;
                    if (missile == null || missile.Closed || missile.MarkedForClose || missile.PositionComp == null)
                        continue;

                    long id = missile.EntityId;
                    SensorRelation rel = RelationHelper.ClassifyOwner(missile.Owner, localPlayerId);
                    SeenThisSample.Add(id);

                    Vector3D pos = missile.PositionComp.GetPosition();
                    Vector3 vel = missile.LinearVelocity;
                    MatrixD wm = missile.WorldMatrix;
                    Quaternion q = Quaternion.CreateFromRotationMatrix(wm);

                    if (RegisteredEntities.Add(id))
                    {
                        var def = new ReplayEntityDef
                        {
                            EntityId = id,
                            DisplayName = "Rocket",
                            Flags = ReplayEntityFlags.SmallGrid | ReplayEntityFlags.VanillaMissile,
                            InitialRelation = (byte)rel,
                            GridSize = 0.5f,
                            LocalAabbMin = new ReplayVec3(-0.3f, -0.3f, -0.8f),
                            LocalAabbMax = new ReplayVec3(0.3f, 0.3f, 0.8f),
                            ProxyBoxes = new[]
                            {
                                new ReplayProxyBox { Center = new ReplayVec3(0f, 0f, 0f), HalfExtents = new ReplayVec3(0.25f, 0.25f, 0.75f) }
                            }
                        };
                        Enqueue(new QueuedItem { EntityDef = def });

                        frame.Events.Add(new ReplayEvent
                        {
                            Kind = ReplayEventKind.MissileSpawn,
                            EntityId = id,
                            Position = new ReplayVec3D(pos.X, pos.Y, pos.Z),
                            HalfExtents = new ReplayVec3(vel.Length(), 0f, 0f),
                            Relation = (byte)rel
                        });
                    }

                    var state = new ReplayEntityState
                    {
                        EntityId = id,
                        Position = new ReplayVec3D(pos.X, pos.Y, pos.Z),
                        Orientation = new ReplayQuat(q.X, q.Y, q.Z, q.W),
                        LinearVelocity = new ReplayVec3(vel.X, vel.Y, vel.Z),
                        BlockCount = 1,
                        Relation = (byte)rel,
                        IsAlive = true
                    };

                    if (isKeyframe || HasStateChanged(id, state))
                    {
                        frame.States.Add(state);
                        LastRecordedStates[id] = state;
                    }
                }
            }

            // 3. Emit removal states for entities that disappeared since last sample
            DeadIds.Clear();
            foreach (KeyValuePair<long, ReplayEntityState> kv in LastRecordedStates)
            {
                if (kv.Value.IsAlive && !SeenThisSample.Contains(kv.Key))
                    DeadIds.Add(kv.Key);
            }

            for (int i = 0; i < DeadIds.Count; i++)
            {
                long deadId = DeadIds[i];
                ReplayEntityState prev = LastRecordedStates[deadId];
                prev.IsAlive = false;
                prev.BlockCount = 0;
                LastRecordedStates[deadId] = prev;
                frame.States.Add(prev);
                frame.Events.Add(new ReplayEvent
                {
                    Kind = ReplayEventKind.EntityRemoved,
                    EntityId = deadId,
                    Position = prev.Position,
                    Relation = prev.Relation
                });
            }

            // 4. Drain discrete impact & damage events captured since last frame
            lock (EventLock)
            {
                if (PendingEvents.Count > 0)
                {
                    frame.Events.AddRange(PendingEvents);
                    PendingEvents.Clear();
                }
            }

            Enqueue(new QueuedItem { Frame = frame });
        }

        private static bool HasStateChanged(long id, ReplayEntityState cur)
        {
            ReplayEntityState prev;
            if (!LastRecordedStates.TryGetValue(id, out prev))
                return true;

            if (prev.IsAlive != cur.IsAlive || prev.BlockCount != cur.BlockCount || prev.Relation != cur.Relation)
                return true;

            double dx = cur.Position.X - prev.Position.X;
            double dy = cur.Position.Y - prev.Position.Y;
            double dz = cur.Position.Z - prev.Position.Z;
            if (dx * dx + dy * dy + dz * dz > 0.0025) // > 5 cm
                return true;

            float qdot = Math.Abs(cur.Orientation.X * prev.Orientation.X + cur.Orientation.Y * prev.Orientation.Y +
                                  cur.Orientation.Z * prev.Orientation.Z + cur.Orientation.W * prev.Orientation.W);
            if (qdot < 0.99995f)
                return true;

            float dvx = cur.LinearVelocity.X - prev.LinearVelocity.X;
            float dvy = cur.LinearVelocity.Y - prev.LinearVelocity.Y;
            float dvz = cur.LinearVelocity.Z - prev.LinearVelocity.Z;
            return (dvx * dvx + dvy * dvy + dvz * dvz) > 0.04f;
        }

        private static void HookEvents()
        {
            if (_eventsHooked)
                return;
            _eventsHooked = true;
            TrackManager.OnImpactRecorded += HandleImpact;
            BallisticTracker.OnImpactRecorded += HandleBallisticImpact;
            DamageHeatmapManager.OnBlockDamageRecorded += HandleBlockDamage;
        }

        private static void UnhookEvents()
        {
            if (!_eventsHooked)
                return;
            _eventsHooked = false;
            TrackManager.OnImpactRecorded -= HandleImpact;
            BallisticTracker.OnImpactRecorded -= HandleBallisticImpact;
            DamageHeatmapManager.OnBlockDamageRecorded -= HandleBlockDamage;
        }

        private static void HandleImpact(long entityId, Vector3D pos, float speed, SensorRelation rel)
        {
            if (!_isRecording)
                return;
            lock (EventLock)
            {
                PendingEvents.Add(new ReplayEvent
                {
                    Kind = ReplayEventKind.Impact,
                    EntityId = entityId,
                    Position = new ReplayVec3D(pos.X, pos.Y, pos.Z),
                    HalfExtents = new ReplayVec3(speed, 0f, 0f),
                    Relation = (byte)rel
                });
            }
        }

        private static void HandleBallisticImpact(Vector3D pos, Vector3 normal, bool isHeavy, SensorRelation rel)
        {
            if (!_isRecording)
                return;
            lock (EventLock)
            {
                PendingEvents.Add(new ReplayEvent
                {
                    Kind = ReplayEventKind.BallisticImpact,
                    Position = new ReplayVec3D(pos.X, pos.Y, pos.Z),
                    HalfExtents = new ReplayVec3(normal.X, normal.Y, normal.Z),
                    Relation = (byte)rel,
                    IntParam = isHeavy ? 1 : 0
                });
            }
        }

        private static void HandleBlockDamage(long gridId, Vector3I blockPos, Vector3 localCenter, Vector3 halfExtents, DamageSeverity severity)
        {
            if (!_isRecording)
                return;

            ReplayEventKind kind = severity == DamageSeverity.Destroyed
                ? ReplayEventKind.BlockDestroyed
                : (severity == DamageSeverity.Heavy ? ReplayEventKind.BlockHeavyDamage : ReplayEventKind.BlockLightDamage);

            lock (EventLock)
            {
                PendingEvents.Add(new ReplayEvent
                {
                    Kind = kind,
                    EntityId = gridId,
                    Position = new ReplayVec3D(localCenter.X, localCenter.Y, localCenter.Z),
                    HalfExtents = new ReplayVec3(halfExtents.X, halfExtents.Y, halfExtents.Z),
                    IntParam = blockPos.GetHashCode()
                });
            }
        }

        private static void Enqueue(QueuedItem item)
        {
            lock (QueueLock)
            {
                // Safety bound against disk stall
                if (WriteQueue.Count < 4096)
                    WriteQueue.Enqueue(item);
            }
            QueueSignal.Set();
        }

        private static void WriterLoop()
        {
            while (true)
            {
                QueuedItem item;
                bool hasItem = false;
                lock (QueueLock)
                {
                    if (WriteQueue.Count > 0)
                    {
                        item = WriteQueue.Dequeue();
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
                        Log.Error(ex, "ReplayRecorder.WriterLoop");
                        _isRecording = false;
                        break;
                    }
                    continue;
                }

                if (_stopRequested)
                    break;

                QueueSignal.WaitOne(100);
            }
        }

        public static void ResetSession()
        {
            Stop("session unloaded");
            _autoStartAttempted = false;
        }

        private static string SanitizeFileName(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            char[] chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0 || chars[i] == ' ')
                    chars[i] = '_';
            }
            string s = new string(chars);
            return s.Length > 36 ? s.Substring(0, 36) : s;
        }
    }
}
