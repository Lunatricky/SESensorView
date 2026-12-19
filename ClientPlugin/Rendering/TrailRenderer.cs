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
            MyBillboard.BlendTypeEnum blendType = cfg.DepthReadTrails
                ? MyBillboard.BlendTypeEnum.AdditiveTop
                : MyBillboard.BlendTypeEnum.PostPP;

            foreach (TrackedObject track in TrackManager.ActiveTracks)
            {
                Vector4 baseColor = RelationHelper.GetVector4Color(track.Relation, 1.0f);
                Color solidColor = RelationHelper.GetColor(track.Relation);

                // 1. 3D persistent ribbon trail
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
                        Vector4 segColor = new Vector4(baseColor.X, baseColor.Y, baseColor.Z, fade * 0.85f);

                        // Scale thickness subtly for high-G maneuvers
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
                            1.5f);
                    }
                }

                // 2. Live velocity vector line
                if (cfg.ShowVelocityVectors && track.IsAlive && track.Speed > 1.0f)
                {
                    // Project 1 second ahead (clamped to 120m so fast shells don't span the map)
                    double projLen = Math.Min(track.Speed, 120.0);
                    Vector3D dir = track.LastVelocity / track.Speed;
                    Vector3D tip = track.LastPosition + dir * projLen;
                    MyRenderProxy.DebugDrawLine3D(
                        track.LastPosition,
                        tip,
                        solidColor,
                        Color.White,
                        cfg.DepthReadTrails,
                        false);
                }

                // 3. Impact / destruction marker
                if (cfg.ShowImpactMarkers && track.HasImpact)
                {
                    float impactAge = (float)(now - track.ImpactSimTime);
                    float alpha = MathHelper.Clamp(1.0f - (impactAge / maxAge), 0.15f, 0.9f);
                    float radius = track.IsSmallGrid ? 2.5f : 6.0f;

                    MyRenderProxy.DebugDrawSphere(
                        track.ImpactPosition,
                        radius,
                        solidColor,
                        alpha * 0.35f,
                        cfg.DepthReadTrails,
                        true,
                        true,
                        false);

                    // 3-axis impact cross
                    double arm = radius * 1.6;
                    Color crossColor = new Color(solidColor.R, solidColor.G, solidColor.B, (byte)(alpha * 255));
                    MyRenderProxy.DebugDrawLine3D(track.ImpactPosition - Vector3D.UnitX * arm, track.ImpactPosition + Vector3D.UnitX * arm, crossColor, crossColor, cfg.DepthReadTrails, false);
                    MyRenderProxy.DebugDrawLine3D(track.ImpactPosition - Vector3D.UnitY * arm, track.ImpactPosition + Vector3D.UnitY * arm, crossColor, crossColor, cfg.DepthReadTrails, false);
                    MyRenderProxy.DebugDrawLine3D(track.ImpactPosition - Vector3D.UnitZ * arm, track.ImpactPosition + Vector3D.UnitZ * arm, crossColor, crossColor, cfg.DepthReadTrails, false);
                }
            }
        }
    }
}
