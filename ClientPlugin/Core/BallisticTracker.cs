using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.ModAPI;
using VRageMath;

namespace SESensorView.Core
{
    internal struct BallisticKey : IEquatable<BallisticKey>
    {
        public readonly long Ox;
        public readonly long Oy;
        public readonly long Oz;
        public readonly int AmmoHash;

        public BallisticKey(Vector3D origin, int ammoHash)
        {
            Ox = (long)Math.Round(origin.X * 100.0);
            Oy = (long)Math.Round(origin.Y * 100.0);
            Oz = (long)Math.Round(origin.Z * 100.0);
            AmmoHash = ammoHash;
        }

        public bool Equals(BallisticKey other)
        {
            return Ox == other.Ox && Oy == other.Oy && Oz == other.Oz && AmmoHash == other.AmmoHash;
        }

        public override bool Equals(object obj)
        {
            return obj is BallisticKey && Equals((BallisticKey)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int h = Ox.GetHashCode();
                h = (h * 397) ^ Oy.GetHashCode();
                h = (h * 397) ^ Oz.GetHashCode();
                h = (h * 397) ^ AmmoHash;
                return h;
            }
        }
    }

    internal sealed class BallisticTrack
    {
        public BallisticKey Key;
        public string AmmoLabel;
        public bool IsHeavy;
        public SensorRelation Relation;
        public long FiringGridEntityId;
        public long FiringOwnerEntityId;

        public Vector3D Origin;
        public Vector3D LastPosition;
        public Vector3D LastVelocity;
        public float Speed;

        public double FirstSeenSimTime;
        public double LastSeenSimTime;
        public bool IsAlive;
        public bool HasHit;

        public readonly List<Vector3D> Points = new List<Vector3D>(32);

        public void Reset()
        {
            AmmoLabel = null;
            IsHeavy = false;
            Relation = SensorRelation.Neutral;
            FiringGridEntityId = 0L;
            FiringOwnerEntityId = 0L;
            Origin = Vector3D.Zero;
            LastPosition = Vector3D.Zero;
            LastVelocity = Vector3D.Zero;
            Speed = 0f;
            FirstSeenSimTime = 0.0;
            LastSeenSimTime = 0.0;
            IsAlive = false;
            HasHit = false;
            Points.Clear();
        }
    }

    internal struct BallisticImpact
    {
        public Vector3D Position;
        public Vector3 Normal;
        public bool IsHeavy;
        public SensorRelation Relation;
        public double SimTimeSeconds;
    }

    internal static class BallisticTracker
    {
        private const int MaxTrackedProjectiles = 512;
        private const int MaxPointsPerProjectile = 64;
        private const int MaxImpacts = 256;
        private const float RapidFireTrailLifetimeSeconds = 12.0f;

        private static readonly Dictionary<BallisticKey, BallisticTrack> ActiveMap = new Dictionary<BallisticKey, BallisticTrack>(256);
        private static readonly List<BallisticTrack> TrackList = new List<BallisticTrack>(256);
        private static readonly Stack<BallisticTrack> Pool = new Stack<BallisticTrack>(256);
        private static readonly HashSet<BallisticKey> SeenThisTick = new HashSet<BallisticKey>();
        private static readonly List<BallisticImpact> Impacts = new List<BallisticImpact>(128);
        private static readonly Dictionary<string, AmmoMeta> AmmoCache = new Dictionary<string, AmmoMeta>(32, StringComparer.OrdinalIgnoreCase);

        private struct AmmoMeta
        {
            public string Label;
            public bool IsHeavy;
            public int Hash;
        }

        private static bool _hitHooked;

        public static IReadOnlyList<BallisticTrack> ActiveTracks => TrackList;
        public static IReadOnlyList<BallisticImpact> ActiveImpacts => Impacts;

        /// <summary>Raised for each ballistic hit (position, surface normal, heavy round, shooter relation). Used by the replay recorder.</summary>
        public static event Action<Vector3D, Vector3, bool, SensorRelation> OnImpactRecorded;

