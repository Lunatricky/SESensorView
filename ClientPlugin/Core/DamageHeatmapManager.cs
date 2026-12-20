using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using Sandbox.Game.World;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRageMath;

namespace SESensorView.Core
{
    internal enum DamageSeverity : byte
    {
        Light = 1,
        Heavy = 2,
        Destroyed = 3
    }

    internal struct HeatmapBoxSnapshot
    {
        public uint GridRenderObjectId;
        public Vector3 LocalCenter;
        public Vector3 HalfExtents;
        public MatrixD FallbackWorldMatrix;
        public Vector4 Color;
    }

    internal static class DamageHeatmapManager
    {
        private const int MaxHeatmapBoxes = 4096;
        private const int NeighborScanRadius = 2;
        private const double FixedDt = 1.0 / 60.0;

        private static readonly Vector4 LightColor = new Vector4(1.00f, 0.92f, 0.15f, 0.85f);     // Yellow
        private static readonly Vector4 HeavyColor = new Vector4(1.00f, 0.45f, 0.05f, 0.92f);     // Orange
        private static readonly Vector4 DestroyedColor = new Vector4(1.00f, 0.10f, 0.08f, 0.98f); // Red

        private sealed class BlockDamageEntry
        {
            public Vector3 LocalCenter;
            public Vector3 HalfExtents;
            public DamageSeverity Severity;
            public double LastEventSimTime;
        }

        private sealed class GridDamageState
        {
            public long GridId;
            public MyCubeGrid Grid;
            public MatrixD LastWorldMatrix;
            public float GridSize;
            public readonly Dictionary<Vector3I, BlockDamageEntry> Entries = new Dictionary<Vector3I, BlockDamageEntry>(32);
        }

        private static readonly object SyncLock = new object();
        private static readonly Dictionary<long, GridDamageState> GridStates = new Dictionary<long, GridDamageState>(32);
        private static readonly Dictionary<long, MyCubeGrid> HookedGrids = new Dictionary<long, MyCubeGrid>(64);
        private static readonly List<Vector3I> ExpiredKeys = new List<Vector3I>(64);
        private static readonly List<long> EmptyGrids = new List<long>(16);
        private static readonly List<HeatmapBoxSnapshot> SnapshotScratch = new List<HeatmapBoxSnapshot>(256);

        private static volatile HeatmapBoxSnapshot[] _renderSnapshots = new HeatmapBoxSnapshot[0];
        private static bool _globalHooked;
        private static bool _damageSystemHooked;
        private static double _simTimeSeconds;
        private static int _destroyedCount;
        private static int _heavyCount;
        private static int _lightCount;

        public static HeatmapBoxSnapshot[] RenderSnapshots => _renderSnapshots;
        public static int TotalCount => _destroyedCount + _heavyCount + _lightCount;
        public static event Action<long, Vector3I, Vector3, Vector3, DamageSeverity> OnBlockDamageRecorded;

        public static void GetCounts(out int destroyed, out int heavy, out int light)
        {
            destroyed = _destroyedCount;
            heavy = _heavyCount;
            light = _lightCount;
        }

