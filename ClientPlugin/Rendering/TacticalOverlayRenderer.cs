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
        private static readonly Color MutualLockColorA = new Color(255, 80, 235, 255);  // Bright magenta
        private static readonly Color MutualLockColorB = new Color(255, 215, 70, 255);  // Gold pulse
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

            float pulse = (float)(0.5 + 0.5 * Math.Sin(now * 5.0));

            for (int i = 0; i < locks.Count; i++)
            {
                TargetLockEntry entry = locks[i];
                Vector3D delta = entry.TargetPos - entry.SourcePos;
                double dist = delta.Length();
                if (dist < 1.0)
                    continue;

                Vector3D dir = delta / dist;
                Vector3D right;
                Vector3D up;
                BuildOrthonormalBasis(dir, out right, out up);

                if (entry.IsMutual)
                {
                    Color c = Color.Lerp(MutualLockColorA, MutualLockColorB, pulse * 0.45f);
                    Vector4 v4 = new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, 0.90f);

                    float thickness = MathHelper.Clamp((float)(dist * 0.0016), 0.18f, 1.4f);
                    MyTransparentGeometry.AddLineBillboard(
                        LineMaterial,
                        v4,
                        entry.SourcePos,
                        (Vector3)dir,
                        (float)dist,
                        thickness,
                        blendType,
                        -1,
                        2.0f);

                    // Dual opposing chevrons (<->) around midpoint
                    double chevLen = MathHelper.Clamp(dist * 0.025, 3.0, 28.0);
                    Vector3D mid = (entry.SourcePos + entry.TargetPos) * 0.5;
                    DrawChevron(mid + dir * (chevLen * 0.7), dir, right, up, chevLen, c, depthRead);
                    DrawChevron(mid - dir * (chevLen * 0.7), -dir, right, up, chevLen, c, depthRead);
                }
                else
                {
                    Color c = RelationHelper.GetColor(entry.SourceRelation);
                    Vector4 v4 = new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, 0.80f);

                    // Dashed segmented line from A -> B
                    int dashCount = (int)MathHelper.Clamp((float)(dist / 35.0), 6f, 28f);
                    double step = dist / dashCount;
                    double dashLen = step * 0.55;
                    float thickness = MathHelper.Clamp((float)(dist * 0.0012), 0.14f, 1.0f);

                    for (int d = 0; d < dashCount; d++)
                    {
                        Vector3D segStart = entry.SourcePos + dir * (d * step);
                        MyTransparentGeometry.AddLineBillboard(
                            LineMaterial,
                            v4,
                            segStart,
                            (Vector3)dir,
                            (float)dashLen,
                            thickness,
                            blendType,
                            -1,
                            1.8f);
                    }

                    // Directional chevron arrowhead pointing toward B at 60% along the line
                    double chevLen = MathHelper.Clamp(dist * 0.025, 3.0, 26.0);
                    Vector3D arrowTip = entry.SourcePos + dir * (dist * 0.60);
                    DrawChevron(arrowTip, dir, right, up, chevLen, c, depthRead);
                }
            }
        }

        private static void DrawChevron(
            Vector3D tip,
            Vector3D dir,
            Vector3D right,
            Vector3D up,
            double size,
            Color color,
            bool depthRead)
        {
            Vector3D back = tip - dir * size;
            double wing = size * 0.45;
            MyRenderProxy.DebugDrawLine3D(tip, back + right * wing, color, color, depthRead, false);
            MyRenderProxy.DebugDrawLine3D(tip, back - right * wing, color, color, depthRead, false);
            MyRenderProxy.DebugDrawLine3D(tip, back + up * wing, color, color, depthRead, false);
            MyRenderProxy.DebugDrawLine3D(tip, back - up * wing, color, color, depthRead, false);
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