        public static void UpdateSimulationTick()
        {
            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return;

            Config cfg = Config.Current;
            if (!cfg.Enabled || !cfg.TrackBallistics)
                return;

            MyProjectiles projectiles = MyProjectiles.Static;
            if (projectiles == null)
                return;

            EnsureHitInterceptor(projectiles);

            double now = TrackManager.CurrentSimTime;
            long localPlayerId = session.LocalPlayerId;
            SeenThisTick.Clear();

            int count = projectiles.GetAllProjectileCount();
            for (int i = 0; i < count; i++)
            {
                MyProjectileInfo info = projectiles.GetProjectile(i);
                AmmoMeta meta = ClassifyAmmo(info.ProjectileAmmoDefinition);
                var key = new BallisticKey(info.Origin, meta.Hash);
                SeenThisTick.Add(key);

                BallisticTrack track;
                if (!ActiveMap.TryGetValue(key, out track))
                {
                    if (TrackList.Count >= MaxTrackedProjectiles)
                        EvictOldestTrack();

                    track = Pool.Count > 0 ? Pool.Pop() : new BallisticTrack();
                    track.Reset();
                    track.Key = key;
                    track.AmmoLabel = meta.Label;
                    track.IsHeavy = meta.IsHeavy;
                    track.Relation = ClassifyShooter(ref info, localPlayerId);
                    ResolveFiringEntities(ref info, out track.FiringGridEntityId, out track.FiringOwnerEntityId);
                    track.Origin = info.Origin;
                    track.LastPosition = info.Position;
                    track.LastVelocity = info.Velocity;
                    track.Speed = (float)info.Velocity.Length();
                    track.FirstSeenSimTime = now;
                    track.LastSeenSimTime = now;
                    track.IsAlive = true;

                    track.Points.Add(info.Origin);
                    if (Vector3D.DistanceSquared(info.Origin, info.Position) > 0.25)
                        track.Points.Add(info.Position);

                    ActiveMap[key] = track;
                    TrackList.Add(track);
                }
                else
                {
                    track.LastPosition = info.Position;
                    track.LastVelocity = info.Velocity;
                    track.Speed = (float)info.Velocity.Length();
                    track.LastSeenSimTime = now;
                    track.IsAlive = true;

                    int pts = track.Points.Count;
                    double minStepSq = track.IsHeavy ? 4.0 : 16.0;
                    if (pts == 0 || Vector3D.DistanceSquared(track.Points[pts - 1], info.Position) >= minStepSq)
                    {
                        if (pts >= MaxPointsPerProjectile)
                            track.Points.RemoveAt(0);
                        track.Points.Add(info.Position);
                    }
                }
            }

            // Mark missing projectiles dead and prune expired trails
            double heavyLifetime = cfg.TrailLifetimeSeconds;
            double lightLifetime = Math.Min(cfg.TrailLifetimeSeconds, RapidFireTrailLifetimeSeconds);

            for (int i = TrackList.Count - 1; i >= 0; i--)
            {
                BallisticTrack t = TrackList[i];
                if (t.IsAlive && !SeenThisTick.Contains(t.Key))
                    t.IsAlive = false;

                double maxAge = t.IsHeavy ? heavyLifetime : lightLifetime;
                if (!t.IsAlive && (now - t.LastSeenSimTime) > maxAge)
                {
                    ActiveMap.Remove(t.Key);
                    TrackList.RemoveAt(i);
                    t.Reset();
                    if (Pool.Count < MaxTrackedProjectiles)
                        Pool.Push(t);
                }
            }

            // Prune expired ballistic impact ticks (short-lived hit markers)
            double impactHeavyLifetime = Math.Min(heavyLifetime, cfg.ImpactMarkerLifetimeSeconds);
            double impactLightLifetime = Math.Min(impactHeavyLifetime, 4.0);
            for (int i = Impacts.Count - 1; i >= 0; i--)
            {
                double maxAge = Impacts[i].IsHeavy ? impactHeavyLifetime : impactLightLifetime;
                if ((now - Impacts[i].SimTimeSeconds) > maxAge)
                    Impacts.RemoveAt(i);
            }
        }

