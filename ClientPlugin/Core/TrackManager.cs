using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;
using VRageRender;

namespace SESensorView.Core
{
    internal struct TrailSample
    {
        public Vector3D Position;
        public float Speed;
        public float GLoad;
        public double SimTimeSeconds;
        public uint PhaseRgba; // Phase 6B: packed 0xAARRGGBB script phase color, 0 = team color
    }

    internal struct ImpactMarker
    {
        public Vector3D Position;
        public float Radius;
        public SensorRelation Relation;
        public double SimTimeSeconds;
    }

    internal struct GridRenderSnapshot
    {
        public MatrixD WorldMatrix;
        public Vector3 HalfExtents;
        public Vector4 Color;
        public uint[] RenderObjectIds;
    }

    internal sealed class TrackedObject
    {
        public long EntityId;
        public string Name;
        public bool IsVanillaMissile;
        public bool IsSmallGrid;
        public bool IsFromServer;
        public SensorRelation Relation;

        public Vector3D LastPosition;
        public Vector3D LastVelocity;
        public float Speed;
        public float GLoad;
        public float ObservedLateralAccel;
        public int LastBlocksCount;
        public double LastImpactEventSimTime = -10.0;
        public double FirstSeenSimTime;
        public double LastSeenSimTime;

        public bool IsAlive = true;
        public readonly List<TrailSample> Samples = new List<TrailSample>(128);
        public int TicksSinceLastSample;

        // Phase 6B: opt-in PB script phase (string only reallocated on phase change)
        public string ActivePhase;
        public uint PhaseRgba;
        public int PhasePollCountdown;
    }

    internal static class TrackManager
    {
        private const double FixedDt = 1.0 / 60.0;
        private const float StandardGravity = 9.81f;
        private const double ImpactCooldownSeconds = 1.5;

        private static readonly Dictionary<long, TrackedObject> Tracks = new Dictionary<long, TrackedObject>(128);
        private static readonly List<ImpactMarker> Impacts = new List<ImpactMarker>(64);
        private static readonly HashSet<long> SeenThisTick = new HashSet<long>();
        private static readonly List<long> ToRemove = new List<long>(32);
        private static readonly List<MyEntity> MissileScratch = new List<MyEntity>(64);
        private static readonly List<GridRenderSnapshot> RenderScratch = new List<GridRenderSnapshot>(128);
        private static readonly List<uint> RenderIdScratch = new List<uint>(8);

        private static volatile GridRenderSnapshot[] _renderSnapshots = new GridRenderSnapshot[0];
        private static double _simTimeSeconds;

        public static IReadOnlyCollection<TrackedObject> ActiveTracks => Tracks.Values;

        /// <summary>Current script phase color (Phase 6B) for a tracked entity; 0 when untagged or not tracked.</summary>
        public static uint GetPhaseRgba(long entityId)
        {
            TrackedObject t;
            return Tracks.TryGetValue(entityId, out t) ? t.PhaseRgba : 0u;
        }
        public static IReadOnlyList<ImpactMarker> ActiveImpacts => Impacts;
        public static GridRenderSnapshot[] RenderSnapshots => _renderSnapshots;
        public static double CurrentSimTime => _simTimeSeconds;
        public static event Action<long, Vector3D, float, SensorRelation> OnImpactRecorded;

        private static uint[] CollectRenderObjectIds(MyCubeGrid grid)
        {
            if (grid == null || grid.Render == null)
                return null;

            uint[] raw = grid.Render.RenderObjectIDs;
            if (raw == null || raw.Length == 0)
                return null;

            RenderIdScratch.Clear();
            for (int i = 0; i < raw.Length; i++)
            {
                uint id = raw[i];
                if (id != uint.MaxValue)
                    RenderIdScratch.Add(id);
            }

            return RenderIdScratch.Count > 0 ? RenderIdScratch.ToArray() : null;
        }

        public static void Clear()
        {
            Tracks.Clear();
            Impacts.Clear();
            SeenThisTick.Clear();
            ToRemove.Clear();
            MissileScratch.Clear();
            _renderSnapshots = new GridRenderSnapshot[0];
        }

        public static void ResetSession()
        {
            Clear();
            _simTimeSeconds = 0.0;
        }

