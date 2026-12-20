using System;
using System.Collections.Generic;
using System.IO;

namespace SESensorView.Replay
{
    internal enum ReplayRecordTag : byte
    {
        EntityDef = 1,
        Keyframe = 2,
        DeltaFrame = 3,
        SeekIndex = 4
    }

    internal enum ReplayEventKind : byte
    {
        MissileSpawn = 1,
        Impact = 2,
        BlockLightDamage = 3,
        BlockHeavyDamage = 4,
        BlockDestroyed = 5,
        EntityRemoved = 6,
        PhaseChange = 7,       // Phase 6B: IntParam = packed 0xAARRGGBB script phase color (0 = team color)
        BallisticImpact = 8    // Ballistic hit: Position = world hit point, HalfExtents = surface normal, IntParam = 1 if heavy round
    }

    [Flags]
    internal enum ReplayEntityFlags : byte
    {
        None = 0,
        SmallGrid = 1 << 0,
        VanillaMissile = 1 << 1,
        StaticGrid = 1 << 2
    }

    internal struct ReplayVec3D
    {
        public double X;
        public double Y;
        public double Z;

        public ReplayVec3D(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static ReplayVec3D Lerp(ReplayVec3D a, ReplayVec3D b, double t)
        {
            return new ReplayVec3D(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.Z + (b.Z - a.Z) * t);
        }
    }

    internal struct ReplayVec3
    {
        public float X;
        public float Y;
        public float Z;

        public ReplayVec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static ReplayVec3 Lerp(ReplayVec3 a, ReplayVec3 b, float t)
        {
            return new ReplayVec3(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.Z + (b.Z - a.Z) * t);
        }
    }

    internal struct ReplayQuat
    {
        public float X;
        public float Y;
        public float Z;
        public float W;

        public ReplayQuat(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        public static ReplayQuat Identity => new ReplayQuat(0f, 0f, 0f, 1f);

        public static ReplayQuat Slerp(ReplayQuat a, ReplayQuat b, float t)
        {
            float dot = a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
            if (dot < 0f)
            {
                dot = -dot;
                b = new ReplayQuat(-b.X, -b.Y, -b.Z, -b.W);
            }

            float w0, w1;
            if (dot > 0.9995f)
            {
                w0 = 1f - t;
                w1 = t;
            }
            else
            {
                double theta = Math.Acos(Math.Min(1.0, Math.Max(-1.0, dot)));
                double sinTheta = Math.Sin(theta);
                w0 = (float)(Math.Sin((1.0 - t) * theta) / sinTheta);
                w1 = (float)(Math.Sin(t * theta) / sinTheta);
            }

            float x = a.X * w0 + b.X * w1;
            float y = a.Y * w0 + b.Y * w1;
            float z = a.Z * w0 + b.Z * w1;
            float w = a.W * w0 + b.W * w1;
            float invLen = (float)(1.0 / Math.Sqrt(Math.Max(1e-12, x * x + y * y + z * z + w * w)));
            return new ReplayQuat(x * invLen, y * invLen, z * invLen, w * invLen);
        }
    }

    internal struct ReplayPlanetInfo
    {
        public string Name;
        public ReplayVec3D Center;
        public float AverageRadius;
        public float AtmosphereRadius;
    }

    internal struct ReplayProxyBox
    {
        public ReplayVec3 Center;
        public ReplayVec3 HalfExtents;
    }

    internal sealed class ReplayEntityDef
    {
        public long EntityId;
        public string DisplayName;
        public ReplayEntityFlags Flags;
        public byte InitialRelation;
        public float GridSize;
        public ReplayVec3 LocalAabbMin;
        public ReplayVec3 LocalAabbMax;
        public ReplayProxyBox[] ProxyBoxes;
    }

    internal struct ReplayEntityState
    {
        public long EntityId;
        public ReplayVec3D Position;
        public ReplayQuat Orientation;
        public ReplayVec3 LinearVelocity;
        public int BlockCount;
        public byte Relation;
        public bool IsAlive;
    }

    internal struct ReplayEvent
    {
        public ReplayEventKind Kind;
        public long EntityId;
        public ReplayVec3D Position;      // World position for Impact/Spawn, or grid-local center for BlockDamage
        public ReplayVec3 HalfExtents;    // Used for BlockDamage/Destroyed boxes; X = speed for Impact
        public byte Relation;
        public int IntParam;              // Block coordinate hash or auxiliary value
    }

    internal sealed class ReplayFrame
    {
        public bool IsKeyframe;
        public int TickIndex;
        public double TimeSeconds;
        public List<ReplayEntityState> States = new List<ReplayEntityState>(32);
        public List<ReplayEvent> Events = new List<ReplayEvent>(8);
    }

    internal struct ReplaySeekEntry
    {
        public double TimeSeconds;
        public int TickIndex;
        public long ByteOffset;
    }

    internal sealed class ReplayHeader
    {
        public const uint Magic = 0x50525653; // "SVRP" little-endian
        public const ushort FormatVersion = 2; // v2: PhaseChange + BallisticImpact events (record layout unchanged)
        public const ushort MinReadableVersion = 1;
        public const int TrailerSizeBytes = 48;