        private static void EnsureHitInterceptor(MyProjectiles projectiles)
        {
            if (_hitHooked || projectiles == null)
                return;

            _hitHooked = true;
            projectiles.AddOnHitInterceptor(50, OnProjectileHit);
        }

        private static void OnProjectileHit(ref MyProjectileInfo projectile, ref MyProjectileHitInfo hitInfo)
        {
            Config cfg = Config.Current;
            if (!cfg.Enabled || !cfg.TrackBallistics)
                return;

            try
            {
                double now = TrackManager.CurrentSimTime;
                AmmoMeta meta = ClassifyAmmo(projectile.ProjectileAmmoDefinition);
                var key = new BallisticKey(projectile.Origin, meta.Hash);

                SensorRelation rel;
                BallisticTrack track;
                if (ActiveMap.TryGetValue(key, out track))
                {
                    rel = track.Relation;
                    track.LastPosition = hitInfo.HitPosition;
                    track.LastSeenSimTime = now;
                    track.IsAlive = false;
                    track.HasHit = true;
                    if (track.Points.Count == 0 || Vector3D.DistanceSquared(track.Points[track.Points.Count - 1], hitInfo.HitPosition) > 0.04)
                    {
                        if (track.Points.Count >= MaxPointsPerProjectile)
                            track.Points.RemoveAt(0);
                        track.Points.Add(hitInfo.HitPosition);
                    }
                }
                else
                {
                    long localPlayerId = MySession.Static != null ? MySession.Static.LocalPlayerId : 0L;
                    rel = ClassifyShooter(ref projectile, localPlayerId);
                }

                if (Impacts.Count >= MaxImpacts)
                    Impacts.RemoveAt(0);

                Impacts.Add(new BallisticImpact
                {
                    Position = hitInfo.HitPosition,
                    Normal = hitInfo.HitNormal.LengthSquared() > 0.001f ? Vector3.Normalize(hitInfo.HitNormal) : Vector3.Up,
                    IsHeavy = meta.IsHeavy,
                    Relation = rel,
                    SimTimeSeconds = now
                });

                OnImpactRecorded?.Invoke(hitInfo.HitPosition, Impacts[Impacts.Count - 1].Normal, meta.IsHeavy, rel);
            }
            catch
            {
                // Never interfere with projectile hit processing
            }
        }

        private static void EvictOldestTrack()
        {
            int victimIdx = -1;
            double oldestTime = double.MaxValue;

            // Prefer evicting dead rapid-fire tracks first
            for (int i = 0; i < TrackList.Count; i++)
            {
                BallisticTrack t = TrackList[i];
                double score = t.LastSeenSimTime + (t.IsAlive ? 1000.0 : 0.0) + (t.IsHeavy ? 500.0 : 0.0);
                if (score < oldestTime)
                {
                    oldestTime = score;
                    victimIdx = i;
                }
            }

            if (victimIdx >= 0)
            {
                BallisticTrack victim = TrackList[victimIdx];
                ActiveMap.Remove(victim.Key);
                TrackList.RemoveAt(victimIdx);
                victim.Reset();
                if (Pool.Count < MaxTrackedProjectiles)
                    Pool.Push(victim);
            }
        }

        private static void ResolveFiringEntities(ref MyProjectileInfo info, out long gridId, out long ownerId)
        {
            gridId = 0L;
            ownerId = 0L;
            IMyEntity a = info.OwnerEntity;
            IMyEntity b = info.OwnerEntityAbsolute;
            gridId = GridIdOf(a);
            if (gridId == 0L)
                gridId = GridIdOf(b);

            IMyEntity owner = b ?? a;
            if (owner != null)
                ownerId = owner.EntityId;
        }

        private static long GridIdOf(IMyEntity e)
        {
            if (e == null)
                return 0L;
            var block = e as MyCubeBlock;
            if (block != null)
                return block.CubeGrid != null ? block.CubeGrid.EntityId : 0L;
            var grid = e as MyCubeGrid;
            if (grid != null)
                return grid.EntityId;
            return 0L;
        }