        public static void UpdateSimulationTick()
        {
            _simTimeSeconds += FixedDt;

            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return;

            EnsureHooks();

            Config cfg = Config.Current;
            double lifetime = cfg.HeatmapLifetimeSeconds;
            double cutoff = _simTimeSeconds - lifetime;

            int destroyed = 0;
            int heavy = 0;
            int light = 0;

            SnapshotScratch.Clear();

            lock (SyncLock)
            {
                EmptyGrids.Clear();

                foreach (KeyValuePair<long, GridDamageState> kv in GridStates)
                {
                    GridDamageState state = kv.Value;
                    MyCubeGrid grid = state.Grid;
                    uint gridRoId = uint.MaxValue;

                    if (!IsGridAlive(grid, kv.Key))
                    {
                        // Grid was cut, deleted or closed: drop all of its entries immediately.
                        EmptyGrids.Add(kv.Key);
                        continue;
                    }

                    state.LastWorldMatrix = grid.WorldMatrix;
                    gridRoId = GetPrimaryRenderObjectId(grid);

                    MatrixD fallbackWorld = state.LastWorldMatrix;
                    ExpiredKeys.Clear();

                    foreach (KeyValuePair<Vector3I, BlockDamageEntry> ekv in state.Entries)
                    {
                        BlockDamageEntry entry = ekv.Value;
                        if (entry.LastEventSimTime < cutoff)
                        {
                            ExpiredKeys.Add(ekv.Key);
                            continue;
                        }

                        if (entry.Severity == DamageSeverity.Destroyed)
                            destroyed++;
                        else if (entry.Severity == DamageSeverity.Heavy)
                            heavy++;
                        else
                            light++;

                        if (cfg.Enabled && cfg.ShowDamageHeatmap && SnapshotScratch.Count < MaxHeatmapBoxes)
                        {
                            double age = _simTimeSeconds - entry.LastEventSimTime;
                            double remaining = lifetime - age;
                            float fade = remaining < 10.0 ? (float)Math.Max(0.1, remaining / 10.0) : 1.0f;

                            Vector4 col = entry.Severity == DamageSeverity.Destroyed
                                ? DestroyedColor
                                : (entry.Severity == DamageSeverity.Heavy ? HeavyColor : LightColor);
                            col.W *= fade;

                            SnapshotScratch.Add(new HeatmapBoxSnapshot
                            {
                                GridRenderObjectId = gridRoId,
                                LocalCenter = entry.LocalCenter,
                                HalfExtents = entry.HalfExtents,
                                FallbackWorldMatrix = fallbackWorld,
                                Color = col
                            });
                        }
                    }

                    for (int i = 0; i < ExpiredKeys.Count; i++)
                        state.Entries.Remove(ExpiredKeys[i]);

                    if (state.Entries.Count == 0)
                        EmptyGrids.Add(kv.Key);
                }

                for (int i = 0; i < EmptyGrids.Count; i++)
                    GridStates.Remove(EmptyGrids[i]);
            }

            _destroyedCount = destroyed;
            _heavyCount = heavy;
            _lightCount = light;

            if (cfg.Enabled && cfg.ShowDamageHeatmap && SnapshotScratch.Count > 0)
            {
                _renderSnapshots = SnapshotScratch.ToArray();
            }
            else if (_renderSnapshots.Length > 0)
            {
                _renderSnapshots = new HeatmapBoxSnapshot[0];
            }
        }

        private static bool IsGridAlive(MyCubeGrid grid, long gridId)
        {
            if (grid == null || grid.Closed || grid.MarkedForClose)
                return false;

            MyEntity ent;
            if (!MyEntities.TryGetEntityById(gridId, out ent) || ent == null || ent.Closed || ent.MarkedForClose)
                return false;

            return true;
        }

        private static uint GetPrimaryRenderObjectId(MyCubeGrid grid)
        {
            if (grid == null || grid.Render == null)
                return uint.MaxValue;

            uint[] ids = grid.Render.RenderObjectIDs;
            if (ids == null)
                return uint.MaxValue;

            for (int i = 0; i < ids.Length; i++)
            {
                if (ids[i] != uint.MaxValue)
                    return ids[i];
            }

            return uint.MaxValue;
        }

        private static void EnsureHooks()
        {
            if (!_damageSystemHooked && MyDamageSystem.Static != null)
            {
                _damageSystemHooked = true;
                MyDamageSystem.Static.RegisterAfterDamageHandler(50, OnAfterDamageApplied);
            }

            if (_globalHooked)
                return;

            _globalHooked = true;
            MyCubeGrid.OnBlockRemovedGlobally += OnBlockRemovedGlobally;
            MyCubeGrid.OnBlockAddedGlobally += OnBlockAddedGlobally;
            MyEntities.OnEntityAdd += OnEntityAdded;
            MyEntities.OnEntityRemove += OnEntityRemoved;

            var entities = MyEntities.GetEntities();
            if (entities != null)
            {
                foreach (MyEntity entity in entities)
                {
                    var grid = entity as MyCubeGrid;
                    if (grid != null)
                        HookGrid(grid);
                }
            }
        }

        private static void OnAfterDamageApplied(object target, MyDamageInformation info)
        {
            var block = target as MySlimBlock;
            if (block == null)
                return;

            MyCubeGrid grid = block.CubeGrid;
            if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview)
                return;

            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return;

            EvaluateBlockAndNeighbors(grid, block, scanNeighbors: true);
        }

        private static void OnEntityAdded(MyEntity entity)
        {
            var grid = entity as MyCubeGrid;
            if (grid != null)
                HookGrid(grid);
        }

        private static void OnEntityRemoved(MyEntity entity)
        {
            var grid = entity as MyCubeGrid;
            if (grid != null)
                RemoveGrid(grid);
        }

        private static void HookGrid(MyCubeGrid grid)
        {
            if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview)
                return;

            lock (SyncLock)
            {
                if (HookedGrids.ContainsKey(grid.EntityId))
                    return;

                HookedGrids[grid.EntityId] = grid;
            }

