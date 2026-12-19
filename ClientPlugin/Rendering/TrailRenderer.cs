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
                        Vector4 segColor = new Vector4(baseColor.X, baseColor.Y, baseColor.Z, fade * 0.9f);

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
                    float alpha = MathHelper.Clamp(1.0f - (age / maxAge), 0.15f, 0.9f);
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
        }
    }
}
