using System;
using Sandbox.Game.World;
using SESensorView.Core;
using VRage.Game;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace SESensorView.Rendering
{
    internal static class TrailRenderer
    {
        private static readonly MyStringId TrailMaterial = MyStringId.GetOrCompute("WeaponLaser");

        public static void Draw()
        {
            Config cfg = Config.Current;
            if (!cfg.Enabled || (!cfg.ShowTrails && !cfg.ShowImpactMarkers && !cfg.ShowVelocityVectors))
                return;

            if (MySession.Static == null || MySector.MainCamera == null)
                return;

            double now = TrackManager.CurrentSimTime;
            float maxAge = cfg.TrailLifetimeSeconds;
            bool depthRead = !cfg.XRayMode;
            bool phaseColors = cfg.ShowPhaseColors;
            MyBillboard.BlendTypeEnum blendType = depthRead
                ? MyBillboard.BlendTypeEnum.AdditiveTop
                : MyBillboard.BlendTypeEnum.PostPP;

            foreach (TrackedObject track in TrackManager.ActiveTracks)
            {
                Vector4 baseColor = RelationHelper.GetVector4Color(track.Relation, 1.0f);
                Color solidColor = RelationHelper.GetColor(track.Relation);

                if (cfg.ShowTrails && track.Samples.Count >= 2)
                {
                    int count = track.Samples.Count;
                    for (int i = 1; i < count; i++)
                    {
                        TrailSample prev = track.Samples[i - 1];
                        TrailSample curr = track.Samples[i];

                        Vector3D delta = curr.Position - prev.Position;
                        double len = delta.Length();
                        if (len < 0.05)
                            continue;

                        float age = (float)(now - curr.SimTimeSeconds);
                        float fade = MathHelper.Clamp(1.0f - (age / maxAge), 0.12f, 1.0f);
                        Vector4 segColor;
                        uint phase = curr.PhaseRgba;
                        if (phaseColors && phase != 0)
                            segColor = new Vector4(ScriptPhaseParser.R(phase) / 255f, ScriptPhaseParser.G(phase) / 255f, ScriptPhaseParser.B(phase) / 255f, fade * 0.9f);
                        else
                            segColor = new Vector4(baseColor.X, baseColor.Y, baseColor.Z, fade * 0.9f);

                        float gBoost = MathHelper.Clamp(1.0f + curr.GLoad * 0.03f, 1.0f, 1.8f);
                        float thickness = cfg.TrailThickness * gBoost;
                        if (track.IsVanillaMissile)
                            thickness *= 0.65f;

                        Vector3 dir = (Vector3)(delta / len);
                        MyTransparentGeometry.AddLineBillboard(
                            TrailMaterial,
                            segColor,
                            prev.Position,
                            dir,
                            (float)len,
                            thickness,
                            blendType,
                            -1,
                            2.0f);
                    }
                }

                if (cfg.ShowVelocityVectors && track.IsAlive && track.Speed > 1.0f)
                {
                    double projLen = Math.Min(track.Speed, 120.0);
                    Vector3D dir = track.LastVelocity / track.Speed;
                    Vector3D tip = track.LastPosition + dir * projLen;
                    MyRenderProxy.DebugDrawLine3D(
                        track.LastPosition,
                        tip,
                        solidColor,
                        Color.White,
                        depthRead,
                        false);
                }
            }

            if (cfg.ShowImpactMarkers)
            {
                var impacts = TrackManager.ActiveImpacts;
                for (int i = 0; i < impacts.Count; i++)
                {
                    ImpactMarker m = impacts[i];
                    float age = (float)(now - m.SimTimeSeconds);
                    float alpha = MathHelper.Clamp(1.0f - (age / Math.Min(maxAge, cfg.ImpactMarkerLifetimeSeconds)), 0.15f, 0.9f);
                    Color c = RelationHelper.GetColor(m.Relation);

                    MyRenderProxy.DebugDrawSphere(
                        m.Position,
                        m.Radius,
                        c,
                        alpha * 0.35f,
                        depthRead,
                        true,
                        true,
                        false);

                    double arm = m.Radius * 1.6;
                    Color cross = new Color(c.R, c.G, c.B, (byte)(alpha * 255));
                    MyRenderProxy.DebugDrawLine3D(m.Position - Vector3D.UnitX * arm, m.Position + Vector3D.UnitX * arm, cross, cross, depthRead, false);
                    MyRenderProxy.DebugDrawLine3D(m.Position - Vector3D.UnitY * arm, m.Position + Vector3D.UnitY * arm, cross, cross, depthRead, false);
                    MyRenderProxy.DebugDrawLine3D(m.Position - Vector3D.UnitZ * arm, m.Position + Vector3D.UnitZ * arm, cross, cross, depthRead, false);
                }
            }

            if (cfg.TrackBallistics)
            {
                DrawBallisticTrails(cfg, now, maxAge, depthRead, blendType);
            }
        }

        private static void DrawBallisticTrails(
            Config cfg,
            double now,
            float maxAge,
            bool depthRead,
            MyBillboard.BlendTypeEnum blendType)
        {
            if (cfg.ShowTrails)
            {
                var tracks = BallisticTracker.ActiveTracks;
                float heavyMaxAge = Math.Min(maxAge, cfg.ImpactMarkerLifetimeSeconds);
                float lightMaxAge = Math.Min(heavyMaxAge, 4.0f);

                for (int t = 0; t < tracks.Count; t++)
                {
                    BallisticTrack bt = tracks[t];
                    int ptCount = bt.Points.Count;
                    if (ptCount < 2)
                        continue;

                    float age = (float)(now - bt.LastSeenSimTime);
                    float life = bt.IsHeavy ? maxAge : lightMaxAge;
                    float fade = MathHelper.Clamp(1.0f - (age / life), 0.08f, 1.0f);

                    Vector4 baseCol = RelationHelper.GetVector4Color(bt.Relation, 1.0f);
                    float alpha = fade * (bt.IsHeavy ? 0.92f : 0.85f);
                    Vector4 segCol = new Vector4(baseCol.X, baseCol.Y, baseCol.Z, alpha);
                    float thickness = Math.Max(bt.IsHeavy ? 0.2f : 0.12f, cfg.TrailThickness * (bt.IsHeavy ? 0.52f : 0.4f));

                    for (int i = 1; i < ptCount; i++)
                    {
                        Vector3D a = bt.Points[i - 1];
                        Vector3D b = bt.Points[i];
                        Vector3D delta = b - a;
                        double len = delta.Length();
                        if (len < 0.05)
                            continue;

                        Vector3 dir = (Vector3)(delta / len);
                        MyTransparentGeometry.AddLineBillboard(
                            TrailMaterial,
                            segCol,
                            a,
                            dir,
                            (float)len,
                            thickness,
                            blendType,
                            -1,
                            bt.IsHeavy ? 2.2f : 1.5f);
                    }
                }
            }

            if (cfg.ShowImpactMarkers)
            {
                var impacts = BallisticTracker.ActiveImpacts;
                float heavyMaxAge = Math.Min(maxAge, cfg.ImpactMarkerLifetimeSeconds);
                float lightMaxAge = Math.Min(heavyMaxAge, 4.0f);

                for (int i = 0; i < impacts.Count; i++)
                {
                    BallisticImpact imp = impacts[i];
                    float age = (float)(now - imp.SimTimeSeconds);
                    float life = imp.IsHeavy ? heavyMaxAge : lightMaxAge;
                    float alpha = MathHelper.Clamp(1.0f - (age / life), 0.12f, 0.95f);
                    Color c = RelationHelper.GetColor(imp.Relation);
                    Color faded = new Color(c.R, c.G, c.B, (byte)(alpha * 255f));

                    double arm = imp.IsHeavy ? 1.1 : 0.6;
                    Vector3D p = imp.Position;
                    MyRenderProxy.DebugDrawLine3D(p - Vector3D.UnitX * arm, p + Vector3D.UnitX * arm, faded, faded, depthRead, false);
                    MyRenderProxy.DebugDrawLine3D(p - Vector3D.UnitY * arm, p + Vector3D.UnitY * arm, faded, faded, depthRead, false);
                    MyRenderProxy.DebugDrawLine3D(p - Vector3D.UnitZ * arm, p + Vector3D.UnitZ * arm, faded, faded, depthRead, false);

                    if (imp.IsHeavy)
                    {
                        MyRenderProxy.DebugDrawSphere(p, 0.65f, c, alpha * 0.35f, depthRead, true, true, false);
                    }
                }
            }
        }
    }
}
