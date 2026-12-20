using System;
using Sandbox.Game.World;
using SESensorView.Core;
using VRage.Game;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace SESensorView.Rendering
{
    internal static class RangeOverlayRenderer
    {
        private static readonly MyStringId LineMaterial = MyStringId.GetOrCompute("WeaponLaser");
        private static readonly MyStringId SquareMaterial = MyStringId.GetOrCompute("Square");

        // Hue tints blended with SensorRelation so overlapping range types remain visually distinct
        private static readonly Color AntennaTint = new Color(65, 220, 255, 255);    // Cyan-blue RF
        private static readonly Color BeaconTint = new Color(90, 255, 225, 255);     // Aqua-teal beacon
        private static readonly Color TurretTint = new Color(255, 130, 50, 255);     // Amber-orange engagement
        private static readonly Color SensorTint = new Color(80, 255, 150, 255);     // Green-teal detection
        private static readonly Color PulseOnTint = new Color(110, 245, 255, 255);   // Bright cyan flash
        private static readonly Color PulseOffTint = new Color(255, 105, 45, 255);   // Contracting amber-red

        private const int RingSegments = 32;
        private static readonly float[] RingCos = new float[RingSegments + 1];
        private static readonly float[] RingSin = new float[RingSegments + 1];
        private static readonly Vector3D[] BoxCorners = new Vector3D[8];

        private static readonly int[] BoxEdgeA = { 0, 1, 2, 3, 4, 5, 6, 7, 0, 1, 2, 3 };
        private static readonly int[] BoxEdgeB = { 1, 2, 3, 0, 5, 6, 7, 4, 4, 5, 6, 7 };

        static RangeOverlayRenderer()
        {
            for (int i = 0; i <= RingSegments; i++)
            {
                double a = (Math.PI * 2.0 * i) / RingSegments;
                RingCos[i] = (float)Math.Cos(a);
                RingSin[i] = (float)Math.Sin(a);
            }
        }

        public static void Draw()
        {
            Config cfg = Config.Current;
            if (!cfg.Enabled)
                return;

            if (!cfg.ShowAntennaRanges && !cfg.ShowTurretRanges && !cfg.ShowSensorZones)
                return;

            if (MySession.Static == null || MySector.MainCamera == null)
                return;

            Vector3D camPos = MySector.MainCamera.Position;
            bool depthRead = !cfg.XRayMode;
            MyBillboard.BlendTypeEnum lineBlend = depthRead
                ? MyBillboard.BlendTypeEnum.AdditiveTop
                : MyBillboard.BlendTypeEnum.PostPP;
            MyBillboard.BlendTypeEnum solidBlend = depthRead
                ? MyBillboard.BlendTypeEnum.Standard
                : MyBillboard.BlendTypeEnum.PostPP;

            double now = TrackManager.CurrentSimTime;

            if (cfg.ShowAntennaRanges)
            {
                DrawAntennaRanges(camPos, lineBlend, solidBlend, depthRead);
                DrawAntennaPulses(camPos, now, lineBlend);
            }

            if (cfg.ShowTurretRanges)
            {
                DrawTurretRanges(camPos, lineBlend, solidBlend, depthRead);
            }

            if (cfg.ShowSensorZones)
            {
                DrawSensorZones(camPos, lineBlend, solidBlend);
            }
        }

        private static void DrawAntennaRanges(
            Vector3D camPos,
            MyBillboard.BlendTypeEnum lineBlend,
            MyBillboard.BlendTypeEnum solidBlend,
            bool depthRead)
        {
            var antennas = RangeOverlayManager.ActiveAntennas;
            for (int i = 0; i < antennas.Count; i++)
            {
                AntennaRangeEntry entry = antennas[i];
                Vector3D center = (entry.Block != null && !entry.Block.Closed && !entry.Block.MarkedForClose)
                    ? entry.Block.WorldMatrix.Translation
                    : entry.Center;

                Color relColor = RelationHelper.GetColor(entry.Relation);
                Color tinted = Color.Lerp(relColor, entry.IsBeacon ? BeaconTint : AntennaTint, 0.36f);

                double dist = Vector3D.Distance(camPos, center);
                float thickness = MathHelper.Clamp((float)(Math.Max(dist, entry.Radius * 0.35) * 0.0020), 0.10f, 3.8f);
                Vector4 lineColor = new Vector4(tinted.R / 255f, tinted.G / 255f, tinted.B / 255f, 0.48f);

                DrawOrthogonalSphereRings(center, entry.Radius, lineColor, thickness, lineBlend, 1.35f);

                // Subtle translucent volume shell for manageable radii
                if (entry.Radius <= 6000f)
                {
                    byte shellAlpha = depthRead ? (byte)11 : (byte)8;
                    DrawTranslucentSphereShell(center, entry.Radius, new Color(tinted.R, tinted.G, tinted.B, shellAlpha), solidBlend);
                }
            }
        }

        private static void DrawAntennaPulses(
            Vector3D camPos,
            double now,
            MyBillboard.BlendTypeEnum lineBlend)
        {
            var pulses = RangeOverlayManager.ActivePulses;
            for (int i = 0; i < pulses.Count; i++)
            {
                AntennaPulseEvent ev = pulses[i];
                float duration = ev.TurnedOn
                    ? RangeOverlayManager.PulseOnDurationSeconds
                    : RangeOverlayManager.PulseOffDurationSeconds;
                float age = (float)(now - ev.StartSimTime);
                if (age < 0f || age > duration)
                    continue;

                float t = MathHelper.Clamp(age / duration, 0f, 1f);
                Vector3D center = (ev.Block != null && !ev.Block.Closed && !ev.Block.MarkedForClose)
                    ? ev.Block.WorldMatrix.Translation
                    : ev.Center;

                Color relColor = RelationHelper.GetColor(ev.Relation);
                double dist = Vector3D.Distance(camPos, center);

                if (ev.TurnedOn)
                {
                    // Expanding ease-out pulse + glowing equatorial wave + trailing ripple
                    float eased = 1f - (1f - t) * (1f - t);
                    float radius = Math.Max(2.0f, ev.MaxRadius * eased);
                    float alpha = (1f - t) * 0.92f;

                    Color c = Color.Lerp(relColor, PulseOnTint, 0.60f);
                    Vector4 ringColor = new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, alpha);
                    float baseThick = MathHelper.Clamp((float)(Math.Max(dist, radius * 0.35) * 0.0032), 0.18f, 6.0f);

                    DrawOrthogonalSphereRings(center, radius, ringColor, baseThick, lineBlend, 2.2f);
                    DrawRing(center, Vector3D.Right, Vector3D.Forward, radius, ringColor, baseThick * 1.9f, lineBlend, 2.6f);

                    // Secondary trailing ripple
                    if (radius > 8f)
                    {
                        Vector4 trailColor = new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, alpha * 0.55f);
                        DrawRing(center, Vector3D.Right, Vector3D.Forward, radius * 0.78f, trailColor, baseThick * 1.1f, lineBlend, 1.8f);
                    }
                }
                else
                {
                    // Collapsing ease-in amber/red fade when antenna shuts off
                    float radius = Math.Max(1.5f, ev.MaxRadius * (1f - t * t));
                    float alpha = (1f - t) * 0.88f;

                    Color c = Color.Lerp(relColor, PulseOffTint, 0.68f);
                    Vector4 ringColor = new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, alpha);
                    float baseThick = MathHelper.Clamp((float)(Math.Max(dist, radius * 0.35) * 0.0030), 0.16f, 5.2f);

                    DrawOrthogonalSphereRings(center, radius, ringColor, baseThick, lineBlend, 2.0f);
                    DrawRing(center, Vector3D.Right, Vector3D.Forward, radius, ringColor, baseThick * 1.7f, lineBlend, 2.3f);
                }
            }
        }

        private static void DrawTurretRanges(
            Vector3D camPos,
            MyBillboard.BlendTypeEnum lineBlend,
            MyBillboard.BlendTypeEnum solidBlend,
            bool depthRead)
        {
            var turrets = RangeOverlayManager.ActiveTurrets;
            for (int i = 0; i < turrets.Count; i++)
            {
                TurretRangeEntry entry = turrets[i];
                Vector3D center = (entry.Block != null && !entry.Block.Closed && !entry.Block.MarkedForClose)
                    ? entry.Block.WorldMatrix.Translation
                    : entry.Center;

                Color relColor = RelationHelper.GetColor(entry.Relation);
                Color tinted = Color.Lerp(relColor, TurretTint, 0.40f);

                double dist = Vector3D.Distance(camPos, center);
                float thickness = MathHelper.Clamp((float)(Math.Max(dist, entry.Range * 0.35) * 0.0018), 0.08f, 2.8f);
                Vector4 lineColor = new Vector4(tinted.R / 255f, tinted.G / 255f, tinted.B / 255f, 0.52f);

                DrawOrthogonalSphereRings(center, entry.Range, lineColor, thickness, lineBlend, 1.35f);

                if (entry.Range <= 2500f)
                {
                    byte shellAlpha = depthRead ? (byte)13 : (byte)9;
                    DrawTranslucentSphereShell(center, entry.Range, new Color(tinted.R, tinted.G, tinted.B, shellAlpha), solidBlend);
                }
            }
        }

        private static void DrawSensorZones(
            Vector3D camPos,
            MyBillboard.BlendTypeEnum lineBlend,
            MyBillboard.BlendTypeEnum solidBlend)
        {
            var sensors = RangeOverlayManager.ActiveSensors;
            for (int i = 0; i < sensors.Count; i++)
            {
                SensorZoneEntry entry = sensors[i];
                MatrixD wm = (entry.Block != null && !entry.Block.Closed && !entry.Block.MarkedForClose)
                    ? entry.Block.WorldMatrix
                    : entry.WorldMatrix;
                bool active = (entry.Block != null && !entry.Block.Closed && !entry.Block.MarkedForClose)
                    ? entry.Block.IsActive
                    : entry.IsActive;

                Color relColor = RelationHelper.GetColor(entry.Relation);
                Color tinted = Color.Lerp(relColor, SensorTint, 0.44f);
                if (active)
                    tinted = Color.Lerp(tinted, Color.White, 0.25f);

                Vector3 min = entry.LocalMin;
                Vector3 max = entry.LocalMax;

                // 8 corners of the sensor's exact asymmetric local detection volume
                BoxCorners[0] = Vector3D.Transform(new Vector3D(min.X, min.Y, min.Z), wm);
                BoxCorners[1] = Vector3D.Transform(new Vector3D(max.X, min.Y, min.Z), wm);
                BoxCorners[2] = Vector3D.Transform(new Vector3D(max.X, min.Y, max.Z), wm);
                BoxCorners[3] = Vector3D.Transform(new Vector3D(min.X, min.Y, max.Z), wm);
                BoxCorners[4] = Vector3D.Transform(new Vector3D(min.X, max.Y, min.Z), wm);
                BoxCorners[5] = Vector3D.Transform(new Vector3D(max.X, max.Y, min.Z), wm);
                BoxCorners[6] = Vector3D.Transform(new Vector3D(max.X, max.Y, max.Z), wm);
                BoxCorners[7] = Vector3D.Transform(new Vector3D(min.X, max.Y, max.Z), wm);

                double dist = Vector3D.Distance(camPos, wm.Translation);
                float thickness = MathHelper.Clamp((float)(dist * 0.0018), 0.045f, 0.85f);
                if (active)
                    thickness *= 1.35f;

                Vector4 edgeColor = new Vector4(tinted.R / 255f, tinted.G / 255f, tinted.B / 255f, active ? 0.90f : 0.65f);
                float intensity = active ? 2.0f : 1.4f;

                for (int e = 0; e < 12; e++)
                {
                    Vector3D a = BoxCorners[BoxEdgeA[e]];
                    Vector3D b = BoxCorners[BoxEdgeB[e]];
                    Vector3D delta = b - a;
                    double len = delta.Length();
                    if (len < 0.01)
                        continue;

                    MyTransparentGeometry.AddLineBillboard(
                        LineMaterial,
                        edgeColor,
                        a,
                        (Vector3)(delta / len),
                        (float)len,
                        thickness,
                        lineBlend,
                        -1,
                        intensity);
                }

                // Subtle translucent oriented volume faces
                try
                {
                    BoundingBoxD localBox = new BoundingBoxD(min, max);
                    byte faceAlpha = active ? (byte)34 : (byte)18;
                    Color faceColor = new Color(tinted.R, tinted.G, tinted.B, faceAlpha);
                    MySimpleObjectDraw.DrawTransparentBox(
                        ref wm,
                        ref localBox,
                        ref faceColor,
                        MySimpleObjectRasterizer.Solid,
                        1,
                        0f,
                        SquareMaterial,
                        null,
                        false,
                        -1,
                        solidBlend,
                        0.5f);
                }
                catch
                {
                    // Wireframe edges already drawn above; ignore if DrawTransparentBox fails
                }
            }
        }

        private static void DrawOrthogonalSphereRings(
            Vector3D center,
            float radius,
            Vector4 color,
            float thickness,
            MyBillboard.BlendTypeEnum blendType,
            float intensity)
        {
            DrawRing(center, Vector3D.Right, Vector3D.Forward, radius, color, thickness, blendType, intensity); // XZ
            DrawRing(center, Vector3D.Right, Vector3D.Up, radius, color, thickness, blendType, intensity);      // XY
            DrawRing(center, Vector3D.Forward, Vector3D.Up, radius, color, thickness, blendType, intensity);    // YZ
        }

        private static void DrawRing(
            Vector3D center,
            Vector3D axisA,
            Vector3D axisB,
            float radius,
            Vector4 color,
            float thickness,
            MyBillboard.BlendTypeEnum blendType,
            float intensity)
        {
            Vector3D prev = center + axisA * (RingCos[0] * radius) + axisB * (RingSin[0] * radius);
            for (int i = 1; i <= RingSegments; i++)
            {
                Vector3D next = center + axisA * (RingCos[i] * radius) + axisB * (RingSin[i] * radius);
                Vector3D seg = next - prev;
                double len = seg.Length();
                if (len > 0.001)
                {
                    MyTransparentGeometry.AddLineBillboard(
                        LineMaterial,
                        color,
                        prev,
                        (Vector3)(seg / len),
                        (float)len,
                        thickness,
                        blendType,
                        -1,
                        intensity);
                }
                prev = next;
            }
        }

        private static void DrawTranslucentSphereShell(
            Vector3D center,
            float radius,
            Color color,
            MyBillboard.BlendTypeEnum blendType)
        {
            try
            {
                MatrixD wm = MatrixD.CreateTranslation(center);
                MySimpleObjectDraw.DrawTransparentSphere(
                    ref wm,
                    radius,
                    ref color,
                    MySimpleObjectRasterizer.Solid,
                    16,
                    SquareMaterial,
                    null,
                    0f,
                    -1,
                    null,
                    blendType,
                    0.45f);
            }
            catch
            {
                // Wireframe great circles already drawn; ignore shell errors
            }
        }
    }
}