        private static SensorRelation ClassifyShooter(ref MyProjectileInfo info, long localPlayerId)
        {
            if (info.OwningPlayer != 0UL && MySession.Static != null && MySession.Static.Players != null)
            {
                long identityId = MySession.Static.Players.TryGetIdentityId(info.OwningPlayer);
                if (identityId != 0L)
                    return RelationHelper.ClassifyOwner(identityId, localPlayerId);
            }

            IMyEntity owner = info.OwnerEntity ?? info.OwnerEntityAbsolute;
            if (owner != null)
            {
                var block = owner as MyCubeBlock;
                if (block != null)
                {
                    if (block.OwnerId != 0L)
                        return RelationHelper.ClassifyOwner(block.OwnerId, localPlayerId);
                    if (block.CubeGrid != null)
                        return RelationHelper.ClassifyGrid(block.CubeGrid);
                }

                var grid = owner as MyCubeGrid;
                if (grid != null)
                    return RelationHelper.ClassifyGrid(grid);
            }

            return SensorRelation.Neutral;
        }

        private static AmmoMeta ClassifyAmmo(MyDefinitionBase ammoDef)
        {
            string subtype = ammoDef != null ? (ammoDef.Id.SubtypeName ?? string.Empty) : string.Empty;
            AmmoMeta cached;
            if (AmmoCache.TryGetValue(subtype, out cached))
                return cached;

            string label = subtype;
            bool isHeavy = false;
            string low = subtype.ToLowerInvariant();

            if (low.Contains("railgun"))
            {
                label = "Railgun";
                isHeavy = true;
            }
            else if (low.Contains("largecalibre") || low.Contains("artillery"))
            {
                label = "Artillery";
                isHeavy = true;
            }
            else if (low.Contains("mediumcalibre") || low.Contains("assault"))
            {
                label = "Assault Cannon";
                isHeavy = true;
            }
            else if (low.Contains("autocannon"))
            {
                label = "Autocannon";
                isHeavy = false;
            }
            else if (low.Contains("25x184") || low.Contains("nato_25") || low.Contains("gatling"))
            {
                label = "25x184mm";
                isHeavy = false;
            }
            else if (low.Contains("5p56") || low.Contains("5.56") || low.Contains("rifle"))
            {
                label = "5.56x45mm";
                isHeavy = false;
            }
            else if (low.Contains("pistol"))
            {
                label = "Pistol";
                isHeavy = false;
            }
            else
            {
                var projDef = ammoDef as MyProjectileAmmoDefinition;
                if (projDef != null)
                    isHeavy = projDef.ProjectileMassDamage >= 150f || projDef.ProjectileHitImpulse >= 1500f;

                if (ammoDef != null && !string.IsNullOrEmpty(ammoDef.DisplayNameText))
                    label = ammoDef.DisplayNameText;
                else if (string.IsNullOrEmpty(label))
                    label = "Shell";

                if (label.Length > 18)
                    label = label.Substring(0, 18);
            }

            label = AmmoNameHelper.Resolve(ammoDef, label);

            cached = new AmmoMeta
            {
                Label = label,
                IsHeavy = isHeavy,
                Hash = StringComparer.OrdinalIgnoreCase.GetHashCode(subtype)
            };
            AmmoCache[subtype] = cached;
            return cached;
        }

        public static void Clear()
        {
            for (int i = 0; i < TrackList.Count; i++)
            {
                TrackList[i].Reset();
                if (Pool.Count < MaxTrackedProjectiles)
                    Pool.Push(TrackList[i]);
            }
            TrackList.Clear();
            ActiveMap.Clear();
            Impacts.Clear();
        }

        public static void ResetSession()
        {
            AmmoNameHelper.Clear();
            if (_hitHooked && MyProjectiles.Static != null)
            {
                try { MyProjectiles.Static.RemoveOnHitInterceptor(OnProjectileHit); } catch { }
            }
            _hitHooked = false;
            Clear();
        }
    }
}
