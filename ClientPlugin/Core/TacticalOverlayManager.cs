using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.EntityComponents;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using SpaceEngineers.Game.ModAPI;
using VRage.Game;
using VRage.Game.Entity;
using VRage.ModAPI;
using VRageMath;

namespace SESensorView.Core
{
    [Flags]
    internal enum LockSourceFlags
    {
        None = 0,
        Pilot = 1,
        AiBlock = 2,
        Turret = 4
    }

    internal struct TargetLockEntry
    {
        public long SourceGridId;
        public long TargetGridId;
        public string SourceName;
        public string TargetName;
        public Vector3D SourcePos;
        public Vector3D TargetPos;
        public SensorRelation SourceRelation;
        public SensorRelation TargetRelation;
        public LockSourceFlags ForwardSources;
        public LockSourceFlags ReverseSources;
        public bool IsMutual;
    }

    internal struct TurretAimEntry
    {
        public Vector3D Origin;
        public Vector3D AimDir;
        public Vector3D TargetPos;
        public Vector3D InterceptPos;
        public bool HasIntercept;
        public SensorRelation Relation;
        public bool IsShooting;
    }

    internal struct SeekerConeEntry
    {
        public Vector3D Origin;
        public Vector3D Forward;
        public Vector3D Right;
        public Vector3D Up;
        public float Length;
        public float TimeHorizon;
        public float AccelRight;
        public float AccelLeft;
        public float AccelUp;
        public float AccelDown;
        public SensorRelation Relation;
    }

    internal struct CpaEvent
    {
        public Vector3D MissilePosAtCpa;
        public Vector3D TargetPosAtCpa;
        public float MissDistanceMeters;
        public float FlightTimeAtCpaSeconds;
        public double EventSimTimeSeconds;
        public SensorRelation Relation;
        public string MissileName;
        public string TargetName;
    }

    internal static class TacticalOverlayManager
    {
        private struct DirectedPairKey : IEquatable<DirectedPairKey>
        {
            public readonly long SourceId;
            public readonly long TargetId;

            public DirectedPairKey(long sourceId, long targetId)
            {
                SourceId = sourceId;
                TargetId = targetId;
            }

            public bool Equals(DirectedPairKey other)
            {
                return SourceId == other.SourceId && TargetId == other.TargetId;
            }

            public override bool Equals(object obj)
            {
                return obj is DirectedPairKey && Equals((DirectedPairKey)obj);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (SourceId.GetHashCode() * 397) ^ TargetId.GetHashCode();
                }
            }
        }

        private struct DirectedLockInfo
        {
            public long SourceGridId;
            public long TargetGridId;
            public string SourceName;
            public string TargetName;
            public Vector3D SourcePos;
            public Vector3D TargetPos;
            public SensorRelation SourceRelation;
            public SensorRelation TargetRelation;
            public LockSourceFlags Sources;
        }

        private struct CpaTrackState
        {
            public long MissileId;
            public long TargetGridId;
            public double MinSurfaceDist;
            public double LastSurfaceDist;
            public Vector3D BestMissilePos;
            public Vector3D BestTargetPos;
            public float BestFlightTime;
            public bool Approached;
            public bool Emitted;
            public bool IgnoredAsLauncher;
            public int IncreasingTicks;
            public SensorRelation MissileRelation;
            public string MissileName;
            public string TargetName;
        }

        private struct TargetGridCacheEntry
        {
            public long GridId;
            public string Name;
            public Vector3D Center;
            public double Radius;
            public SensorRelation Relation;
        }

        private const int BlockScanIntervalTicks = 5;
        private const int MaxCpaEvents = 64;
        private const double CpaRangeMeters = 2000.0;
        private const double CpaApproachThresholdMeters = 250.0;
        private const double CpaDirectHitThresholdMeters = 4.0;
        private const double CpaLauncherIgnoreMeters = 40.0;
        private const float DefaultMuzzleSpeedMps = 400.0f;

        public const float CpaLifetimeSeconds = 10.0f;
        private const float CpaMinFlightTimeSeconds = 0.5f;

        private const float GridConeMinSpeedMps = 5.0f;
        private const float GridConeHorizonSeconds = 2.5f;
        private const float GridConeMinLengthMeters = 30.0f;
        private const float GridConeMaxLengthMeters = 300.0f;
        private const float ProjectileConeMinSpeedMps = 5.0f;
        private const float ProjectileConeHorizonSeconds = 1.5f;
        private const float ProjectileConeMinLengthMeters = 30.0f;
        private const float ProjectileConeMaxLengthMeters = 220.0f;
        private const float ProjectileMinLatAccelMps2 = 1.0f;
        private const float GridMinLatAccelMps2 = 0.25f;
        private const int MaxActiveCones = 12;
        private const double KinematicsCacheTtlSeconds = 1.0;

        private struct GridKinematicsCacheEntry
        {
            public double LastUpdatedSimTime;
            public float Mass;
            public float ThrustRight;
            public float ThrustLeft;
            public float ThrustUp;
            public float ThrustDown;
            public float ThrustForward;
            public float ThrustBackward;
            public float MaxAxisThrust;
            public float AngularRateRadPerSec;
            public bool Valid;
        }

        private struct ConeCandidate
        {
            public SeekerConeEntry Entry;
            public double DistSq;
        }

        private static readonly List<TargetLockEntry> ActiveLocksList = new List<TargetLockEntry>(32);
        private static readonly List<TurretAimEntry> ActiveTurretAimsList = new List<TurretAimEntry>(64);
        private static readonly List<SeekerConeEntry> ActiveSeekerConesList = new List<SeekerConeEntry>(MaxActiveCones);
        private static readonly Dictionary<long, GridKinematicsCacheEntry> GridKinematicsCache = new Dictionary<long, GridKinematicsCacheEntry>(64);
        private static readonly List<long> KinematicsKeysToRemove = new List<long>(32);
        private static readonly Dictionary<long, MyCubeGrid> PhysicalGroupRepScratch = new Dictionary<long, MyCubeGrid>(64);
        private static readonly HashSet<long> VisitedConeGroupReps = new HashSet<long>();
        private static readonly List<ConeCandidate> ConeCandidatesScratch = new List<ConeCandidate>(32);
        private static double _lastKinematicsPruneTime;
        private static readonly List<CpaEvent> ActiveCpaEventsList = new List<CpaEvent>(MaxCpaEvents);