            grid.OnBlockIntegrityChanged += OnBlockIntegrityChanged;
            grid.OnClose += OnGridClosed;
            grid.OnMarkForClose += OnGridClosed;
        }

        private static void OnGridClosed(MyEntity entity)
        {
            var grid = entity as MyCubeGrid;
            if (grid != null)
                RemoveGrid(grid);
        }

        /// <summary>Unhooks a grid and immediately drops all of its heatmap entries (cut, delete, close).</summary>
        private static void RemoveGrid(MyCubeGrid grid)
        {
            grid.OnBlockIntegrityChanged -= OnBlockIntegrityChanged;
            grid.OnClose -= OnGridClosed;
            grid.OnMarkForClose -= OnGridClosed;

            bool removed;
            lock (SyncLock)
            {
                HookedGrids.Remove(grid.EntityId);
                removed = GridStates.Remove(grid.EntityId);
            }

            if (removed)
                RebuildCountsAndSnapshotsNow();
        }

        private static void RebuildCountsAndSnapshotsNow()
        {
            int destroyed = 0, heavy = 0, light = 0;
            lock (SyncLock)
            {
                foreach (KeyValuePair<long, GridDamageState> kv in GridStates)
                {
                    foreach (KeyValuePair<Vector3I, BlockDamageEntry> ekv in kv.Value.Entries)
                    {
                        if (ekv.Value.Severity == DamageSeverity.Destroyed) destroyed++;
                        else if (ekv.Value.Severity == DamageSeverity.Heavy) heavy++;
                        else light++;
                    }
                }
            }

            _destroyedCount = destroyed;
            _heavyCount = heavy;
            _lightCount = light;

            if (destroyed + heavy + light == 0)
            {
                _renderSnapshots = new HeatmapBoxSnapshot[0];
            }
            else
            {
                // Drop boxes of removed grids from the current snapshot right away; next tick rebuilds fully.
                HeatmapBoxSnapshot[] cur = _renderSnapshots;
                var keep = new List<HeatmapBoxSnapshot>(cur.Length);
                for (int i = 0; i < cur.Length; i++)
                {
                    if (cur[i].GridRenderObjectId != uint.MaxValue)
                        keep.Add(cur[i]);
                }
                _renderSnapshots = keep.ToArray();
            }
        }

        private static void OnBlockIntegrityChanged(MySlimBlock block)
        {
            if (block == null)
                return;

            MyCubeGrid grid = block.CubeGrid;
            if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview)
                return;

            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return;

            EvaluateBlockAndNeighbors(grid, block, scanNeighbors: false);
        }

        private static void EvaluateBlockAndNeighbors(MyCubeGrid grid, MySlimBlock centerBlock, bool scanNeighbors)
        {
            lock (SyncLock)
            {
                EvaluateSingleBlockLocked(grid, centerBlock);

                if (scanNeighbors)
                    ScanNeighborsLocked(grid, centerBlock.Position);
            }
        }

        private static void EvaluateSingleBlockLocked(MyCubeGrid grid, MySlimBlock block)
        {
            if (block == null)
                return;

            float maxInt = block.MaxIntegrity;
            float ratio = maxInt > 0f ? block.Integrity / maxInt : 1f;
            bool deformed = block.HasDeformation;

            if (block.Integrity <= 0f || block.IsDestroyed)
            {
                UpsertBlockLocked(grid, block, DamageSeverity.Destroyed);
                return;
            }

            if (ratio >= 0.99f && !deformed)
            {
                GridDamageState existing;
                if (GridStates.TryGetValue(grid.EntityId, out existing))
                {
                    BlockDamageEntry cur;
                    if (existing.Entries.TryGetValue(block.Position, out cur) && cur.Severity != DamageSeverity.Destroyed)
                        existing.Entries.Remove(block.Position);
                }
                return;
            }

            DamageSeverity sev = ratio < 0.60f ? DamageSeverity.Heavy : DamageSeverity.Light;
            UpsertBlockLocked(grid, block, sev);
        }

        private static void ScanNeighborsLocked(MyCubeGrid grid, Vector3I center)
        {
            if (grid == null || grid.Closed || grid.MarkedForClose)
                return;

            for (int dx = -NeighborScanRadius; dx <= NeighborScanRadius; dx++)
            {
                for (int dy = -NeighborScanRadius; dy <= NeighborScanRadius; dy++)
                {
                    for (int dz = -NeighborScanRadius; dz <= NeighborScanRadius; dz++)
                    {
                        if (dx == 0 && dy == 0 && dz == 0)
                            continue;

                        MySlimBlock nb = grid.GetCubeBlock(new Vector3I(center.X + dx, center.Y + dy, center.Z + dz));
                        if (nb == null || nb.IsDestroyed)
                            continue;

                        float maxInt = nb.MaxIntegrity;
                        float ratio = maxInt > 0f ? nb.Integrity / maxInt : 1f;
                        if (ratio < 0.99f || nb.HasDeformation)
                        {
                            DamageSeverity sev = ratio < 0.60f ? DamageSeverity.Heavy : DamageSeverity.Light;
                            UpsertBlockLocked(grid, nb, sev);
                        }
                    }
                }
            }
        }

        private static void OnBlockRemovedGlobally(MySlimBlock block)
        {
            if (block == null)
                return;

            MyCubeGrid grid = block.CubeGrid;
            if (grid == null || grid.Closed || grid.MarkedForClose || grid.IsPreview)
                return;

            MySession session = MySession.Static;
            if (session == null || session.IsUnloading)
                return;

            lock (SyncLock)
            {
                UpsertBlockLocked(grid, block, DamageSeverity.Destroyed);
                ScanNeighborsLocked(grid, block.Position);
            }
        }

        private static void OnBlockAddedGlobally(MySlimBlock block)
        {
            if (block == null)
                return;

            MyCubeGrid grid = block.CubeGrid;
            if (grid == null || grid.IsPreview)
                return;

            lock (SyncLock)
            {
                GridDamageState state;
                if (GridStates.TryGetValue(grid.EntityId, out state))
                {
                    BlockDamageEntry cur;
                    if (state.Entries.TryGetValue(block.Position, out cur) && cur.Severity == DamageSeverity.Destroyed)
                        state.Entries.Remove(block.Position);
                }
            }
        }

        private static void UpsertBlockLocked(MyCubeGrid grid, MySlimBlock block, DamageSeverity severity)
        {
            if (grid == null || grid.Closed || grid.MarkedForClose)
                return;

            GridDamageState state;
            if (!GridStates.TryGetValue(grid.EntityId, out state))
            {
                state = new GridDamageState
                {
                    GridId = grid.EntityId,
                    Grid = grid,
                    LastWorldMatrix = grid.WorldMatrix,
                    GridSize = grid.GridSize
                };
                GridStates[grid.EntityId] = state;
            }
            else if (state.Grid == null && !grid.Closed && !grid.MarkedForClose)
            {
                state.Grid = grid;
            }

            float gs = grid.GridSize;
            Vector3 min = (Vector3)block.Min;
            Vector3 max = (Vector3)block.Max;
            Vector3 localCenter = (min + max) * (0.5f * gs);
            Vector3 halfExtents = (max - min + Vector3.One) * (0.5f * gs);

            BlockDamageEntry entry;
            if (!state.Entries.TryGetValue(block.Position, out entry))
            {
                entry = new BlockDamageEntry();
                state.Entries[block.Position] = entry;
            }

            entry.LocalCenter = localCenter;
            entry.HalfExtents = halfExtents;
            entry.Severity = severity;
            entry.LastEventSimTime = _simTimeSeconds;
            OnBlockDamageRecorded?.Invoke(grid.EntityId, block.Position, localCenter, halfExtents, severity);
        }

        public static void Clear()
        {
            lock (SyncLock)
            {
                foreach (KeyValuePair<long, GridDamageState> kv in GridStates)
                    kv.Value.Entries.Clear();
                GridStates.Clear();
            }

            _destroyedCount = 0;
            _heavyCount = 0;
            _lightCount = 0;
            _renderSnapshots = new HeatmapBoxSnapshot[0];
        }

        public static void ResetSession()
        {
            _damageSystemHooked = false;

            if (_globalHooked)
            {
                _globalHooked = false;
                MyCubeGrid.OnBlockRemovedGlobally -= OnBlockRemovedGlobally;
                MyCubeGrid.OnBlockAddedGlobally -= OnBlockAddedGlobally;
                MyEntities.OnEntityAdd -= OnEntityAdded;
                MyEntities.OnEntityRemove -= OnEntityRemoved;
            }

            lock (SyncLock)
            {
                foreach (KeyValuePair<long, MyCubeGrid> kv in HookedGrids)
                {
                    MyCubeGrid g = kv.Value;
                    if (g != null)
                    {
                        g.OnBlockIntegrityChanged -= OnBlockIntegrityChanged;
                        g.OnClose -= OnGridClosed;
                        g.OnMarkForClose -= OnGridClosed;
                    }
                }
                HookedGrids.Clear();
                GridStates.Clear();
            }

            _simTimeSeconds = 0.0;
            _destroyedCount = 0;
            _heavyCount = 0;
            _lightCount = 0;
            _renderSnapshots = new HeatmapBoxSnapshot[0];
        }
    }
}