        public static void UpdateSimulationTick()
        {
            _simTimeSeconds += FixedDt;

            Config cfg = Config.Current;
            if (!cfg.Enabled)
            {
                if (_renderSnapshots.Length > 0)
                    _renderSnapshots = new GridRenderSnapshot[0];
                return;
            }

            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return;

            SeenThisTick.Clear();
            RenderScratch.Clear();

            // 1. Scan local grids
            var entities = MyEntities.GetEntities();
            if (entities != null)
            {
                foreach (MyEntity entity in entities)
                {
                    var grid = entity as MyCubeGrid;
                    if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview)
                        continue;

                    bool isSmall = grid.GridSizeEnum == MyCubeSize.Small;
                    SensorRelation rel = RelationHelper.ClassifyGrid(grid);

                    // Always include visible non-preview grids in Phase 2/5A shader highlight pass (even if static/no physics)
                    if (cfg.EnableSensorShader && grid.PositionComp != null)
                    {
                        BoundingBox localBox = grid.PositionComp.LocalAABB;
                        Vector3 halfExtents = (localBox.Max - localBox.Min) * 0.5f;
                        if (halfExtents.X > 0.1f && halfExtents.Y > 0.1f && halfExtents.Z > 0.1f)
                        {
                            Vector3 localCenter = (localBox.Min + localBox.Max) * 0.5f;
                            MatrixD wm = grid.WorldMatrix;
                            wm.Translation = Vector3D.Transform((Vector3D)localCenter, wm);
                            uint[] roIds = CollectRenderObjectIds(grid);
                            RenderScratch.Add(new GridRenderSnapshot
                            {
                                WorldMatrix = wm,
                                HalfExtents = halfExtents,
                                Color = RelationHelper.GetVector4Color(rel, 1.0f),
                                RenderObjectIds = roIds
                            });
                        }
                    }

                    if (grid.Physics == null)
                        continue;

                    if (cfg.TrackFilter == GridTrackFilter.SmallGridsOnly && !isSmall)
                        continue;

                    Vector3D vel = grid.Physics.LinearVelocity;
                    float speed = (float)vel.Length();

                    bool alreadyTracked = Tracks.ContainsKey(grid.EntityId);
                    if (!alreadyTracked)
                    {
                        if (Tracks.Count >= cfg.MaxTrackedObjects)
                            continue;

                        if (cfg.TrackFilter != GridTrackFilter.AllGrids && speed < cfg.MinSpeedMetersPerSec)
                            continue;
                    }

                    Vector3D pos = grid.PositionComp != null ? grid.PositionComp.WorldAABB.Center : grid.WorldMatrix.Translation;
                    string name = string.IsNullOrEmpty(grid.DisplayName) ? "Grid " + grid.EntityId : grid.DisplayName;

                    if (cfg.ShowPhaseColors)
                    {
                        TrackedObject phaseTrack;
                        if (Tracks.TryGetValue(grid.EntityId, out phaseTrack) && --phaseTrack.PhasePollCountdown <= 0)
                        {
                            phaseTrack.PhasePollCountdown = ScriptPhaseParser.PollIntervalTicks;
                            ScriptPhaseParser.Poll(grid, phaseTrack);
                        }
                    }

                    UpdateTrack(grid.EntityId, name, false, isSmall, false, rel, pos, vel, speed, grid.BlocksCount, cfg);
                    SeenThisTick.Add(grid.EntityId);
                }
            }

            // 2. Scan vanilla rockets / missiles
            if (cfg.TrackVanillaMissiles && MyMissiles.Static != null && MySector.MainCamera != null)
            {
                MissileScratch.Clear();
                var sphere = new BoundingSphereD(MySector.MainCamera.Position, Math.Max(cfg.MaxTelemetryDistanceMeters, 10000.0));
                MyMissiles.Static.GetAllMissilesInSphere(ref sphere, MissileScratch);
                long localPlayerId = session.LocalPlayerId;

                for (int i = 0; i < MissileScratch.Count; i++)
                {
                    var missile = MissileScratch[i] as MyMissile;
                    if (missile == null || missile.Closed || missile.MarkedForClose)
                        continue;

                    if (!Tracks.ContainsKey(missile.EntityId) && Tracks.Count >= cfg.MaxTrackedObjects)
                        continue;

                    Vector3D pos = missile.PositionComp != null ? missile.PositionComp.GetPosition() : Vector3D.Zero;
                    Vector3D vel = missile.LinearVelocity;
                    float speed = (float)vel.Length();
                    SensorRelation rel = RelationHelper.ClassifyOwner(missile.Owner, localPlayerId);

                    UpdateTrack(missile.EntityId, AmmoNameHelper.ResolveMissile(missile.AmmoDefinition, missile.AmmoMagazineDefinition, "Rocket"), true, true, false, rel, pos, vel, speed, 1, cfg);
                    SeenThisTick.Add(missile.EntityId);
                }
            }

