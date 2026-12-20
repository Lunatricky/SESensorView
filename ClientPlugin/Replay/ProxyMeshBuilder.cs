using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace SESensorView.Replay
{
    /// <summary>
    /// Extracts a compact outer-hull proxy box list from a MyCubeGrid so Phase 4B replay playback
    /// renders recognizable ship silhouettes without storing full per-block meshes.
    /// </summary>
    internal static class ProxyMeshBuilder
    {
        private const int MaxProxyBoxes = 256;
        private const int CoarseThresholdBlocks = 1500;

        public static ReplayProxyBox[] Build(MyCubeGrid grid)
        {
            if (grid == null || grid.Closed || grid.BlocksCount <= 0)
                return new ReplayProxyBox[0];

            try
            {
                var blocks = grid.CubeBlocks;
                if (blocks == null || blocks.Count == 0)
                    return new ReplayProxyBox[0];

                float gridSize = grid.GridSize;
                int step = grid.BlocksCount > CoarseThresholdBlocks ? 2 : 1;
                if (grid.BlocksCount > 12000)
                    step = 4;

                var occupied = new HashSet<Vector3I>();
                foreach (MySlimBlock block in blocks)
                {
                    if (block == null)
                        continue;

                    Vector3I min = block.Min;
                    Vector3I max = block.Max;
                    if (step == 1)
                    {
                        for (int x = min.X; x <= max.X; x++)
                            for (int y = min.Y; y <= max.Y; y++)
                                for (int z = min.Z; z <= max.Z; z++)
                                    occupied.Add(new Vector3I(x, y, z));
                    }
                    else
                    {
                        int x0 = FloorDiv(min.X, step);
                        int y0 = FloorDiv(min.Y, step);
                        int z0 = FloorDiv(min.Z, step);
                        int x1 = FloorDiv(max.X, step);
                        int y1 = FloorDiv(max.Y, step);
                        int z1 = FloorDiv(max.Z, step);
                        for (int x = x0; x <= x1; x++)
                            for (int y = y0; y <= y1; y++)
                                for (int z = z0; z <= z1; z++)
                                    occupied.Add(new Vector3I(x, y, z));
                    }
                }

                if (occupied.Count == 0)
                    return new ReplayProxyBox[0];

                // Surface-cull completely interior cells (surrounded on all 6 faces)
                var surface = new HashSet<Vector3I>();
                foreach (Vector3I cell in occupied)
                {
                    if (occupied.Contains(new Vector3I(cell.X + 1, cell.Y, cell.Z)) &&
                        occupied.Contains(new Vector3I(cell.X - 1, cell.Y, cell.Z)) &&
                        occupied.Contains(new Vector3I(cell.X, cell.Y + 1, cell.Z)) &&
                        occupied.Contains(new Vector3I(cell.X, cell.Y - 1, cell.Z)) &&
                        occupied.Contains(new Vector3I(cell.X, cell.Y, cell.Z + 1)) &&
                        occupied.Contains(new Vector3I(cell.X, cell.Y, cell.Z - 1)))
                    {
                        continue;
                    }
                    surface.Add(cell);
                }

                // Greedy 3D box merge on surface cells
                var cells = new List<Vector3I>(surface);
                cells.Sort((a, b) =>
                {
                    int c = a.Z.CompareTo(b.Z);
                    if (c != 0) return c;
                    c = a.Y.CompareTo(b.Y);
                    return c != 0 ? c : a.X.CompareTo(b.X);
                });

                var visited = new HashSet<Vector3I>();
                var boxes = new List<ReplayProxyBox>(Math.Min(MaxProxyBoxes, cells.Count));
                float cellWorldSize = gridSize * step;

                for (int i = 0; i < cells.Count && boxes.Count < MaxProxyBoxes; i++)
                {
                    Vector3I start = cells[i];
                    if (visited.Contains(start))
                        continue;

                    int maxX = start.X;
                    while (surface.Contains(new Vector3I(maxX + 1, start.Y, start.Z)) && !visited.Contains(new Vector3I(maxX + 1, start.Y, start.Z)))
                        maxX++;

                    int maxY = start.Y;
                    bool canExpandY = true;
                    while (canExpandY)
                    {
                        int ny = maxY + 1;
                        for (int x = start.X; x <= maxX; x++)
                        {
                            var p = new Vector3I(x, ny, start.Z);
                            if (!surface.Contains(p) || visited.Contains(p))
                            {
                                canExpandY = false;
                                break;
                            }
                        }
                        if (canExpandY)
                            maxY = ny;
                    }

                    int maxZ = start.Z;
                    bool canExpandZ = true;
                    while (canExpandZ)
                    {
                        int nz = maxZ + 1;
                        for (int y = start.Y; y <= maxY && canExpandZ; y++)
                        {
                            for (int x = start.X; x <= maxX; x++)
                            {
                                var p = new Vector3I(x, y, nz);
                                if (!surface.Contains(p) || visited.Contains(p))
                                {
                                    canExpandZ = false;
                                    break;
                                }
                            }
                        }
                        if (canExpandZ)
                            maxZ = nz;
                    }

                    for (int z = start.Z; z <= maxZ; z++)
                        for (int y = start.Y; y <= maxY; y++)
                            for (int x = start.X; x <= maxX; x++)
                                visited.Add(new Vector3I(x, y, z));

                    float cx = (start.X + maxX) * 0.5f * cellWorldSize;
                    float cy = (start.Y + maxY) * 0.5f * cellWorldSize;
                    float cz = (start.Z + maxZ) * 0.5f * cellWorldSize;
                    float hx = (maxX - start.X + 1) * 0.5f * cellWorldSize;
                    float hy = (maxY - start.Y + 1) * 0.5f * cellWorldSize;
                    float hz = (maxZ - start.Z + 1) * 0.5f * cellWorldSize;

                    boxes.Add(new ReplayProxyBox
                    {
                        Center = new ReplayVec3(cx, cy, cz),
                        HalfExtents = new ReplayVec3(hx, hy, hz)
                    });
                }

                return boxes.ToArray();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ProxyMeshBuilder.Build");
                return new ReplayProxyBox[0];
            }
        }

        private static int FloorDiv(int a, int b)
        {
            int q = a / b;
            int r = a % b;
            if (r != 0 && ((a < 0) ^ (b < 0)))
                q--;
            return q;
        }
    }
}
