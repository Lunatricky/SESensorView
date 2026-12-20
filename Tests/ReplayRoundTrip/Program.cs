using System;
using System.IO;
using SESensorView.Replay;

internal static class Program
{
    private static int _fail;

    private static void Check(bool cond, string name)
    {
        if (!cond)
        {
            _fail++;
            Console.WriteLine("FAIL: " + name);
        }
    }

    private static string WriteSyntheticReplay(string worldName, double impactTime, double missileSpawnTime, double xOffset)
    {
        string path = Path.Combine(Path.GetTempPath(), "svreplay_test_" + Guid.NewGuid().ToString("N") + ".svreplay");
        var header = new ReplayHeader
        {
            WorldName = worldName,
            RecordRateHz = 30,
            StartUtcTicks = DateTime.UtcNow.Ticks
        };
        header.Planets.Add(new ReplayPlanetInfo
        {
            Name = "EarthLike",
            Center = new ReplayVec3D(0, 0, 0),
            AverageRadius = 60000f,
            AtmosphereRadius = 67200f
        });

        using (var w = new ReplayWriter(path, header))
        {
            w.WriteEntityDef(new ReplayEntityDef
            {
                EntityId = 1001,
                DisplayName = "Fighter",
                Flags = ReplayEntityFlags.SmallGrid,
                InitialRelation = 1,
                GridSize = 0.5f,
                LocalAabbMin = new ReplayVec3(-5f, -2f, -6f),
                LocalAabbMax = new ReplayVec3(5f, 2f, 6f),
                ProxyBoxes = new[]
                {
                    new ReplayProxyBox
                    {
                        Center = new ReplayVec3(0f, 0f, 0f),
                        HalfExtents = new ReplayVec3(5f, 2f, 6f)
                    }
                }
            });

            bool missileDefined = false;
            int totalFrames = 90; // 3.0 seconds at 30 Hz
            int impactFrame = (int)Math.Round(impactTime * 30.0);
            int spawnFrame = (int)Math.Round(missileSpawnTime * 30.0);
            int phaseFrame = 45; // 1.5s

            for (int i = 0; i < totalFrames; i++)
            {
                double t = i / 30.0;
                if (i == spawnFrame && !missileDefined)
                {
                    missileDefined = true;
                    w.WriteEntityDef(new ReplayEntityDef
                    {
                        EntityId = 2002,
                        DisplayName = "Torpedo",
                        Flags = ReplayEntityFlags.VanillaMissile,
                        InitialRelation = 2,
                        GridSize = 0.5f,
                        LocalAabbMin = new ReplayVec3(-0.25f, -0.25f, -0.75f),
                        LocalAabbMax = new ReplayVec3(0.25f, 0.25f, 0.75f),
                        ProxyBoxes = new[]
                        {
                            new ReplayProxyBox
                            {
                                Center = new ReplayVec3(0f, 0f, 0f),
                                HalfExtents = new ReplayVec3(0.25f, 0.25f, 0.75f)
                            }
                        }
                    });
                }

                var f = new ReplayFrame
                {
                    IsKeyframe = (i % 30) == 0,
                    TickIndex = i * 2,
                    TimeSeconds = t
                };

                f.States.Add(new ReplayEntityState
                {
                    EntityId = 1001,
                    Position = new ReplayVec3D(xOffset + t * 300.0, 10.0, 0.0),
                    Orientation = ReplayQuat.Identity,
                    LinearVelocity = new ReplayVec3(300f, 0f, 0f),
                    BlockCount = 42,
                    Relation = 1,
                    IsAlive = true
                });

                if (i >= spawnFrame && i <= impactFrame)
                {
                    f.States.Add(new ReplayEntityState
                    {
                        EntityId = 2002,
                        Position = new ReplayVec3D(xOffset + 500.0 - (t - missileSpawnTime) * 100.0, 10.0, 0.0),
                        Orientation = ReplayQuat.Identity,
                        LinearVelocity = new ReplayVec3(-100f, 0f, 0f),
                        BlockCount = 1,
                        Relation = 2,
                        IsAlive = i < impactFrame
                    });
                }

                if (i == phaseFrame)
                {
                    f.Events.Add(new ReplayEvent
                    {
                        Kind = ReplayEventKind.PhaseChange,
                        EntityId = 1001,
                        IntParam = unchecked((int)0xFFFF8800u)
                    });
                    f.Events.Add(new ReplayEvent
                    {
                        Kind = ReplayEventKind.BallisticImpact,
                        EntityId = 0,
                        Position = new ReplayVec3D(100, 20, 30),
                        HalfExtents = new ReplayVec3(0f, 1f, 0f),
                        Relation = 2,
                        IntParam = 1
                    });
                }

                if (i == impactFrame)
                {
                    f.Events.Add(new ReplayEvent
                    {
                        Kind = ReplayEventKind.Impact,
                        EntityId = 2002,
                        Position = new ReplayVec3D(xOffset + 450.0, 10.0, 0.0),
                        HalfExtents = new ReplayVec3(300f, 0f, 0f),
                        Relation = 2,
                        IntParam = 0
                    });
                    f.Events.Add(new ReplayEvent
                    {
                        Kind = ReplayEventKind.EntityRemoved,
                        EntityId = 2002
                    });
                }

                w.WriteFrame(f);
            }

            // Finalized on Dispose()
        }

        return path;
    }