            // Publish thread-safe snapshot for Phase 2 DX11 grid highlight pass
            _renderSnapshots = RenderScratch.Count > 0 ? RenderScratch.ToArray() : new GridRenderSnapshot[0];

            // 3. Mark destroyed/disappeared local tracks & prune expired trails/impacts
            double cutoff = _simTimeSeconds - cfg.TrailLifetimeSeconds;
            ToRemove.Clear();
            foreach (KeyValuePair<long, TrackedObject> kv in Tracks)
            {
                TrackedObject track = kv.Value;

                // Server-synced tracks are updated by packet arrivals; expire if stale (> 1.5s without update)
                if (track.IsFromServer)
                {
                    if (track.IsAlive && (_simTimeSeconds - track.LastSeenSimTime) > 1.5)
                        track.IsAlive = false;
                }
                else if (track.IsAlive && !SeenThisTick.Contains(kv.Key))
                {
                    track.IsAlive = false;
                    RecordImpact(track, track.LastPosition);
                    track.Samples.Add(new TrailSample
                    {
                        Position = track.LastPosition,
                        Speed = track.Speed,
                        GLoad = track.GLoad,
                        SimTimeSeconds = _simTimeSeconds,
                        PhaseRgba = track.PhaseRgba
                    });
                }

                int removeCount = 0;
                while (removeCount < track.Samples.Count && track.Samples[removeCount].SimTimeSeconds < cutoff)
                    removeCount++;
                if (removeCount > 0)
                    track.Samples.RemoveRange(0, removeCount);

                if (!track.IsAlive && track.Samples.Count == 0)
                    ToRemove.Add(kv.Key);
            }

            for (int i = 0; i < ToRemove.Count; i++)
                Tracks.Remove(ToRemove[i]);

            double impactCutoff = _simTimeSeconds - Math.Min(cfg.TrailLifetimeSeconds, cfg.ImpactMarkerLifetimeSeconds);
            for (int i = Impacts.Count - 1; i >= 0; i--)
            {
                if (Impacts[i].SimTimeSeconds < impactCutoff)
                    Impacts.RemoveAt(i);
            }
        }

        /// <summary>
        /// Called by ClientMpSync when a server-truth track snapshot arrives from the Torch companion plugin.
        /// </summary>
        public static void IngestServerTrack(
            long entityId,
            string name,
            bool isVanillaMissile,
            bool isSmallGrid,
            long ownerId,
            Vector3D pos,
            Vector3D vel)
        {
            Config cfg = Config.Current;
            if (!cfg.Enabled || !cfg.UseServerSync)
                return;

            long localPlayerId = MySession.Static != null ? MySession.Static.LocalPlayerId : 0L;
            SensorRelation rel = RelationHelper.ClassifyOwner(ownerId, localPlayerId);
            float speed = (float)vel.Length();

            if (!Tracks.ContainsKey(entityId) && Tracks.Count >= cfg.MaxTrackedObjects)
                return;

            UpdateTrack(entityId, name, isVanillaMissile, isSmallGrid, true, rel, pos, vel, speed, -1, cfg);
        }

        public static void IngestServerImpact(Vector3D pos, bool isSmallGrid, long ownerId)
        {
            Config cfg = Config.Current;
            if (!cfg.Enabled || !cfg.UseServerSync)
                return;

            long localPlayerId = MySession.Static != null ? MySession.Static.LocalPlayerId : 0L;
            SensorRelation rel = RelationHelper.ClassifyOwner(ownerId, localPlayerId);
            Impacts.Add(new ImpactMarker
            {
                Position = pos,
                Radius = isSmallGrid ? 2.5f : 6.0f,
                Relation = rel,
                SimTimeSeconds = _simTimeSeconds
            });
            if (Impacts.Count > 128)
                Impacts.RemoveAt(0);
        }