        private static readonly Dictionary<DirectedPairKey, DirectedLockInfo> DirectedLocks = new Dictionary<DirectedPairKey, DirectedLockInfo>(64);
        private static readonly HashSet<DirectedPairKey> MergedVisited = new HashSet<DirectedPairKey>();
        private static readonly HashSet<long> CustomMissileGridIds = new HashSet<long>();

        private static readonly Dictionary<DirectedPairKey, CpaTrackState> CpaStates = new Dictionary<DirectedPairKey, CpaTrackState>(128);
        private static readonly List<DirectedPairKey> CpaKeysToRemove = new List<DirectedPairKey>(32);
        private static readonly HashSet<long> AliveMissileIds = new HashSet<long>();
        private static readonly List<TargetGridCacheEntry> GridTargetsScratch = new List<TargetGridCacheEntry>(64);

        private static int _tickCounter;

        public static IReadOnlyList<TargetLockEntry> ActiveLocks => ActiveLocksList;
        public static IReadOnlyList<TurretAimEntry> ActiveTurretAims => ActiveTurretAimsList;
        public static IReadOnlyList<SeekerConeEntry> ActiveSeekerCones => ActiveSeekerConesList;
        public static IReadOnlyList<CpaEvent> ActiveCpaEvents => ActiveCpaEventsList;

        public static void Clear()
        {
            ActiveLocksList.Clear();
            ActiveTurretAimsList.Clear();
            ActiveSeekerConesList.Clear();
            ActiveCpaEventsList.Clear();
            DirectedLocks.Clear();
            MergedVisited.Clear();
            CustomMissileGridIds.Clear();
            CpaStates.Clear();
            CpaKeysToRemove.Clear();
            AliveMissileIds.Clear();
            GridTargetsScratch.Clear();
            GridKinematicsCache.Clear();
            KinematicsKeysToRemove.Clear();
            PhysicalGroupRepScratch.Clear();
            VisitedConeGroupReps.Clear();
            ConeCandidatesScratch.Clear();
            _lastKinematicsPruneTime = 0.0;
            _tickCounter = 0;
        }

        public static void ResetSession()
        {
            Clear();
        }

        public static void UpdateSimulationTick()
        {
            Config cfg = Config.Current;
            if (!cfg.Enabled)
                return;

            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return;

            double now = TrackManager.CurrentSimTime;
            _tickCounter++;

            bool needBlockScan = cfg.ShowTargetLocks || cfg.ShowTurretAimLines || cfg.ShowCpaMissDistance;
            if (needBlockScan && (_tickCounter % BlockScanIntervalTicks == 1))
            {
                ScanGridsAndBlocks(cfg);
            }
            else if (cfg.ShowTargetLocks && ActiveLocksList.Count > 0)
            {
                RefreshLockPositions();
            }

            if (!cfg.ShowTargetLocks && ActiveLocksList.Count > 0)
                ActiveLocksList.Clear();

            if (!cfg.ShowTurretAimLines && ActiveTurretAimsList.Count > 0)
                ActiveTurretAimsList.Clear();

            if (cfg.ShowSeekerCones)
                UpdateSeekerCones(cfg, now);
            else if (ActiveSeekerConesList.Count > 0)
                ActiveSeekerConesList.Clear();

            if (cfg.ShowCpaMissDistance)
                UpdateCpaTracking(now);
            else if (ActiveCpaEventsList.Count > 0 || CpaStates.Count > 0)
            {
                ActiveCpaEventsList.Clear();
                CpaStates.Clear();
            }
        }

