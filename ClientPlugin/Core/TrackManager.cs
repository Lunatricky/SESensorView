using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;

namespace SESensorView.Core
{
    internal struct TrailSample
    {
        public Vector3D Position;
        public float Speed;
        public float GLoad;
        public double SimTimeSeconds;
    }

    internal sealed class TrackedObject
    {
        public long EntityId;
        public string Name;
        public bool IsVanillaMissile;
        public bool IsSmallGrid;
        public SensorRelation Relation;

        public Vector3D LastPosition;
        public Vector3D LastVelocity;
        public float Speed;
        public float GLoad;
        public double FirstSeenSimTime;
        public double LastSeenSimTime;

        public bool IsAlive = true;
        public bool HasImpact;
        public Vector3D ImpactPosition;
        public double ImpactSimTime;

        public readonly List<TrailSample> Samples = new List<TrailSample>(128);
        public int TicksSinceLastSample;
    }

    internal static class TrackManager
    {
        private const double FixedDt = 1.0 / 60.0;
        private const float StandardGravity = 9.81f;

        private static readonly Dictionary<long, TrackedObject> Tracks = new Dictionary<long, TrackedObject>(128);
        private static readonly HashSet<long> SeenThisTick = new HashSet<long>();
        private static readonly List<long> ToRemove = new List<long>(32);
        private static readonly List<MyEntity> MissileScratch = new List<MyEntity>(64);

        private static double _simTimeSeconds;

        public static IReadOnlyCollection<TrackedObject> ActiveTracks => Tracks.Values;
        public static double CurrentSimTime => _simTimeSeconds;

        public static void Clear()
        {
            Tracks.Clear();
            SeenThisTick.Clear();
            ToRemove.Clear();
            MissileScratch.Clear();
        }

        public static void ResetSession()
        {
            Clear();
            _simTimeSeconds = 0.0;
        }

        /// <summary>
        /// Called once per executed simulation tick (60 Hz sim cadence) from MySession.Update postfix.
        /// </summary>
        public static void UpdateSimulationTick()
        {
            _simTimeSeconds += FixedDt;

            Config cfg = Config.Current;
            if (!cfg.Enabled)
                return;

            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return;

            SeenThisTick.Clear();

            // 1. Scan grids
            var entities = MyEntities.GetEntities();
            if (entities != null)
            {
                foreach (MyEntity entity in entities)
                {
                    var grid = entity as MyCubeGrid;
                    if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview)
                        continue;

                    if (grid.Physics == null)
                        continue;

                    bool isSmall = grid.GridSizeEnum == MyCubeSize.Small;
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
                    SensorRelation rel = RelationHelper.ClassifyGrid(grid);
                    string name = string.IsNullOrEmpty(grid.DisplayName) ? "Grid " + grid.EntityId : grid.DisplayName;

                    UpdateTrack(grid.EntityId, name, false, isSmall, rel, pos, vel, speed, cfg);
                    SeenThisTick.Add(grid.EntityId);
                }
            }

            // 2. Scan vanilla rockets / missiles (if enabled and MyMissiles is active)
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

                    UpdateTrack(missile.EntityId, "Rocket", true, true, rel, pos, vel, speed, cfg);
                    SeenThisTick.Add(missile.EntityId);
                }
            }

            // 3. Detect disappeared / destroyed entities -> mark impact, and prune expired trails
            ToRemove.Clear();
            foreach (KeyValuePair<long, TrackedObject> kv in Tracks)
            {
                TrackedObject track = kv.Value;
                if (track.IsAlive && !SeenThisTick.Contains(kv.Key))
                {
                    track.IsAlive = false;
                    track.HasImpact = true;
                    track.ImpactPosition = track.LastPosition;
                    track.ImpactSimTime = _simTimeSeconds;

                    // Append final point right at impact
                    track.Samples.Add(new TrailSample
                    {
                        Position = track.LastPosition,
                        Speed = track.Speed,
                        GLoad = track.GLoad,
                        SimTimeSeconds = _simTimeSeconds
                    });
                }

                // Prune old trail points beyond TrailLifetimeSeconds
                double cutoff = _simTimeSeconds - cfg.TrailLifetimeSeconds;
                int removeCount = 0;
                while (removeCount < track.Samples.Count && track.Samples[removeCount].SimTimeSeconds < cutoff)
                    removeCount++;
                if (removeCount > 0)
                    track.Samples.RemoveRange(0, removeCount);

                // Drop dead tracks once their trail & impact marker have aged out
                if (!track.IsAlive && track.Samples.Count == 0 && (_simTimeSeconds - track.ImpactSimTime) > cfg.TrailLifetimeSeconds)
                {
                    ToRemove.Add(kv.Key);
                }
            }

            for (int i = 0; i < ToRemove.Count; i++)
                Tracks.Remove(ToRemove[i]);
        }

        private static void UpdateTrack(
            long entityId,
            string name,
            bool isVanillaMissile,
            bool isSmallGrid,
            SensorRelation relation,
            Vector3D pos,
            Vector3D vel,
            float speed,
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
                    Relation = relation,
                    LastPosition = pos,
                    LastVelocity = vel,
                    Speed = speed,
                    GLoad = 0f,
                    FirstSeenSimTime = _simTimeSeconds,
                    LastSeenSimTime = _simTimeSeconds,
                    IsAlive = true,
                    TicksSinceLastSample = cfg.SampleIntervalTicks // sample immediately on first tick
                };
                Tracks[entityId] = track;
            }
            else
            {
                Vector3D dv = vel - track.LastVelocity;
                float rawG = (float)(dv.Length() / FixedDt) / StandardGravity;
                // Smooth G-load slightly so Havok jitter doesn't flicker the readout
                track.GLoad = track.GLoad * 0.7f + rawG * 0.3f;

                track.Name = name;
                track.Relation = relation;
                track.LastPosition = pos;
                track.LastVelocity = vel;
                track.Speed = speed;
                track.LastSeenSimTime = _simTimeSeconds;
                track.IsAlive = true;
            }

            track.TicksSinceLastSample++;
            if (track.TicksSinceLastSample >= cfg.SampleIntervalTicks)
            {
                track.TicksSinceLastSample = 0;

                // Skip duplicate points when stationary to preserve trail budget
                if (track.Samples.Count == 0 || Vector3D.DistanceSquared(track.Samples[track.Samples.Count - 1].Position, pos) > 0.04)
                {
                    track.Samples.Add(new TrailSample
                    {
                        Position = pos,
                        Speed = speed,
                        GLoad = track.GLoad,
                        SimTimeSeconds = _simTimeSeconds
                    });

                    if (track.Samples.Count > cfg.MaxTrailPoints)
                        track.Samples.RemoveAt(0);
                }
            }
        }
    }
}