        private static void UpdateTrack(
            long entityId,
            string name,
            bool isVanillaMissile,
            bool isSmallGrid,
            bool isFromServer,
            SensorRelation relation,
            Vector3D pos,
            Vector3D vel,
            float speed,
            int blocksCount,
            Config cfg)
        {
            TrackedObject track;
            if (!Tracks.TryGetValue(entityId, out track))
            {
                track = new TrackedObject
                {
                    EntityId = entityId,
                    Name = name,
                    IsVanillaMissile = isVanillaMissile,
                    IsSmallGrid = isSmallGrid,
                    IsFromServer = isFromServer,
                    Relation = relation,
                    LastPosition = pos,
                    LastVelocity = vel,
                    Speed = speed,
                    GLoad = 0f,
                    ObservedLateralAccel = 0f,
                    LastBlocksCount = blocksCount,
                    FirstSeenSimTime = _simTimeSeconds,
                    LastSeenSimTime = _simTimeSeconds,
                    IsAlive = true,
                    TicksSinceLastSample = cfg.SampleIntervalTicks
                };
                Tracks[entityId] = track;
            }
            else
            {
                if (!ReferenceEquals(track.Name, name))
                    track.Name = name;

                // B1: Custom PB missile impact detection (sudden deceleration OR block-count drop while moving)
                if (!isFromServer && isSmallGrid && !isVanillaMissile &&
                    (_simTimeSeconds - track.LastImpactEventSimTime) >= ImpactCooldownSeconds)
                {
                    float speedDrop = track.Speed - speed;
                    bool sharpDecel = track.Speed > 40.0f && speedDrop >= cfg.ImpactDecelThresholdMps;
                    bool blockDrop = blocksCount >= 0 && track.LastBlocksCount > 0 &&
                                     track.Speed > 15.0f &&
                                     (track.LastBlocksCount - blocksCount) >= cfg.ImpactBlockDropThreshold;

                    if (sharpDecel || blockDrop)
                    {
                        RecordImpact(track, pos);
                    }
                }

                double dt = Math.Max(_simTimeSeconds - track.LastSeenSimTime, FixedDt);
                Vector3D dv = vel - track.LastVelocity;
                float rawG = (float)(dv.Length() / dt) / StandardGravity;
                track.GLoad = track.GLoad * 0.7f + rawG * 0.3f;

                if (speed > 1.0f && (_simTimeSeconds - track.FirstSeenSimTime) > 0.05)
                {
                    Vector3D accel = dv / dt;
                    if (isVanillaMissile)
                    {
                        MyEntity missileEnt;
                        if (MyEntities.TryGetEntityById(entityId, out missileEnt))
                        {
                            var missile = missileEnt as MyMissile;
                            var ammoDef = missile != null ? missile.AmmoDefinition as MyMissileAmmoDefinition : null;
                            if (ammoDef != null && ammoDef.MissileGravityEnabled)
                            {
                                accel -= MyGravityProviderSystem.CalculateNaturalGravityInPoint(pos);
                            }
                        }
                    }

                    Vector3D vDir = vel / speed;
                    Vector3D accelPerp = accel - vDir * Vector3D.Dot(accel, vDir);
                    float rawLatAccel = (float)accelPerp.Length();
                    if (rawLatAccel < 2000.0f)
                    {
                        if (rawLatAccel > track.ObservedLateralAccel)
                            track.ObservedLateralAccel = track.ObservedLateralAccel * 0.4f + rawLatAccel * 0.6f;
                        else
                            track.ObservedLateralAccel = track.ObservedLateralAccel * 0.92f + rawLatAccel * 0.08f;
                    }
                }
                else if (speed <= 1.0f)
                {
                    track.ObservedLateralAccel *= 0.85f;
                }

                track.Name = name;
                track.Relation = relation;
                track.IsFromServer = isFromServer;
                track.LastPosition = pos;
                track.LastVelocity = vel;
                track.Speed = speed;
                if (blocksCount >= 0)
                    track.LastBlocksCount = blocksCount;
                track.LastSeenSimTime = _simTimeSeconds;
                track.IsAlive = true;
            }

            track.TicksSinceLastSample++;
            if (isFromServer || track.TicksSinceLastSample >= cfg.SampleIntervalTicks)
            {
                track.TicksSinceLastSample = 0;

                if (track.Samples.Count == 0 || Vector3D.DistanceSquared(track.Samples[track.Samples.Count - 1].Position, pos) > 0.04)
                {
                    track.Samples.Add(new TrailSample
                    {
                        Position = pos,
                        Speed = speed,
                        GLoad = track.GLoad,
                        SimTimeSeconds = _simTimeSeconds,
                        PhaseRgba = track.PhaseRgba
                    });

                    if (track.Samples.Count > cfg.MaxTrailPoints)
                        track.Samples.RemoveAt(0);
                }
            }
        }

        private static void RecordImpact(TrackedObject track, Vector3D pos)
        {
            track.LastImpactEventSimTime = _simTimeSeconds;
            Impacts.Add(new ImpactMarker
            {
                Position = pos,
                Radius = track.IsSmallGrid ? 2.5f : 6.0f,
                Relation = track.Relation,
                SimTimeSeconds = _simTimeSeconds
            });
            OnImpactRecorded?.Invoke(track.EntityId, pos, track.Speed, track.Relation);
            if (Impacts.Count > 128)
                Impacts.RemoveAt(0);
        }
    }
}
