using System;
using System.Collections.Generic;
using Sandbox.Game.World;
using SESensorView.Core;
using VRage.Game;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace SESensorView.Replay
{
    /// <summary>
    /// Renders recorded .svreplay ghosts (proxy hull meshes, block damage, reconstructed trails,
    /// velocity vectors, and impact markers) for Run A and optional Run B dual-run comparison.
    /// </summary>
    internal static class ReplayRenderer
    {
        private static readonly MyStringId TrailMaterial = MyStringId.GetOrCompute("WeaponLaser");
        private static readonly MyStringId SquareMaterial = MyStringId.GetOrCompute("Square");

        // Reusable map for per-entity active block damage deduplication (zero per-frame alloc)
        private static readonly Dictionary<int, TimedReplayEvent> ActiveBlockDamageMap = new Dictionary<int, TimedReplayEvent>(64);

        public static void Draw()
        {
            if (!ReplayPlaybackManager.IsActive)
                return;

            if (MySession.Static == null || MySector.MainCamera == null)
                return;

            Config cfg = Config.Current;
            bool depthRead = !cfg.XRayMode;
            MyBillboard.BlendTypeEnum lineBlend = depthRead
                ? MyBillboard.BlendTypeEnum.AdditiveTop
                : MyBillboard.BlendTypeEnum.PostPP;
            MyBillboard.BlendTypeEnum boxBlend = depthRead
                ? MyBillboard.BlendTypeEnum.Standard
                : MyBillboard.BlendTypeEnum.PostPP;

            DrawEvaluatedRun(ReplayPlaybackManager.PrimarySnapshot, isRunB: false, cfg, depthRead, lineBlend, boxBlend);

            if (ReplayPlaybackManager.HasComparison)
                DrawEvaluatedRun(ReplayPlaybackManager.ComparisonSnapshot, isRunB: true, cfg, depthRead, lineBlend, boxBlend);
        }

        private static void DrawEvaluatedRun(
            ReplayEvaluatedFrame frame,
            bool isRunB,
            Config cfg,
            bool depthRead,
            MyBillboard.BlendTypeEnum lineBlend,
            MyBillboard.BlendTypeEnum boxBlend)
        {
            double now = frame.TimeSeconds;
            float maxAge = cfg.TrailLifetimeSeconds;
            bool phaseColors = cfg.ShowPhaseColors && !isRunB;

            var entities = frame.Entities;
            for (int i = 0; i < entities.Count; i++)
            {
                EvaluatedGhostEntity ent = entities[i];
                Color baseColor = GetGhostColor(ent.Relation, isRunB);

                // 1. Reconstructed trail up to exact CurrentTime (zero stale future trail!)
                if (cfg.ShowTrails && ent.Timeline != null && ent.SampleIndexAtOrBefore >= 0)
                {
                    DrawGhostTrail(ent, now, maxAge, baseColor, phaseColors, isRunB, cfg.TrailThickness, lineBlend);
                }

                if (!ent.IsAlive)
                    continue;

                Vector3D worldPos = new Vector3D(ent.Position.X, ent.Position.Y, ent.Position.Z);
                Quaternion quat = new Quaternion(ent.Orientation.X, ent.Orientation.Y, ent.Orientation.Z, ent.Orientation.W);
                if (quat.LengthSquared() < 1e-6f)
                    quat = Quaternion.Identity;
                else
                    quat.Normalize();

                MatrixD worldMatrix = MatrixD.CreateFromQuaternion(quat);
                worldMatrix.Translation = worldPos;

                // 2. Proxy hull mesh (or OBB fallback)
                Color hullColor = baseColor;
                if (phaseColors && ent.PhaseRgba != 0u)
                {
                    hullColor = new Color(
                        ScriptPhaseParser.R(ent.PhaseRgba),
                        ScriptPhaseParser.G(ent.PhaseRgba),
                        ScriptPhaseParser.B(ent.PhaseRgba));
                }

                DrawProxyHull(ref worldMatrix, ent, hullColor, isRunB, boxBlend);

                // 3. Accumulated block damage up to CurrentTime
                if (cfg.ShowDamageHeatmap && ent.Timeline != null && ent.Timeline.BlockDamages.Count > 0)
                {
                    DrawGhostBlockDamage(ref worldMatrix, ent.Timeline.BlockDamages, now, boxBlend);
                }

                // 4. Velocity vector
                if (cfg.ShowVelocityVectors && ent.Speed > 1.0f)
                {
                    double projLen = Math.Min(ent.Speed, 120.0);
                    Vector3D vel = new Vector3D(ent.LinearVelocity.X, ent.LinearVelocity.Y, ent.LinearVelocity.Z);
                    Vector3D tip = worldPos + (vel / ent.Speed) * projLen;
                    MyRenderProxy.DebugDrawLine3D(worldPos, tip, hullColor, Color.White, depthRead, false);
                }
            }

            // 5. Impact markers
            if (cfg.ShowImpactMarkers)
            {
                var impacts = frame.ActiveImpacts;
                for (int i = 0; i < impacts.Count; i++)
                {
                    TimedReplayEvent tev = impacts[i];
                    float age = (float)(now - tev.TimeSeconds);
                    float alpha = MathHelper.Clamp(1.0f - (age / maxAge), 0.15f, 0.95f);
                    Color c = GetGhostColor(tev.Event.Relation, isRunB);
                    Vector3D pos = new Vector3D(tev.Event.Position.X, tev.Event.Position.Y, tev.Event.Position.Z);
                    float radius = MathHelper.Clamp(tev.Event.HalfExtents.X * 0.03f, 2.0f, 8.0f);

                    MyRenderProxy.DebugDrawSphere(pos, radius, c, alpha * 0.35f, depthRead, true, true, false);

                    double arm = radius * 1.6;
                    Color cross = new Color(c.R, c.G, c.B, (byte)(alpha * 255));
                    MyRenderProxy.DebugDrawLine3D(pos - Vector3D.UnitX * arm, pos + Vector3D.UnitX * arm, cross, cross, depthRead, false);
                    MyRenderProxy.DebugDrawLine3D(pos - Vector3D.UnitY * arm, pos + Vector3D.UnitY * arm, cross, cross, depthRead, false);
                    MyRenderProxy.DebugDrawLine3D(pos - Vector3D.UnitZ * arm, pos + Vector3D.UnitZ * arm, cross, cross, depthRead, false);
                }

                // 6. Ballistic impact crosses
                float ballMaxAge = Math.Min(maxAge, 12.0f);
                var bImpacts = frame.ActiveBallisticImpacts;
                for (int i = 0; i < bImpacts.Count; i++)
                {
                    TimedReplayEvent tev = bImpacts[i];
                    float age = (float)(now - tev.TimeSeconds);
                    float alpha = MathHelper.Clamp(1.0f - (age / ballMaxAge), 0.15f, 0.95f);
                    Color c = GetGhostColor(tev.Event.Relation, isRunB);
                    Color cross = new Color(c.R, c.G, c.B, (byte)(alpha * 255));
                    Vector3D pos = new Vector3D(tev.Event.Position.X, tev.Event.Position.Y, tev.Event.Position.Z);
                    double arm = tev.Event.IntParam != 0 ? 1.5 : 0.65;

                    MyRenderProxy.DebugDrawLine3D(pos - Vector3D.UnitX * arm, pos + Vector3D.UnitX * arm, cross, cross, depthRead, false);
                    MyRenderProxy.DebugDrawLine3D(pos - Vector3D.UnitY * arm, pos + Vector3D.UnitY * arm, cross, cross, depthRead, false);
                    MyRenderProxy.DebugDrawLine3D(pos - Vector3D.UnitZ * arm, pos + Vector3D.UnitZ * arm, cross, cross, depthRead, false);
                }
            }
        }

        private static void DrawProxyHull(
            ref MatrixD worldMatrix,
            EvaluatedGhostEntity ent,
            Color baseColor,
            bool isRunB,
            MyBillboard.BlendTypeEnum blendType)
        {
            byte solidAlpha = isRunB ? (byte)55 : (byte)80;
            byte wireAlpha = isRunB ? (byte)200 : (byte)230;
            Color solidColor = new Color(baseColor.R, baseColor.G, baseColor.B, solidAlpha);
            Color wireColor = new Color(
                (byte)Math.Min(255, baseColor.R + 40),
                (byte)Math.Min(255, baseColor.G + 40),
                (byte)Math.Min(255, baseColor.B + 40),
                wireAlpha);

            ReplayProxyBox[] boxes = ent.ProxyBoxes;
            if (boxes != null && boxes.Length > 0)
            {
                for (int i = 0; i < boxes.Length; i++)
                {
                    ReplayProxyBox b = boxes[i];
                    var min = new Vector3D(b.Center.X - b.HalfExtents.X, b.Center.Y - b.HalfExtents.Y, b.Center.Z - b.HalfExtents.Z);
                    var max = new Vector3D(b.Center.X + b.HalfExtents.X, b.Center.Y + b.HalfExtents.Y, b.Center.Z + b.HalfExtents.Z);
                    var localBox = new BoundingBoxD(min, max);
                    DrawBoxSolidAndWire(ref worldMatrix, ref localBox, ref solidColor, ref wireColor, blendType);
                }
            }
            else
            {
                var min = new Vector3D(ent.LocalAabbMin.X, ent.LocalAabbMin.Y, ent.LocalAabbMin.Z);
                var max = new Vector3D(ent.LocalAabbMax.X, ent.LocalAabbMax.Y, ent.LocalAabbMax.Z);
                if ((max - min).LengthSquared() < 0.01)
                {
                    min = new Vector3D(-1.0, -1.0, -1.0);
                    max = new Vector3D(1.0, 1.0, 1.0);
                }
                var localBox = new BoundingBoxD(min, max);
                DrawBoxSolidAndWire(ref worldMatrix, ref localBox, ref solidColor, ref wireColor, blendType);
            }
        }

        private static void DrawBoxSolidAndWire(
            ref MatrixD worldMatrix,
            ref BoundingBoxD localBox,
            ref Color solidColor,
            ref Color wireColor,
            MyBillboard.BlendTypeEnum blendType)
        {
            try
            {
                MySimpleObjectDraw.DrawTransparentBox(
                    ref worldMatrix,
                    ref localBox,
                    ref solidColor,
                    MySimpleObjectRasterizer.Solid,
                    1,
                    0f,
                    SquareMaterial,
                    null,
                    false,
                    -1,
                    blendType,
                    0.7f);

                MySimpleObjectDraw.DrawTransparentBox(
                    ref worldMatrix,
                    ref localBox,
                    ref wireColor,
                    MySimpleObjectRasterizer.Wireframe,
                    1,
                    0.06f,
                    null,
                    SquareMaterial,
                    false,
                    -1,
                    blendType,
                    1.0f);
            }
            catch
            {
                // Ignore transient render errors
            }
        }

        private static void DrawGhostBlockDamage(
            ref MatrixD worldMatrix,
            List<TimedReplayEvent> blockDamages,
            double now,
            MyBillboard.BlendTypeEnum blendType)
        {
            ActiveBlockDamageMap.Clear();
            for (int i = 0; i < blockDamages.Count; i++)
            {
                TimedReplayEvent tev = blockDamages[i];
                if (tev.TimeSeconds > now)
                    break;
                ActiveBlockDamageMap[tev.Event.IntParam] = tev;
            }

            if (ActiveBlockDamageMap.Count == 0)
                return;

            foreach (KeyValuePair<int, TimedReplayEvent> kv in ActiveBlockDamageMap)
            {
                ReplayEvent ev = kv.Value.Event;
                var center = new Vector3D(ev.Position.X, ev.Position.Y, ev.Position.Z);
                var half = new Vector3D(ev.HalfExtents.X, ev.HalfExtents.Y, ev.HalfExtents.Z);
                if (half.LengthSquared() < 0.001)
                    half = new Vector3D(0.25, 0.25, 0.25);

                var localBox = new BoundingBoxD(center - half, center + half);
                Color c;
                MySimpleObjectRasterizer rast;
                if (ev.Kind == ReplayEventKind.BlockDestroyed)
                {
                    c = new Color(255, 45, 45, 220);
                    rast = MySimpleObjectRasterizer.Wireframe;
                }
                else if (ev.Kind == ReplayEventKind.BlockHeavyDamage)
                {
                    c = new Color(255, 130, 30, 150);
                    rast = MySimpleObjectRasterizer.Solid;
                }
                else
                {
                    c = new Color(255, 220, 45, 120);
                    rast = MySimpleObjectRasterizer.Solid;
                }

                try
                {
                    MySimpleObjectDraw.DrawTransparentBox(
                        ref worldMatrix,
                        ref localBox,
                        ref c,
                        rast,
                        1,
                        rast == MySimpleObjectRasterizer.Wireframe ? 0.05f : 0f,
                        SquareMaterial,
                        SquareMaterial,
                        false,
                        -1,
                        blendType,
                        1.0f);
                }
                catch { }
            }
        }

        private static void DrawGhostTrail(
            EvaluatedGhostEntity ent,
            double now,
            float maxAge,
            Color baseColor,
            bool phaseColors,
            bool isRunB,
            float baseThickness,
            MyBillboard.BlendTypeEnum blendType)
        {
            var samples = ent.Timeline.Samples;
            int endIdx = ent.SampleIndexAtOrBefore;
            if (endIdx < 0 || endIdx >= samples.Count)
                return;

            double minTime = now - maxAge;
            int startIdx = endIdx;
            while (startIdx > 0 && samples[startIdx - 1].TimeSeconds >= minTime)
                startIdx--;

            bool isMissile = (ent.Flags & ReplayEntityFlags.VanillaMissile) != 0;
            float thickness = baseThickness * (isMissile ? 0.65f : 1.0f) * (isRunB ? 0.85f : 1.0f);
            float baseR = baseColor.R / 255f;
            float baseG = baseColor.G / 255f;
            float baseB = baseColor.B / 255f;

            for (int i = startIdx + 1; i <= endIdx; i++)
            {
                TimedEntityState prev = samples[i - 1];
                TimedEntityState curr = samples[i];
                if (!prev.State.IsAlive)
                    continue;

                DrawTrailSegment(
                    new Vector3D(prev.State.Position.X, prev.State.Position.Y, prev.State.Position.Z),
                    new Vector3D(curr.State.Position.X, curr.State.Position.Y, curr.State.Position.Z),
                    curr.TimeSeconds,
                    now,
                    maxAge,
                    curr.PhaseRgba,
                    phaseColors,
                    baseR,
                    baseG,
                    baseB,
                    isRunB ? 0.72f : 0.9f,
                    thickness,
                    blendType);
            }

            // Final segment from last recorded sample at or before now to exact interpolated position at now
            if (ent.IsAlive)
            {
                TimedEntityState last = samples[endIdx];
                if (last.State.IsAlive)
                {
                    DrawTrailSegment(
                        new Vector3D(last.State.Position.X, last.State.Position.Y, last.State.Position.Z),
                        new Vector3D(ent.Position.X, ent.Position.Y, ent.Position.Z),
                        now,
                        now,
                        maxAge,
                        ent.PhaseRgba,
                        phaseColors,
                        baseR,
                        baseG,
                        baseB,
                        isRunB ? 0.72f : 0.9f,
                        thickness,
                        blendType);
                }
            }
        }

        private static void DrawTrailSegment(
            Vector3D p0,
            Vector3D p1,
            double segTime,
            double now,
            float maxAge,
            uint phaseRgba,
            bool phaseColors,
            float baseR,
            float baseG,
            float baseB,
            float alphaScale,
            float thickness,
            MyBillboard.BlendTypeEnum blendType)
        {
            Vector3D delta = p1 - p0;
            double len = delta.Length();
            if (len < 0.05)
                return;

            float age = (float)(now - segTime);
            float fade = MathHelper.Clamp(1.0f - (age / maxAge), 0.12f, 1.0f);
            Vector4 segColor;
            if (phaseColors && phaseRgba != 0u)
            {
                segColor = new Vector4(
                    ScriptPhaseParser.R(phaseRgba) / 255f,
                    ScriptPhaseParser.G(phaseRgba) / 255f,
                    ScriptPhaseParser.B(phaseRgba) / 255f,
                    fade * alphaScale);
            }
            else
            {
                segColor = new Vector4(baseR, baseG, baseB, fade * alphaScale);
            }

            Vector3 dir = (Vector3)(delta / len);
            MyTransparentGeometry.AddLineBillboard(
                TrailMaterial,
                segColor,
                p0,
                dir,
                (float)len,
                thickness,
                blendType,
                -1,
                2.0f);
        }

        internal static Color GetGhostColor(byte relationByte, bool isRunB)
        {
            SensorRelation rel = (SensorRelation)relationByte;
            if (!isRunB)
                return RelationHelper.GetColor(rel);

            // Distinct translucent magenta/amber comparison palette for Run B
            switch (rel)
            {
                case SensorRelation.Friendly:
                    return new Color(255, 195, 55);   // Warm amber
                case SensorRelation.Enemy:
                    return new Color(255, 65, 225);   // Vivid magenta
                default:
                    return new Color(205, 125, 255);  // Soft violet
            }
        }
    }
}
