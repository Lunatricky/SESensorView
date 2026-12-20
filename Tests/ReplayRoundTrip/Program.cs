using System;
using System.Collections.Generic;
using System.IO;
using SESensorView.Replay;

internal static class Program
{
    private static int _fail;
    private static void Check(bool ok, string what) { if (!ok) { _fail++; Console.WriteLine("FAIL: " + what); } }

    private static int Main()
    {
        string path = Path.Combine(Path.GetTempPath(), "sv_roundtrip_" + Guid.NewGuid().ToString("N") + ".svreplay");
        try
        {
            var header = new ReplayHeader { WorldName = "RoundTrip World", RecordRateHz = 30, StartUtcTicks = 638000000000000000L };
            header.Planets.Add(new ReplayPlanetInfo { Name = "EarthLike", Center = new ReplayVec3D(0, 0, 0), AverageRadius = 60000f, AtmosphereRadius = 72000f });

            var def = new ReplayEntityDef
            {
                EntityId = 1001, DisplayName = "Fighter", Flags = ReplayEntityFlags.SmallGrid, InitialRelation = 1, GridSize = 0.5f,
                LocalAabbMin = new ReplayVec3(-2, -1, -3), LocalAabbMax = new ReplayVec3(2, 1, 3),
                ProxyBoxes = new[] { new ReplayProxyBox { Center = new ReplayVec3(0, 0, 0), HalfExtents = new ReplayVec3(2, 1, 3) } }
            };

            const int frames = 90;
            using (var w = new ReplayWriter(path, header))
            {
                w.WriteEntityDef(def);
                for (int i = 0; i < frames; i++)
                {
                    var f = new ReplayFrame { IsKeyframe = i % 30 == 0, TickIndex = i * 2, TimeSeconds = i / 30.0 };
                    f.States.Add(new ReplayEntityState { EntityId = 1001, Position = new ReplayVec3D(i * 10.0, 0, 0), Orientation = ReplayQuat.Identity, LinearVelocity = new ReplayVec3(300, 0, 0), BlockCount = 42, Relation = 1, IsAlive = true });
                    if (i == 45)
                    {
                        f.Events.Add(new ReplayEvent { Kind = ReplayEventKind.PhaseChange, EntityId = 1001, Position = new ReplayVec3D(450, 0, 0), Relation = 1, IntParam = unchecked((int)0xFFFF8800u) });
                        f.Events.Add(new ReplayEvent { Kind = ReplayEventKind.BallisticImpact, Position = new ReplayVec3D(451, 2, 3), HalfExtents = new ReplayVec3(0, 1, 0), Relation = 2, IntParam = 1 });
                        f.Events.Add(new ReplayEvent { Kind = ReplayEventKind.Impact, EntityId = 1001, Position = new ReplayVec3D(452, 0, 0), HalfExtents = new ReplayVec3(300, 0, 0), Relation = 1 });
                    }
                    w.WriteFrame(f);
                }
                w.FinalizeFile();
            }

            using (var r = new ReplayReader(path))
            {
                Check(r.Header.Version == ReplayHeader.FormatVersion, "version");
                Check(r.Header.WorldName == "RoundTrip World", "world name");
                Check(r.Header.Planets.Count == 1 && r.Header.Planets[0].Name == "EarthLike", "planets");
                Check(r.Footer.FrameCount == frames, "frame count " + r.Footer.FrameCount);
                Check(r.Entities.ContainsKey(1001) && r.Entities[1001].DisplayName == "Fighter" && r.Entities[1001].ProxyBoxes.Length == 1, "entity def");
                Check(r.SeekIndex.Count >= 3, "seek index " + r.SeekIndex.Count);

                var snap = r.InterpolateAt(1.0 + 1.0 / 60.0);
                ReplayEntityState s;
                Check(snap.Entities.TryGetValue(1001, out s) && Math.Abs(s.Position.X - 305.0) < 0.6, "interpolated position");

                var ev = r.InterpolateAt(1.5, 0.2).RecentEvents;
                bool phase = false, ball = false, imp = false;
                foreach (var e in ev)
                {
                    if (e.Kind == ReplayEventKind.PhaseChange && unchecked((uint)e.IntParam) == 0xFFFF8800u && e.EntityId == 1001) phase = true;
                    if (e.Kind == ReplayEventKind.BallisticImpact && e.IntParam == 1 && Math.Abs(e.HalfExtents.Y - 1f) < 1e-6 && e.Relation == 2) ball = true;
                    if (e.Kind == ReplayEventKind.Impact && Math.Abs(e.HalfExtents.X - 300f) < 1e-3) imp = true;
                }
                Check(phase, "PhaseChange event");
                Check(ball, "BallisticImpact event");
                Check(imp, "Impact event");
            }
        }
        catch (Exception ex) { _fail++; Console.WriteLine("FAIL: exception " + ex); }
        finally { try { File.Delete(path); } catch { } }

        Console.WriteLine(_fail == 0 ? "PASS: .svreplay round-trip" : "FAILED: " + _fail + " check(s)");
        return _fail == 0 ? 0 : 1;
    }
}