    private static int Main()
    {
        string pathA = null;
        string pathB = null;
        try
        {
            // Run A: missile spawns at 0.5s, impacts at 1.5s
            pathA = WriteSyntheticReplay("RoundTrip World", impactTime: 1.5, missileSpawnTime: 0.5, xOffset: 0.0);
            // Run B: missile spawns at 1.0s, impacts at 2.1s
            pathB = WriteSyntheticReplay("RoundTrip World B", impactTime: 2.1, missileSpawnTime: 1.0, xOffset: 50.0);

            // 1. Original ReplayReader round-trip checks
            using (var r = new ReplayReader(pathA))
            {
                Check(r.Header.Version == ReplayHeader.FormatVersion, "version");
                Check(r.Header.WorldName == "RoundTrip World", "world name");
                Check(r.Header.Planets.Count == 1 && r.Header.Planets[0].Name == "EarthLike", "planets");
                Check(r.Footer.FrameCount == 90, "frame count " + r.Footer.FrameCount);
                Check(r.Entities.ContainsKey(1001) && r.Entities[1001].DisplayName == "Fighter" && r.Entities[1001].ProxyBoxes.Length == 1, "entity def");
                Check(r.SeekIndex.Count >= 3, "seek index " + r.SeekIndex.Count);

                var snap = r.InterpolateAt(1.0 + 1.0 / 60.0);
                ReplayEntityState s;
                Check(snap.Entities.TryGetValue(1001, out s) && Math.Abs(s.Position.X - 305.0) < 0.6, "reader interpolated position");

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

            // 2. Phase 4B ReplayPlaybackSession checks (summary, forward/backward scrub, spawns, impacts, phase, dual-run)
            ReplayFileSummary sum = ReplayPlaybackSession.ReadSummary(pathA);
            Check(sum.IsValid && sum.WorldName == "RoundTrip World" && sum.FrameCount == 90, "ReadSummary valid");

            ReplayPlaybackSession sessA = ReplayPlaybackSession.Load(pathA);
            ReplayPlaybackSession sessB = ReplayPlaybackSession.Load(pathB);
            var eval = new ReplayEvaluatedFrame();

            // Before missile spawn (t = 0.2s): only Fighter (1001), no Torpedo (2002), no impacts, phase = 0
            sessA.EvaluateAt(0.2, 10.0, 10.0, eval);
            Check(eval.Entities.Count == 1 && eval.Entities[0].EntityId == 1001, "before spawn: only Fighter");
            Check(eval.Entities[0].PhaseRgba == 0u, "before phase change: PhaseRgba == 0");
            Check(eval.ActiveImpacts.Count == 0 && eval.ActiveBallisticImpacts.Count == 0, "before impact: 0 impacts");

            // Mid-flight (t = 1.0 + 1/60): both entities alive, exact lerp position X = 305.0
            sessA.EvaluateAt(1.0 + 1.0 / 60.0, 10.0, 10.0, eval);
            Check(eval.Entities.Count == 2, "mid-flight: 2 entities");
            EvaluatedGhostEntity fighter = eval.Entities[0].EntityId == 1001 ? eval.Entities[0] : eval.Entities[1];
            Check(Math.Abs(fighter.Position.X - 305.0) < 0.05, "playback lerp position X=" + fighter.Position.X);

            // After impact & phase change (t = 1.6s): phase active, 1 impact, 1 ballistic impact, torpedo dead
            sessA.EvaluateAt(1.6, 10.0, 10.0, eval);
            EvaluatedGhostEntity fighterAfter = eval.Entities[0].EntityId == 1001 ? eval.Entities[0] : eval.Entities[1];
            EvaluatedGhostEntity torpAfter = eval.Entities[0].EntityId == 2002 ? eval.Entities[0] : eval.Entities[1];
            Check(fighterAfter.PhaseRgba == 0xFFFF8800u, "after phase change: PhaseRgba == 0xFFFF8800");
            Check(!torpAfter.IsAlive, "after impact: torpedo dead");
            Check(eval.ActiveImpacts.Count == 1, "after impact: 1 impact marker");
            Check(eval.ActiveBallisticImpacts.Count == 1, "after impact: 1 ballistic impact");

            // Scrub BACKWARD to t = 0.2s: zero stale state! Torpedo gone, phase reset to 0, impacts gone!
            sessA.EvaluateAt(0.2, 10.0, 10.0, eval);
            Check(eval.Entities.Count == 1 && eval.Entities[0].EntityId == 1001, "backward scrub: torpedo gone");
            Check(eval.Entities[0].PhaseRgba == 0u, "backward scrub: phase reset to 0");
            Check(eval.ActiveImpacts.Count == 0 && eval.ActiveBallisticImpacts.Count == 0, "backward scrub: 0 stale impacts");

            // StepFrame forward & backward
            double step1 = sessA.StepFrameTime(1.0, 1);
            double stepBack = sessA.StepFrameTime(step1, -1);
            Check(Math.Abs(step1 - (31.0 / 30.0)) < 1e-6, "StepFrame +1");
            Check(Math.Abs(stepBack - 1.0) < 1e-6, "StepFrame -1");

            // Dual-Run Alignment: StartTime vs FirstImpact
            double startOff = ReplayPlaybackSession.ComputeComparisonOffset(sessA, sessB, DualRunAlignMode.StartTime);
            double impOff = ReplayPlaybackSession.ComputeComparisonOffset(sessA, sessB, DualRunAlignMode.FirstImpact);
            Check(Math.Abs(startOff) < 1e-9, "StartTime align offset == 0");
            Check(Math.Abs(impOff - (2.1 - 1.5)) < 1e-6, "FirstImpact align offset == 0.6s (got " + impOff + ")");
        }
        catch (Exception ex)
        {
            _fail++;
            Console.WriteLine("FAIL: exception " + ex);
        }
        finally
        {
            try { if (pathA != null) File.Delete(pathA); } catch { }
            try { if (pathB != null) File.Delete(pathB); } catch { }
        }

        Console.WriteLine(_fail == 0 ? "PASS: .svreplay round-trip + Phase 4B playback & dual-run tests" : "FAILED: " + _fail + " check(s)");
        return _fail == 0 ? 0 : 1;
    }
}