        private static void ScanGridsAndBlocks(Config cfg)
        {
            DirectedLocks.Clear();
            ActiveTurretAimsList.Clear();
            CustomMissileGridIds.Clear();

            var entities = MyEntities.GetEntities();
            if (entities == null)
            {
                ActiveLocksList.Clear();
                return;
            }

            Vector3D camPos = MySector.MainCamera != null ? MySector.MainCamera.Position : Vector3D.Zero;
            double maxDist = Math.Max(cfg.MaxTelemetryDistanceMeters, 15000.0);
            double maxDistSq = maxDist * maxDist;

            bool scanLocks = cfg.ShowTargetLocks;
            bool scanTurrets = cfg.ShowTurretAimLines;

            foreach (MyEntity entity in entities)
            {
                var grid = entity as MyCubeGrid;
                if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview || grid.PositionComp == null)
                    continue;

                Vector3D gridCenter = grid.PositionComp.WorldAABB.Center;
                if (MySector.MainCamera != null && Vector3D.DistanceSquared(camPos, gridCenter) > maxDistSq)
                    continue;

                bool isSmall = grid.GridSizeEnum == MyCubeSize.Small;
                bool hasWarhead = false;
                bool hasAiCombat = false;

                SensorRelation gridRelation = SensorRelation.Neutral;
                bool relationResolved = false;

                foreach (MyCubeBlock block in grid.GetFatBlocks())
                {
                    if (block == null || block.Closed || block.MarkedForClose)
                        continue;

                    if (isSmall && !hasWarhead && block is MyWarhead)
                        hasWarhead = true;

                    // 1. Pilot target locking (cockpit / seat / ship controller)
                    if (scanLocks)
                    {
                        var controller = block as MyShipController;
                        if (controller != null && controller.Pilot != null)
                        {
                            MyTargetLockingComponent tlc = controller.Pilot.TargetLockingComp;
                            if (tlc != null && tlc.IsTargetLocked)
                            {
                                MyCubeGrid targetGrid = ResolveGrid(tlc.TargetEntity);
                                if (targetGrid != null && targetGrid.EntityId != grid.EntityId && !targetGrid.Closed && !targetGrid.MarkedForClose)
                                {
                                    if (!relationResolved)
                                    {
                                        gridRelation = RelationHelper.ClassifyGrid(grid);
                                        relationResolved = true;
                                    }
                                    AddDirectedLock(grid, gridCenter, gridRelation, targetGrid, LockSourceFlags.Pilot);
                                }
                            }
                        }
                    }

                    // 2. AI Offensive / Defensive combat block locks
                    var offensive = block as Sandbox.ModAPI.IMyOffensiveCombatBlock;
                    if (offensive != null)
                    {
                        hasAiCombat = true;
                        if (scanLocks && offensive.IsFunctional && offensive.Enabled && offensive.SearchEnemyComponent != null)
                        {
                            IMyEntity found = offensive.SearchEnemyComponent.FoundEnemy;
                            MyCubeGrid targetGrid = ResolveGrid(found as MyEntity);
                            if (targetGrid != null && targetGrid.EntityId != grid.EntityId && !targetGrid.Closed && !targetGrid.MarkedForClose)
                            {
                                if (!relationResolved)
                                {
                                    gridRelation = RelationHelper.ClassifyGrid(grid);
                                    relationResolved = true;
                                }
                                AddDirectedLock(grid, gridCenter, gridRelation, targetGrid, LockSourceFlags.AiBlock);
                            }
                        }
                    }
                    else if (scanLocks && block is Sandbox.ModAPI.IMyDefensiveCombatBlock)
                    {
                        var defBlock = (Sandbox.ModAPI.IMyDefensiveCombatBlock)block;
                        Sandbox.ModAPI.IMySearchEnemyComponent searchComp;
                        if (defBlock.IsFunctional && defBlock.Enabled &&
                            block.Components != null &&
                            block.Components.TryGet(out searchComp) &&
                            searchComp != null &&
                            searchComp.FoundEnemy != null)
                        {
                            MyCubeGrid targetGrid = ResolveGrid(searchComp.FoundEnemy as MyEntity);
                            if (targetGrid != null && targetGrid.EntityId != grid.EntityId && !targetGrid.Closed && !targetGrid.MarkedForClose)
                            {
                                if (!relationResolved)
                                {
                                    gridRelation = RelationHelper.ClassifyGrid(grid);
                                    relationResolved = true;
                                }
                                AddDirectedLock(grid, gridCenter, gridRelation, targetGrid, LockSourceFlags.AiBlock);
                            }
                        }
                    }

                    // 3. Vanilla turrets (MyLargeTurretBase)
                    var turret = block as MyLargeTurretBase;
                    if (turret != null && turret.IsFunctional && turret.Enabled)
                    {
                        MyEntity turretTarget = turret.Target;
                        if (turretTarget != null && !turretTarget.Closed && !turretTarget.MarkedForClose)
                        {
                            if (!relationResolved)
                            {
                                gridRelation = RelationHelper.ClassifyGrid(grid);
                                relationResolved = true;
                            }

                            if (scanLocks)
                            {
                                MyCubeGrid targetGrid = ResolveGrid(turretTarget);
                                if (targetGrid != null && targetGrid.EntityId != grid.EntityId && !targetGrid.Closed && !targetGrid.MarkedForClose)
                                {
                                    AddDirectedLock(grid, gridCenter, gridRelation, targetGrid, LockSourceFlags.Turret);
                                }
                            }

                            if (scanTurrets)
                            {
                                AddTurretAim(turret, turretTarget, gridRelation);
                            }
                        }
                        continue;
                    }

                    // 4. Custom Turret Controller (CTC)
                    var ctc = block as IMyTurretControlBlock;
                    if (ctc != null && ctc.IsFunctional && ctc.Enabled && ctc.HasTarget)
                    {
                        MyEntity ctcTarget = ctc.Target as MyEntity;
                        if (ctcTarget != null && !ctcTarget.Closed && !ctcTarget.MarkedForClose)
                        {
                            if (!relationResolved)
                            {
                                gridRelation = RelationHelper.ClassifyGrid(grid);
                                relationResolved = true;
                            }

                            if (scanLocks)
                            {
                                MyCubeGrid targetGrid = ResolveGrid(ctcTarget);
                                if (targetGrid != null && targetGrid.EntityId != grid.EntityId && !targetGrid.Closed && !targetGrid.MarkedForClose)
                                {
                                    AddDirectedLock(grid, gridCenter, gridRelation, targetGrid, LockSourceFlags.Turret);
                                }
                            }

                            if (scanTurrets)
                            {
                                AddCtcAim(ctc, ctcTarget, gridRelation);
                            }
                        }
                    }
                }

                if (isSmall && (hasWarhead || hasAiCombat || LooksLikeMissileName(grid.DisplayName)))
                {
                    CustomMissileGridIds.Add(grid.EntityId);
                }
            }

