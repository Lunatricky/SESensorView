using System;
using Sandbox.Game.World;
using SESensorView.Core;
using VRage.Game;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace SESensorView.Rendering
{
    internal static class TacticalOverlayRenderer
    {
        private static readonly MyStringId LineMaterial = MyStringId.GetOrCompute("WeaponLaser");
        private static readonly Color CpaMarkerColor = new Color(255, 200, 65, 255);    // Warm amber

        private const int ConeSegments = 8;
        private static readonly float[] ConeCos = new float[ConeSegments];
        private static readonly float[] ConeSin = new float[ConeSegments];

        static TacticalOverlayRenderer()
        {
            for (int i = 0; i < ConeSegments; i++)
            {
                double a = (Math.PI * 2.0 * i) / ConeSegments;
                ConeCos[i] = (float)Math.Cos(a);
                ConeSin[i] = (float)Math.Sin(a);
            }
        }

        public static void Draw()
        {
            Config cfg = Config.Current;
            if (!cfg.Enabled)
                return;

            if (!cfg.ShowTargetLocks && !cfg.ShowTurretAimLines && !cfg.ShowSeekerCones && !cfg.ShowCpaMissDistance)
                return;

            if (MySession.Static == null || MySector.MainCamera == null)
                return;

            bool depthRead = !cfg.XRayMode;
            MyBillboard.BlendTypeEnum blendType = depthRead
                ? MyBillboard.BlendTypeEnum.AdditiveTop
                : MyBillboard.BlendTypeEnum.PostPP;

            double now = TrackManager.CurrentSimTime;

            if (cfg.ShowTargetLocks)
                DrawTargetLocks(now, depthRead, blendType);

            if (cfg.ShowTurretAimLines)
                DrawTurretAimLines(depthRead);

            if (cfg.ShowSeekerCones)
                DrawSeekerCones(depthRead);

            if (cfg.ShowCpaMissDistance)
                DrawCpaMarkers(now, depthRead);
        }

        private static void DrawTargetLocks(double now, bool depthRead, MyBillboard.BlendTypeEnum blendType)
        {
            var locks = TacticalOverlayManager.ActiveLocks;
            if (locks.Count == 0)
                return;

            Vector3D camPos = MySector.MainCamera.Position;
            float pulse = (float)(0.5 + 0.5 * Math.Sin(now * 5.0));

            for (int i = 0; i < locks.Count; i++)
            {
                TargetLockEntry entry = locks[i];
                Vector3D delta = entry.TargetPos - entry.SourcePos;
                double dist = delta.Length();
                if (dist < 1.0)
                    continue;

                Vector3D dir = delta / dist;

                // Each half / arrowhead is colored by the grid doing the locking (its Sensor View
                // relation color). One-way A -> B: whole beam in A's color. Mutual A <-> B: A's half
                // + arrow in A's color, B's half + arrow in B's color.
                Color srcCol = RelationHelper.GetColor(entry.SourceRelation);
                Color tgtCol = entry.IsMutual ? RelationHelper.GetColor(entry.TargetRelation) : srcCol;
                float mutualMult = entry.IsMutual ? 1.2f : 1.0f;
                float boost = entry.IsMutual ? 1.0f + 0.35f * pulse : 1.0f;

                Vector3D mid = entry.SourcePos + dir * (dist * 0.5);
                DrawLockSpan(entry.SourcePos, dir, dist * 0.5, srcCol, camPos, mutualMult, boost, depthRead, blendType);
                DrawLockSpan(mid, dir, dist * 0.5, tgtCol, camPos, mutualMult, boost, depthRead, blendType);

                // Distance-scaled arrowheads at 30% / 70% (clear of the midpoint LOCK card)
                Vector3D p30 = entry.SourcePos + dir * (dist * 0.30);
                Vector3D p70 = entry.SourcePos + dir * (dist * 0.70);
                if (entry.IsMutual)
                {
                    // On A's side: B -> A arrow in B's color; on B's side: A -> B arrow in A's color
                    DrawLockArrow(p30, -dir, dist, tgtCol, camPos, mutualMult, boost, depthRead, blendType);
                    DrawLockArrow(p70, dir, dist, srcCol, camPos, mutualMult, boost, depthRead, blendType);
                }
                else
                {
                    DrawLockArrow(p30, dir, dist, srcCol, camPos, mutualMult, boost, depthRead, blendType);
                    DrawLockArrow(p70, dir, dist, srcCol, camPos, mutualMult, boost, depthRead, blendType);
                }
            }
        }

        private static Vector4 Hdr(Color c, float alpha, float gain)
        {
            return new Vector4(c.R / 255f * gain, c.G / 255f * gain, c.B / 255f * gain, alpha);
        }

        private static Vector4 HotOf(Color c, float boost)
        {
            return new Vector4(
                Math.Min(1f, c.R / 255f * 0.6f + 0.4f) * 2f * boost,
                Math.Min(1f, c.G / 255f * 0.6f + 0.4f) * 2f * boost,
                Math.Min(1f, c.B / 255f * 0.6f + 0.4f) * 2f * boost,
                1f);
        }

        private static void DrawLockSpan(Vector3D start, Vector3D dir, double len, Color c, Vector3D camPos, float mult, float boost, bool depthRead, MyBillboard.BlendTypeEnum blendType)
        {
            // AdditiveTop billboards add color*intensity onto the scene: the old 0.35-alpha glow at
            // intensity 1.5 washed out against bright fog. Use full-strength HDR color, higher intensity,
            // wider beams, plus a crisp always-visible debug-line core (same draw path as the cones).
            Vector4 glow = Hdr(c, 0.6f, 0.9f * boost);
            Vector4 core = Hdr(c, 1f, 1.6f * boost);
            Vector4 hot = HotOf(c, boost);

            int segments = MathHelper.Clamp((int)Math.Ceiling(len / 80.0), 1, 20);
            double segLen = len / segments;
            for (int s = 0; s < segments; s++)
            {
                Vector3D segStart = start + dir * (s * segLen);
                Vector3D segMid = segStart + dir * (segLen * 0.5);
                double segCamDist = Math.Max(1.0, Vector3D.Distance(camPos, segMid));
                float thick = MathHelper.Clamp((float)(segCamDist * 0.0055), 0.3f, 6.0f) * mult;

                DrawBeam(segStart, dir, segLen, thick * 2.6f, glow, blendType, 4.0f);
                DrawBeam(segStart, dir, segLen, thick, core, blendType, 8.0f);
                DrawBeam(segStart, dir, segLen, thick * 0.4f, hot, blendType, 10.0f);
            }

            Color line = new Color(c.R, c.G, c.B, (byte)255);
            MyRenderProxy.DebugDrawLine3D(start, start + dir * len, line, line, depthRead, false);
        }

        private static void DrawLockArrow(Vector3D tip, Vector3D dir, double lockDist, Color c, Vector3D camPos, float mult, float boost, bool depthRead, MyBillboard.BlendTypeEnum blendType)
        {
            double camDist = Math.Max(1.0, Vector3D.Distance(camPos, tip));
            double len = Math.Min(MathHelper.Clamp(camDist * 0.06, 4.0, 200.0), lockDist * 0.2);
            float thick = MathHelper.Clamp((float)(camDist * 0.0055), 0.3f, 6.0f) * mult * 1.6f;
            DrawArrowhead(tip, dir, len, thick, Hdr(c, 1f, 1.8f * boost), HotOf(c, boost), camPos, blendType);

            // Crisp debug-line outline of the chevron so the direction reads at any range
            Vector3D toCam = camPos - tip;
            Vector3D side = Vector3D.Cross(dir, toCam);
            double sl = side.Length();
            if (sl < 1e-6)
                return;
            side /= sl;
            Vector3D back = tip - dir * len;
            Color line = new Color(c.R, c.G, c.B, (byte)255);
            MyRenderProxy.DebugDrawLine3D(tip, back + side * (len * 0.6), line, line, depthRead, false);
            MyRenderProxy.DebugDrawLine3D(tip, back - side * (len * 0.6), line, line, depthRead, false);
        }

        private static void DrawBeam(Vector3D origin, Vector3D dir, double length, float thickness, Vector4 color, MyBillboard.BlendTypeEnum blendType, float intensity)
        {
            MyTransparentGeometry.AddLineBillboard(
                LineMaterial,
                color,
                origin,
                (Vector3)dir,
                (float)length,
                thickness,
                blendType,
                -1,
                intensity);
        }

        /// <summary>Sharp '>' chevron: two thick billboard wings meeting at tip, facing the camera.</summary>
        private static void DrawArrowhead(
            Vector3D tip,
            Vector3D dir,
            double size,
            float thickness,
            Vector4 color,
            Vector4 hot,
            Vector3D camPos,
            MyBillboard.BlendTypeEnum blendType)
        {
            Vector3D toCam = camPos - tip;
            Vector3D side = Vector3D.Cross(dir, toCam);
            double sideLen = side.Length();
            if (sideLen < 1e-6)
            {
                Vector3D r;
                Vector3D u;
                BuildOrthonormalBasis(dir, out r, out u);
                side = r;
            }
            else
            {
                side /= sideLen;
            }

            Vector3D back = tip - dir * size;
            double wing = size * 0.6;
            DrawWing(tip, back + side * wing, thickness, color, hot, blendType);
            DrawWing(tip, back - side * wing, thickness, color, hot, blendType);
        }

        private static void DrawWing(Vector3D a, Vector3D b, float thickness, Vector4 color, Vector4 hot, MyBillboard.BlendTypeEnum blendType)
        {
            Vector3D d = b - a;
            double len = d.Length();
            if (len < 0.01)
                return;
            d /= len;
            DrawBeam(a, d, len, thickness, color, blendType, 3.0f);
            DrawBeam(a, d, len, thickness * 0.45f, hot, blendType, 3.0f);
        }

        private static void DrawTurretAimLines(bool depthRead)
        {
            var aims = TacticalOverlayManager.ActiveTurretAims;
            if (aims.Count == 0)
                return;

            for (int i = 0; i < aims.Count; i++)
            {
                TurretAimEntry aim = aims[i];
                Color baseCol = RelationHelper.GetColor(aim.Relation);
                byte alpha = aim.IsShooting ? (byte)220 : (byte)135;
                Color lineCol = new Color(baseCol.R, baseCol.G, baseCol.B, alpha);

                Vector3D endPos = aim.HasIntercept ? aim.InterceptPos : aim.TargetPos;
                MyRenderProxy.DebugDrawLine3D(aim.Origin, endPos, lineCol, lineCol, depthRead, false);

                if (aim.HasIntercept)
                {
                    Color leadCol = new Color((byte)255, (byte)255, (byte)255, (byte)140);
                    MyRenderProxy.DebugDrawLine3D(aim.TargetPos, aim.InterceptPos, leadCol, lineCol, depthRead, false);

                    // Small 3D cross/diamond pip at predicted intercept point
                    const double pip = 1.6;
                    Vector3D p = aim.InterceptPos;
                    MyRenderProxy.DebugDrawLine3D(p - Vector3D.UnitX * pip, p + Vector3D.UnitX * pip, Color.White, Color.White, depthRead, false);
                    MyRenderProxy.DebugDrawLine3D(p - Vector3D.UnitY * pip, p + Vector3D.UnitY * pip, Color.White, Color.White, depthRead, false);
                    MyRenderProxy.DebugDrawLine3D(p - Vector3D.UnitZ * pip, p + Vector3D.UnitZ * pip, Color.White, Color.White, depthRead, false);
                }
            }
        }

        private static void DrawSeekerCones(bool depthRead)
        {
            var cones = TacticalOverlayManager.ActiveSeekerCones;
            if (cones.Count == 0)
                return;

            for (int i = 0; i < cones.Count; i++)
            {
                SeekerConeEntry cone = cones[i];
                Color baseCol = RelationHelper.GetColor(cone.Relation);
                Color rayCol = new Color(baseCol.R, baseCol.G, baseCol.B, (byte)115);
                Color ringCol = new Color(baseCol.R, baseCol.G, baseCol.B, (byte)155);

                Vector3D right;
                Vector3D up;
                BuildOrthonormalBasis(cone.Forward, out right, out up);

                Vector3D ringCenter = cone.Origin + cone.Forward * cone.Length;
                double radius = cone.Length * Math.Tan(cone.HalfAngleRad);

                Vector3D firstPt = ringCenter + (right * ConeCos[0] + up * ConeSin[0]) * radius;
                Vector3D prevPt = firstPt;

                // Draw longitudinal ray 0
                MyRenderProxy.DebugDrawLine3D(cone.Origin, firstPt, rayCol, ringCol, depthRead, false);

                for (int s = 1; s < ConeSegments; s++)
                {
                    Vector3D pt = ringCenter + (right * ConeCos[s] + up * ConeSin[s]) * radius;
                    MyRenderProxy.DebugDrawLine3D(cone.Origin, pt, rayCol, ringCol, depthRead, false);
                    MyRenderProxy.DebugDrawLine3D(prevPt, pt, ringCol, ringCol, depthRead, false);
                    prevPt = pt;
                }

                // Close ring
                MyRenderProxy.DebugDrawLine3D(prevPt, firstPt, ringCol, ringCol, depthRead, false);
            }
        }

        private static void DrawCpaMarkers(double now, bool depthRead)
        {
            var events = TacticalOverlayManager.ActiveCpaEvents;
            if (events.Count == 0)
                return;

            for (int i = 0; i < events.Count; i++)
            {
                CpaEvent ev = events[i];
                float age = (float)(now - ev.EventSimTimeSeconds);
                float fade = MathHelper.Clamp(1.0f - (age / TacticalOverlayManager.CpaLifetimeSeconds), 0.15f, 0.95f);
                byte a = (byte)(fade * 255f);

                Color c = new Color(CpaMarkerColor.R, CpaMarkerColor.G, CpaMarkerColor.B, a);
                Color connCol = new Color((byte)255, (byte)255, (byte)255, (byte)(fade * 190f));

                // Connector line from CPA point to target position at CPA
                MyRenderProxy.DebugDrawLine3D(ev.MissilePosAtCpa, ev.TargetPosAtCpa, c, connCol, depthRead, false);

                // Crisp 3D cross at CPA point
                const double arm = 2.0;
                Vector3D p = ev.MissilePosAtCpa;
                MyRenderProxy.DebugDrawLine3D(p - Vector3D.UnitX * arm, p + Vector3D.UnitX * arm, c, c, depthRead, false);
                MyRenderProxy.DebugDrawLine3D(p - Vector3D.UnitY * arm, p + Vector3D.UnitY * arm, c, c, depthRead, false);
                MyRenderProxy.DebugDrawLine3D(p - Vector3D.UnitZ * arm, p + Vector3D.UnitZ * arm, c, c, depthRead, false);

                // Small tick at target position at CPA
                const double tgtArm = 1.0;
                Vector3D tp = ev.TargetPosAtCpa;
                MyRenderProxy.DebugDrawLine3D(tp - Vector3D.UnitX * tgtArm, tp + Vector3D.UnitX * tgtArm, connCol, connCol, depthRead, false);
                MyRenderProxy.DebugDrawLine3D(tp - Vector3D.UnitY * tgtArm, tp + Vector3D.UnitY * tgtArm, connCol, connCol, depthRead, false);
            }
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
    }
}