        public ushort Version = FormatVersion;
        public string WorldName = string.Empty;
        public int RecordRateHz = 30;
        public long StartUtcTicks;
        public List<ReplayPlanetInfo> Planets = new List<ReplayPlanetInfo>(4);
    }

#pragma warning disable CS0649
    internal struct ReplayFooter
    {
        public long SeekIndexOffset;
        public int SeekIndexCount;
        public int FrameCount;
        public int EntityCount;
        public double DurationSeconds;
        public uint Magic;
        public ushort Version;
    }
#pragma warning restore CS0649

    internal static class ReplayBinaryIo
    {
        public static void WriteVec3D(BinaryWriter w, ReplayVec3D v)
        {
            w.Write(v.X);
            w.Write(v.Y);
            w.Write(v.Z);
        }

        public static ReplayVec3D ReadVec3D(BinaryReader r)
        {
            return new ReplayVec3D(r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
        }

        public static void WriteVec3(BinaryWriter w, ReplayVec3 v)
        {
            w.Write(v.X);
            w.Write(v.Y);
            w.Write(v.Z);
        }

        public static ReplayVec3 ReadVec3(BinaryReader r)
        {
            return new ReplayVec3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        }

        public static void WriteQuat(BinaryWriter w, ReplayQuat q)
        {
            w.Write(q.X);
            w.Write(q.Y);
            w.Write(q.Z);
            w.Write(q.W);
        }

        public static ReplayQuat ReadQuat(BinaryReader r)
        {
            return new ReplayQuat(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        }

        public static void WriteEntityDef(BinaryWriter w, ReplayEntityDef def)
        {
            w.Write(def.EntityId);
            w.Write(def.DisplayName ?? string.Empty);
            w.Write((byte)def.Flags);
            w.Write(def.InitialRelation);
            w.Write(def.GridSize);
            WriteVec3(w, def.LocalAabbMin);
            WriteVec3(w, def.LocalAabbMax);

            int boxCount = def.ProxyBoxes != null ? def.ProxyBoxes.Length : 0;
            w.Write((ushort)Math.Min(boxCount, ushort.MaxValue));
            for (int i = 0; i < boxCount && i < ushort.MaxValue; i++)
            {
                WriteVec3(w, def.ProxyBoxes[i].Center);
                WriteVec3(w, def.ProxyBoxes[i].HalfExtents);
            }
        }

        public static ReplayEntityDef ReadEntityDef(BinaryReader r)
        {
            var def = new ReplayEntityDef
            {
                EntityId = r.ReadInt64(),
                DisplayName = r.ReadString(),
                Flags = (ReplayEntityFlags)r.ReadByte(),
                InitialRelation = r.ReadByte(),
                GridSize = r.ReadSingle(),
                LocalAabbMin = ReadVec3(r),
                LocalAabbMax = ReadVec3(r)
            };

            int boxCount = r.ReadUInt16();
            if (boxCount > 0)
            {
                def.ProxyBoxes = new ReplayProxyBox[boxCount];
                for (int i = 0; i < boxCount; i++)
                {
                    def.ProxyBoxes[i] = new ReplayProxyBox
                    {
                        Center = ReadVec3(r),
                        HalfExtents = ReadVec3(r)
                    };
                }
            }
            else
            {
                def.ProxyBoxes = new ReplayProxyBox[0];
            }

            return def;
        }

        public static void WriteEntityState(BinaryWriter w, ReplayEntityState s)
        {
            w.Write(s.EntityId);
            WriteVec3D(w, s.Position);
            WriteQuat(w, s.Orientation);
            WriteVec3(w, s.LinearVelocity);
            w.Write(s.BlockCount);
            w.Write(s.Relation);
            w.Write(s.IsAlive);
        }

        public static ReplayEntityState ReadEntityState(BinaryReader r)
        {
            return new ReplayEntityState
            {
                EntityId = r.ReadInt64(),
                Position = ReadVec3D(r),
                Orientation = ReadQuat(r),
                LinearVelocity = ReadVec3(r),
                BlockCount = r.ReadInt32(),
                Relation = r.ReadByte(),
                IsAlive = r.ReadBoolean()
            };
        }

        public static void WriteEvent(BinaryWriter w, ReplayEvent ev)
        {
            w.Write((byte)ev.Kind);
            w.Write(ev.EntityId);
            WriteVec3D(w, ev.Position);
            WriteVec3(w, ev.HalfExtents);
            w.Write(ev.Relation);
            w.Write(ev.IntParam);
        }

        public static ReplayEvent ReadEvent(BinaryReader r)
        {
            return new ReplayEvent
            {
                Kind = (ReplayEventKind)r.ReadByte(),
                EntityId = r.ReadInt64(),
                Position = ReadVec3D(r),
                HalfExtents = ReadVec3(r),
                Relation = r.ReadByte(),
                IntParam = r.ReadInt32()
            };
        }
    }
}