            if (scanLocks)
            {
                BuildMergedLocks();
            }
        }

        private static void AddDirectedLock(
            MyCubeGrid sourceGrid,
            Vector3D sourceCenter,
            SensorRelation sourceRelation,
            MyCubeGrid targetGrid,
            LockSourceFlags flag)
        {
            var key = new DirectedPairKey(sourceGrid.EntityId, targetGrid.EntityId);
            DirectedLockInfo existing;
            if (DirectedLocks.TryGetValue(key, out existing))
            {
                existing.Sources |= flag;
                DirectedLocks[key] = existing;
                return;
            }

            Vector3D targetCenter = targetGrid.PositionComp != null
                ? targetGrid.PositionComp.WorldAABB.Center
                : targetGrid.WorldMatrix.Translation;

            DirectedLocks[key] = new DirectedLockInfo
            {
                SourceGridId = sourceGrid.EntityId,
                TargetGridId = targetGrid.EntityId,
                SourceName = string.IsNullOrEmpty(sourceGrid.DisplayName) ? "Grid" : sourceGrid.DisplayName,
                TargetName = string.IsNullOrEmpty(targetGrid.DisplayName) ? "Grid" : targetGrid.DisplayName,
                SourcePos = sourceCenter,
                TargetPos = targetCenter,
                SourceRelation = sourceRelation,
                TargetRelation = RelationHelper.ClassifyGrid(targetGrid),
                Sources = flag
            };
        }

        private static void BuildMergedLocks()
        {
            ActiveLocksList.Clear();
            MergedVisited.Clear();

            foreach (KeyValuePair<DirectedPairKey, DirectedLockInfo> kv in DirectedLocks)
            {
                DirectedPairKey fwdKey = kv.Key;
                if (MergedVisited.Contains(fwdKey))
                    continue;

                DirectedLockInfo fwd = kv.Value;
                var revKey = new DirectedPairKey(fwdKey.TargetId, fwdKey.SourceId);
                DirectedLockInfo rev;
                bool isMutual = DirectedLocks.TryGetValue(revKey, out rev);

                MergedVisited.Add(fwdKey);
                if (isMutual)
                    MergedVisited.Add(revKey);

                ActiveLocksList.Add(new TargetLockEntry
                {
                    SourceGridId = fwd.SourceGridId,
                    TargetGridId = fwd.TargetGridId,
                    SourceName = fwd.SourceName,
                    TargetName = fwd.TargetName,
                    SourcePos = fwd.SourcePos,
                    TargetPos = fwd.TargetPos,
                    SourceRelation = fwd.SourceRelation,
                    TargetRelation = fwd.TargetRelation,
                    ForwardSources = fwd.Sources,
                    ReverseSources = isMutual ? rev.Sources : LockSourceFlags.None,
                    IsMutual = isMutual
                });
            }
        }

        private static void RefreshLockPositions()
        {
            for (int i = ActiveLocksList.Count - 1; i >= 0; i--)
            {
                TargetLockEntry entry = ActiveLocksList[i];
                MyEntity srcEnt;
                MyEntity tgtEnt;
                if (!MyEntities.TryGetEntityById(entry.SourceGridId, out srcEnt) ||
                    !MyEntities.TryGetEntityById(entry.TargetGridId, out tgtEnt) ||
                    srcEnt == null || srcEnt.Closed || srcEnt.MarkedForClose || srcEnt.PositionComp == null ||
                    tgtEnt == null || tgtEnt.Closed || tgtEnt.MarkedForClose || tgtEnt.PositionComp == null)
                {
                    ActiveLocksList.RemoveAt(i);
                    continue;
                }

                entry.SourcePos = srcEnt.PositionComp.WorldAABB.Center;
                entry.TargetPos = tgtEnt.PositionComp.WorldAABB.Center;
                ActiveLocksList[i] = entry;
            }
        }

        private static void AddTurretAim(MyLargeTurretBase turret, MyEntity target, SensorRelation relation)
        {
            Vector3D origin = turret.ShootOrigin;
            if (origin == Vector3D.Zero)
                origin = turret.WorldMatrix.Translation;

            Vector3D aimDir = turret.ShootDirection;
            if (aimDir.LengthSquared() < 0.0001)
                aimDir = turret.GetShootDirection();
            if (aimDir.LengthSquared() > 0.0001)
                aimDir.Normalize();
            else
                aimDir = turret.WorldMatrix.Forward;

            Vector3D targetPos = GetEntityCenter(target);
            float muzzleSpeed = DefaultMuzzleSpeedMps;
            if (turret.GunBase != null && turret.GunBase.CurrentAmmoDefinition != null)
            {
                float desired = turret.GunBase.CurrentAmmoDefinition.DesiredSpeed;
                if (desired > 10f)
                    muzzleSpeed = desired;
            }

            Vector3D interceptPos;
            bool hasIntercept = ComputePredictedIntercept(origin, targetPos, GetEntityVelocity(target), muzzleSpeed, out interceptPos);

            ActiveTurretAimsList.Add(new TurretAimEntry
            {
                Origin = origin,
                AimDir = aimDir,
                TargetPos = targetPos,
                InterceptPos = interceptPos,
                HasIntercept = hasIntercept,
                Relation = relation,
                IsShooting = turret.IsShooting
            });
        }

        private static void AddCtcAim(IMyTurretControlBlock ctc, MyEntity target, SensorRelation relation)
        {
            Sandbox.ModAPI.Ingame.IMyTerminalBlock dirSrc = ctc.GetDirectionSource();
            Vector3D origin = dirSrc != null ? dirSrc.GetPosition() : ctc.GetPosition();

            Vector3D aimDir = ctc.GetShootDirection();
            if (aimDir.LengthSquared() > 0.0001)
                aimDir.Normalize();
            else if (dirSrc != null)
                aimDir = dirSrc.WorldMatrix.Forward;
            else
                aimDir = ctc.WorldMatrix.Forward;

            Vector3D targetPos = GetEntityCenter(target);
            Vector3D interceptPos;
            bool hasIntercept = ComputePredictedIntercept(origin, targetPos, GetEntityVelocity(target), DefaultMuzzleSpeedMps, out interceptPos);

            ActiveTurretAimsList.Add(new TurretAimEntry
            {
                Origin = origin,
                AimDir = aimDir,
                TargetPos = targetPos,
                InterceptPos = interceptPos,
                HasIntercept = hasIntercept,
                Relation = relation,
                IsShooting = ctc.IsAimed
            });
        }

        private static bool ComputePredictedIntercept(
            Vector3D origin,
            Vector3D targetPos,
            Vector3D targetVel,
            float projectileSpeed,
            out Vector3D interceptPos)
        {
            interceptPos = targetPos;
            if (targetVel.LengthSquared() < 1.0 || projectileSpeed < 10.0f)
                return false;

            Vector3D rel = targetPos - origin;
            double dist = rel.Length();
            if (dist < 5.0 || dist > 10000.0)
                return false;

            // First-order iterative lead (2 iterations gives sub-meter accuracy)
            double t = dist / projectileSpeed;
            Vector3D lead = targetPos + targetVel * t;
            t = Vector3D.Distance(origin, lead) / projectileSpeed;
            if (t > 15.0)
                t = 15.0;

            interceptPos = targetPos + targetVel * t;
            return Vector3D.DistanceSquared(interceptPos, targetPos) > 1.0;
        }

        private static void UpdateSeekerCones(Config cfg, double now)
        {
            ActiveSeekerConesList.Clear();
            ConeCandidatesScratch.Clear();
            PhysicalGroupRepScratch.Clear();
            VisitedConeGroupReps.Clear();

            Vector3D camPos = MySector.MainCamera != null ? MySector.MainCamera.Position : Vector3D.Zero;
            bool hasCamera = MySector.MainCamera != null;
            double maxRange = Math.Max(cfg.MaxTelemetryDistanceMeters, 1500.0);
            double maxRangeSq = maxRange * maxRange;

            // 1. Moving non-static grids (main grid of each physical group only)
            var entities = MyEntities.GetEntities();
            if (entities != null)
            {
                foreach (MyEntity entity in entities)
                {
                    var grid = entity as MyCubeGrid;
                    if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview || grid.IsStatic || grid.PositionComp == null)
                        continue;

                    MyCubeGrid rep = GetPhysicalGroupRepresentative(grid);
                    if (rep == null || rep.Closed || rep.MarkedForClose || rep.IsStatic || rep.PositionComp == null || rep.Physics == null)
                        continue;

                    if (!VisitedConeGroupReps.Add(rep.EntityId))
                        continue;

                    Vector3D vel = rep.Physics.LinearVelocity;
                    double speed = vel.Length();
                    if (speed < GridConeMinSpeedMps)
                        continue;

                    Vector3D origin = rep.PositionComp.WorldAABB.Center;
                    double distSq = hasCamera ? Vector3D.DistanceSquared(camPos, origin) : 0.0;
                    if (hasCamera && distSq > maxRangeSq)
                        continue;

                    GridKinematicsCacheEntry kin = GetOrComputeGridKinematics(rep, now);
                    if (!kin.Valid)
                        continue;

                    float length = MathHelper.Clamp((float)(speed * GridConeHorizonSeconds), GridConeMinLengthMeters, GridConeMaxLengthMeters);
                    float tEff = length / (float)speed;

                    Vector3D forward = vel / speed;
                    Vector3D right;
                    Vector3D up;
                    BuildGridVelocityBasis(forward, rep.WorldMatrix, out right, out up);

                    double aTurnMain = 0.0;
                    if (kin.AngularRateRadPerSec > 0.001f && kin.MaxAxisThrust > 0f)
                    {
                        double theta = Math.Min(kin.AngularRateRadPerSec * tEff * 0.5, Math.PI / 3.0);
                        aTurnMain = (kin.MaxAxisThrust / kin.Mass) * Math.Sin(theta);
                    }

                    MatrixD wm = rep.WorldMatrix;
                    float aRight = (float)Math.Max(ProjectDirectThrust(wm, kin, right) / kin.Mass, aTurnMain);
                    float aLeft = (float)Math.Max(ProjectDirectThrust(wm, kin, -right) / kin.Mass, aTurnMain);
                    float aUp = (float)Math.Max(ProjectDirectThrust(wm, kin, up) / kin.Mass, aTurnMain);
                    float aDown = (float)Math.Max(ProjectDirectThrust(wm, kin, -up) / kin.Mass, aTurnMain);

                    if (Math.Max(Math.Max(aRight, aLeft), Math.Max(aUp, aDown)) < GridMinLatAccelMps2)
                        continue;

                    ConeCandidatesScratch.Add(new ConeCandidate
                    {
                        DistSq = distSq,
                        Entry = new SeekerConeEntry
                        {
                            Origin = origin,
                            Forward = forward,
                            Right = right,
                            Up = up,
                            Length = length,
                            TimeHorizon = tEff,
                            AccelRight = aRight,
                            AccelLeft = aLeft,
                            AccelUp = aUp,
                            AccelDown = aDown,
                            Relation = RelationHelper.ClassifyGrid(rep)
                        }
                    });
                }
            }

            // 2. Maneuvering projectiles / homing rockets (definition turn rate + observed lateral accel)
            foreach (TrackedObject track in TrackManager.ActiveTracks)
            {
                if (!track.IsAlive || !track.IsVanillaMissile || IsNonSeekerOrdnance(track.Name))
                    continue;

                if (track.Speed < ProjectileConeMinSpeedMps)
                    continue;

                double distSq = hasCamera ? Vector3D.DistanceSquared(camPos, track.LastPosition) : 0.0;
                if (hasCamera && distSq > maxRangeSq)
                    continue;

                float aLat = track.ObservedLateralAccel;

                MyEntity ent;
                if (MyEntities.TryGetEntityById(track.EntityId, out ent) && ent != null)
                {
                    var missile = ent as MyMissile;
                    var ammoDef = missile != null ? missile.AmmoDefinition as MyMissileAmmoDefinition : null;
                    if (ammoDef != null && ammoDef.CanSeek && ammoDef.MaxTurnRateDegreesPerSecond > 0.1f)
                    {
                        float omegaRad = MathHelper.ToRadians(ammoDef.MaxTurnRateDegreesPerSecond);
                        float aLatDef = track.Speed * omegaRad;
                        if (aLatDef > aLat)
                            aLat = aLatDef;
                    }
                }

                // Skip unguided dumb rockets / ballistic projectiles flying straight
                if (aLat <= ProjectileMinLatAccelMps2)
                    continue;

                float length = MathHelper.Clamp(track.Speed * ProjectileConeHorizonSeconds, ProjectileConeMinLengthMeters, ProjectileConeMaxLengthMeters);
                float tEff = length / track.Speed;
                Vector3D forward = track.LastVelocity / track.Speed;
                Vector3D right;
                Vector3D up;
                BuildOrthonormalBasis(forward, out right, out up);

                ConeCandidatesScratch.Add(new ConeCandidate
                {
                    DistSq = distSq,
                    Entry = new SeekerConeEntry
                    {
                        Origin = track.LastPosition,
                        Forward = forward,
                        Right = right,
                        Up = up,
                        Length = length,
                        TimeHorizon = tEff,
                        AccelRight = aLat,
                        AccelLeft = aLat,
                        AccelUp = aLat,
                        AccelDown = aLat,
                        Relation = track.Relation
                    }
                });
            }

            // 3. Cap simultaneous cones to the closest MaxActiveCones for FPS hygiene
            int count = ConeCandidatesScratch.Count;
            if (count > MaxActiveCones)
            {
                ConeCandidatesScratch.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
                count = MaxActiveCones;
            }

            for (int i = 0; i < count; i++)
            {
                ActiveSeekerConesList.Add(ConeCandidatesScratch[i].Entry);
            }

            // 4. Periodically prune stale cached kinematics entries
            if (now - _lastKinematicsPruneTime >= 5.0 && GridKinematicsCache.Count > 0)
            {
                _lastKinematicsPruneTime = now;
                KinematicsKeysToRemove.Clear();
                foreach (var kv in GridKinematicsCache)
                {
                    if (now - kv.Value.LastUpdatedSimTime > 5.0)
                        KinematicsKeysToRemove.Add(kv.Key);
                }
                for (int i = 0; i < KinematicsKeysToRemove.Count; i++)
                {
                    GridKinematicsCache.Remove(KinematicsKeysToRemove[i]);
                }
            }
        }

        private static GridKinematicsCacheEntry GetOrComputeGridKinematics(MyCubeGrid grid, double now)
        {
            GridKinematicsCacheEntry cached;
            if (GridKinematicsCache.TryGetValue(grid.EntityId, out cached) &&
                (now - cached.LastUpdatedSimTime) < KinematicsCacheTtlSeconds)
            {
                return cached;
            }

            float mass = (grid.Physics != null && grid.Physics.Mass > 1.0f) ? grid.Physics.Mass : grid.Mass;
            var entry = new GridKinematicsCacheEntry
            {
                LastUpdatedSimTime = now,
                Mass = mass,
                Valid = false
            };

            if (mass > 1.0f)
            {
                float tRight = 0f, tLeft = 0f, tUp = 0f, tDown = 0f, tForward = 0f, tBackward = 0f;
                float totalGyroTorque = 0f;

                foreach (MyCubeBlock block in grid.GetFatBlocks())
                {
                    if (block == null || block.Closed || block.MarkedForClose)
                        continue;

                    var thrust = block as MyThrust;
                    if (thrust != null)
                    {
                        if (!thrust.IsWorking)
                            continue;

                        var iThrust = thrust as Sandbox.ModAPI.IMyThrust;
                        float eff = iThrust != null ? iThrust.MaxEffectiveThrust : thrust.ThrustForceLength;
                        if (eff <= 0f)
                            continue;

                        // Orientation.Forward is exhaust direction; flipped direction is force applied to grid
                        Base6Directions.Direction pushDir = Base6Directions.GetFlippedDirection(thrust.Orientation.Forward);
                        switch (pushDir)
                        {
                            case Base6Directions.Direction.Right: tRight += eff; break;
                            case Base6Directions.Direction.Left: tLeft += eff; break;
                            case Base6Directions.Direction.Up: tUp += eff; break;
                            case Base6Directions.Direction.Down: tDown += eff; break;
                            case Base6Directions.Direction.Forward: tForward += eff; break;
                            case Base6Directions.Direction.Backward: tBackward += eff; break;
                        }
                        continue;
                    }

                    var gyro = block as MyGyro;
                    if (gyro != null && gyro.IsWorking)
                    {
                        float power = MathHelper.Clamp(gyro.GyroPower, 0f, 1f);
                        totalGyroTorque += gyro.MaxGyroForce * power;
                    }
                }

                float maxAxis = Math.Max(
                    Math.Max(Math.Max(tRight, tLeft), Math.Max(tUp, tDown)),
                    Math.Max(tForward, tBackward));

                if (maxAxis > 0f)
                {
                    float omega = 0f;
                    if (totalGyroTorque > 0f)
                    {
                        double radius = Math.Max(grid.PositionComp != null ? grid.PositionComp.LocalVolume.Radius : 2.0, 1.5);
                        double inertia = Math.Max(0.35 * mass * radius * radius, 100.0);
                        double alpha = totalGyroTorque / inertia;
                        float maxOmega = grid.GridSizeEnum == MyCubeSize.Small ? 3.0f : 1.5f;
                        omega = MathHelper.Clamp((float)Math.Min(alpha, Math.Sqrt(alpha * 1.2)), 0.0f, maxOmega);
                    }

                    entry.ThrustRight = tRight;
                    entry.ThrustLeft = tLeft;
                    entry.ThrustUp = tUp;
                    entry.ThrustDown = tDown;
                    entry.ThrustForward = tForward;
                    entry.ThrustBackward = tBackward;
                    entry.MaxAxisThrust = maxAxis;
                    entry.AngularRateRadPerSec = omega;
                    entry.Valid = true;
                }
            }

            GridKinematicsCache[grid.EntityId] = entry;
            return entry;
        }

        private static double ProjectDirectThrust(MatrixD wm, GridKinematicsCacheEntry kin, Vector3D unitDir)
        {
            Vector3D gRight = wm.Right;
            Vector3D gUp = wm.Up;
            Vector3D gForward = wm.Forward;

            return
                Math.Max(0.0, Vector3D.Dot(gRight, unitDir)) * kin.ThrustRight +
                Math.Max(0.0, Vector3D.Dot(-gRight, unitDir)) * kin.ThrustLeft +
                Math.Max(0.0, Vector3D.Dot(gUp, unitDir)) * kin.ThrustUp +
                Math.Max(0.0, Vector3D.Dot(-gUp, unitDir)) * kin.ThrustDown +
                Math.Max(0.0, Vector3D.Dot(gForward, unitDir)) * kin.ThrustForward +
                Math.Max(0.0, Vector3D.Dot(-gForward, unitDir)) * kin.ThrustBackward;
        }

        private static void BuildGridVelocityBasis(Vector3D forward, MatrixD gridWorldMatrix, out Vector3D right, out Vector3D up)
        {
            Vector3D refUp = Math.Abs(Vector3D.Dot(forward, gridWorldMatrix.Up)) > 0.92
                ? gridWorldMatrix.Right
                : gridWorldMatrix.Up;
            right = Vector3D.Cross(forward, refUp);
            if (right.LengthSquared() < 1e-8)
            {
                BuildOrthonormalBasis(forward, out right, out up);
                return;
            }
            right.Normalize();
            up = Vector3D.Cross(right, forward);
            up.Normalize();
        }

        private static void BuildOrthonormalBasis(Vector3D forward, out Vector3D right, out Vector3D up)
        {
            Vector3D refUp = Math.Abs(Vector3D.Dot(forward, Vector3D.Up)) > 0.92
                ? Vector3D.Right
                : Vector3D.Up;
            right = Vector3D.Cross(forward, refUp);
            if (right.LengthSquared() < 1e-8)
                right = Vector3D.Right;
            else
                right.Normalize();
            up = Vector3D.Cross(right, forward);
            up.Normalize();
        }

        private static MyCubeGrid GetPhysicalGroupRepresentative(MyCubeGrid grid)
        {
            if (grid == null)
                return null;

            MyCubeGrid rep;
            if (PhysicalGroupRepScratch.TryGetValue(grid.EntityId, out rep))
                return rep;

            rep = grid;
            try
            {
                var group = MyCubeGridGroups.Static != null ? MyCubeGridGroups.Static.Physical.GetGroup(grid) : null;
                if (group != null)
                {
                    foreach (var node in group.Nodes)
                    {
                        MyCubeGrid g = node.NodeData;
                        if (g == null || g.Closed || g.MarkedForClose)
                            continue;
                        if (IsBetterGroupRep(g, rep))
                            rep = g;
                    }

                    foreach (var node in group.Nodes)
                    {
                        if (node.NodeData != null)
                            PhysicalGroupRepScratch[node.NodeData.EntityId] = rep;
                    }
                }
            }
            catch (Exception)
            {
                rep = grid;
            }

            PhysicalGroupRepScratch[grid.EntityId] = rep;
            return rep;
        }

        private static bool IsBetterGroupRep(MyCubeGrid a, MyCubeGrid b)
        {
            if (a.BlocksCount != b.BlocksCount)
                return a.BlocksCount > b.BlocksCount;
            if (a.IsStatic != b.IsStatic)
                return a.IsStatic;
            if (a.GridSizeEnum != b.GridSizeEnum)
                return a.GridSizeEnum == MyCubeSize.Large;
            return a.EntityId < b.EntityId;
        }

        private static void UpdateCpaTracking(double now)
        {
            // 1. Prune expired CPA callout events
            for (int i = ActiveCpaEventsList.Count - 1; i >= 0; i--)
            {
                if (now - ActiveCpaEventsList[i].EventSimTimeSeconds > CpaLifetimeSeconds)
                    ActiveCpaEventsList.RemoveAt(i);
            }

            // 2. Collect candidate target grids (live non-preview grids)
            GridTargetsScratch.Clear();
            var entities = MyEntities.GetEntities();
            if (entities != null)
            {
                foreach (MyEntity entity in entities)
                {
                    var grid = entity as MyCubeGrid;
                    if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview || grid.PositionComp == null)
                        continue;

                    GridTargetsScratch.Add(new TargetGridCacheEntry
                    {
                        GridId = grid.EntityId,
                        Name = string.IsNullOrEmpty(grid.DisplayName) ? "Grid" : grid.DisplayName,
                        Center = grid.PositionComp.WorldAABB.Center,
                        Radius = grid.PositionComp.WorldVolume.Radius,
                        Relation = RelationHelper.ClassifyGrid(grid)
                    });
                }
            }

            // 3. Update active missile-to-grid CPA pairs
            AliveMissileIds.Clear();
            double rangeSq = CpaRangeMeters * CpaRangeMeters;

            foreach (TrackedObject track in TrackManager.ActiveTracks)
            {
                if (!track.IsAlive)
                    continue;

                bool isMissile = (track.IsVanillaMissile && !IsNonSeekerOrdnance(track.Name)) ||
                                 (!track.IsVanillaMissile && CustomMissileGridIds.Contains(track.EntityId));
                if (!isMissile)
                    continue;

                AliveMissileIds.Add(track.EntityId);
                float flightTime = (float)Math.Max(0.0, now - track.FirstSeenSimTime);
                Vector3D mPos = track.LastPosition;

                for (int g = 0; g < GridTargetsScratch.Count; g++)
                {
                    TargetGridCacheEntry tgt = GridTargetsScratch[g];
                    if (tgt.GridId == track.EntityId)
                        continue;

                    // Skip friendly/same-side pairs (launch pads, allied flybys): CPA only vs hostile/other-side grids
                    if (SameSide(track.Relation, tgt.Relation))
                        continue;

                    // Ignore the first 0.5 s of flight so launches never emit T+0.1s fake CPAs
                    if (flightTime < CpaMinFlightTimeSeconds)
                        continue;

                    double centerDistSq = Vector3D.DistanceSquared(mPos, tgt.Center);
                    if (centerDistSq > rangeSq)
                        continue;

                    double centerDist = Math.Sqrt(centerDistSq);
                    double surfaceDist = Math.Max(0.0, centerDist - tgt.Radius);

                    var key = new DirectedPairKey(track.EntityId, tgt.GridId);
                    CpaTrackState state;
                    if (!CpaStates.TryGetValue(key, out state))
                    {
                        state = new CpaTrackState
                        {
                            MissileId = track.EntityId,
                            TargetGridId = tgt.GridId,
                            MinSurfaceDist = surfaceDist,
                            LastSurfaceDist = surfaceDist,
                            BestMissilePos = mPos,
                            BestTargetPos = tgt.Center,
                            BestFlightTime = flightTime,
                            Approached = false,
                            Emitted = false,
                            IgnoredAsLauncher = (flightTime < 0.5f && surfaceDist < CpaLauncherIgnoreMeters),
                            IncreasingTicks = 0,
                            MissileRelation = track.Relation,
                            MissileName = track.Name ?? "Missile",
                            TargetName = tgt.Name
                        };
                        CpaStates[key] = state;
                        continue;
                    }

                    if (state.Emitted)
                        continue;

                    if (state.IgnoredAsLauncher)
                    {
                        // If the missile ever leaves launch range and turns back in, stop ignoring it
                        if (surfaceDist > CpaLauncherIgnoreMeters * 2.0)
                            state.IgnoredAsLauncher = false;
                        else
                        {
                            state.LastSurfaceDist = surfaceDist;
                            CpaStates[key] = state;
                            continue;
                        }
                    }

                    if (surfaceDist < state.MinSurfaceDist)
                    {
                        state.MinSurfaceDist = surfaceDist;
                        state.BestMissilePos = mPos;
                        state.BestTargetPos = tgt.Center;
                        state.BestFlightTime = flightTime;
                        state.IncreasingTicks = 0;

                        if (surfaceDist <= CpaApproachThresholdMeters)
                            state.Approached = true;
                    }
                    else if (surfaceDist > state.LastSurfaceDist + 0.15)
                    {
                        state.IncreasingTicks++;
                    }

                    state.LastSurfaceDist = surfaceDist;

                    // Emit CPA when missile has passed closest approach cleanly without direct impact
                    if (state.Approached &&
                        state.IncreasingTicks >= 3 &&
                        surfaceDist > state.MinSurfaceDist + 2.0)
                    {
                        state.Emitted = true;
                        if (state.MinSurfaceDist > CpaDirectHitThresholdMeters)
                        {
                            EmitCpaEvent(state, now);
                        }
                    }

                    CpaStates[key] = state;
                }
            }

            // 4. Finalize CPA states for expired/detonated missiles
            CpaKeysToRemove.Clear();
            foreach (KeyValuePair<DirectedPairKey, CpaTrackState> kv in CpaStates)
            {
                if (!AliveMissileIds.Contains(kv.Key.SourceId))
                {
                    CpaTrackState state = kv.Value;
                    if (!state.Emitted && !state.IgnoredAsLauncher && state.Approached &&
                        state.MinSurfaceDist > CpaDirectHitThresholdMeters)
                    {
                        EmitCpaEvent(state, now);
                    }
                    CpaKeysToRemove.Add(kv.Key);
                }
            }

            for (int i = 0; i < CpaKeysToRemove.Count; i++)
                CpaStates.Remove(CpaKeysToRemove[i]);
        }

        private static int SideOf(SensorRelation r)
        {
            if (r == SensorRelation.Own || r == SensorRelation.Friendly)
                return 0;
            return r == SensorRelation.Enemy ? 1 : 2;
        }

        private static bool SameSide(SensorRelation a, SensorRelation b)
        {
            return SideOf(a) == SideOf(b);
        }

        private static void EmitCpaEvent(CpaTrackState state, double now)
        {
            if (state.BestFlightTime < CpaMinFlightTimeSeconds)
                return;

            if (ActiveCpaEventsList.Count >= MaxCpaEvents)
                ActiveCpaEventsList.RemoveAt(0);

            ActiveCpaEventsList.Add(new CpaEvent
            {
                MissilePosAtCpa = state.BestMissilePos,
                TargetPosAtCpa = state.BestTargetPos,
                MissDistanceMeters = (float)state.MinSurfaceDist,
                FlightTimeAtCpaSeconds = state.BestFlightTime,
                EventSimTimeSeconds = now,
                Relation = state.MissileRelation,
                MissileName = state.MissileName,
                TargetName = state.TargetName
            });
        }

        private static MyCubeGrid ResolveGrid(MyEntity entity)
        {
            if (entity == null)
                return null;

            var grid = entity as MyCubeGrid;
            if (grid != null)
                return grid;

            var block = entity as MyCubeBlock;
            if (block != null)
                return block.CubeGrid;

            return entity.GetTopMostParent() as MyCubeGrid;
        }

        private static Vector3D GetEntityCenter(MyEntity entity)
        {
            if (entity == null)
                return Vector3D.Zero;
            if (entity.PositionComp != null)
                return entity.PositionComp.WorldAABB.Center;
            return entity.WorldMatrix.Translation;
        }

        private static Vector3D GetEntityVelocity(MyEntity entity)
        {
            if (entity == null)
                return Vector3D.Zero;
            if (entity.Physics != null)
                return entity.Physics.LinearVelocity;
            MyEntity parent = entity.GetTopMostParent();
            if (parent != null && parent.Physics != null)
                return parent.Physics.LinearVelocity;
            return Vector3D.Zero;
        }

        private static bool IsNonSeekerOrdnance(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            return name.IndexOf("Flare", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Firework", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Sabot", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Shell", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool LooksLikeMissileName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            return name.IndexOf("Missile", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Torpedo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("Rocket", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
