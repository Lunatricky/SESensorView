using System;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;

namespace SESensorView.Core
{
    /// <summary>
    /// Phase 6B: opt-in PB script phase tag protocol.
    /// A programmable block on a tracked grid can report its current phase via:
    ///   1. Echo / DetailedInfo line: "[SV:TERMINAL]", "SV_PHASE=TERMINAL" or "SV_PHASE: TERMINAL"
    ///   2. CustomData section: "[SensorView]" then "Phase=TERMINAL" (optional "Color=#RRGGBB")
    /// Untagged grids keep PhaseRgba = 0 (team relation color). Allocates only when the phase changes.
    /// </summary>
    internal static class ScriptPhaseParser
    {
        public const int PollIntervalTicks = 10;
        private const int MaxPhaseLength = 24;
        private const string SectionHeader = "[SensorView]";

        private static readonly char[] PhaseBuf = new char[MaxPhaseLength];
        private static int _phaseLen;
        private static uint _explicitRgb;

        /// <summary>Polls PBs on the grid (throttled by caller) and updates track.ActivePhase / track.PhaseRgba.</summary>
        public static void Poll(MyCubeGrid grid, TrackedObject track)
        {
            if (grid == null || track == null)
                return;

            bool found = false;
            try
            {
                foreach (MyProgrammableBlock pb in grid.GetFatBlocks<MyProgrammableBlock>())
                {
                    if (pb == null || pb.Closed || !pb.IsFunctional)
                        continue;

                    _phaseLen = 0;
                    _explicitRgb = 0;
                    if (ParseCustomData(pb.CustomData) || ParseEcho(pb.DetailedInfo))
                    {
                        found = true;
                        break;
                    }
                }
            }
            catch (Exception)
            {
                found = false;
            }

            if (!found)
            {
                track.ActivePhase = null;
                track.PhaseRgba = 0;
                return;
            }

            if (!BufferEquals(track.ActivePhase))
                track.ActivePhase = new string(PhaseBuf, 0, _phaseLen);

            track.PhaseRgba = _explicitRgb != 0 ? _explicitRgb : GetPhaseRgba(track.ActivePhase);
        }

        private static bool BufferEquals(string s)
        {
            if (s == null || s.Length != _phaseLen)
                return false;
            for (int i = 0; i < _phaseLen; i++)
                if (s[i] != PhaseBuf[i])
                    return false;
            return true;
        }

        // ---------------- CustomData: [SensorView] Phase=X / Color=#RRGGBB ----------------
        private static bool ParseCustomData(string data)
        {
            if (string.IsNullOrEmpty(data))
                return false;

            int sec = data.IndexOf(SectionHeader, StringComparison.OrdinalIgnoreCase);
            if (sec < 0)
                return false;

            int i = sec + SectionHeader.Length;
            int len = data.Length;
            uint color = 0;
            bool gotPhase = false;

            while (i < len)
            {
                // line bounds
                int lineEnd = i;
                while (lineEnd < len && data[lineEnd] != '\n')
                    lineEnd++;
                int s = i, e = lineEnd;
                while (s < e && char.IsWhiteSpace(data[s])) s++;
                while (e > s && char.IsWhiteSpace(data[e - 1])) e--;

                if (e > s && data[s] == '[')
                    break; // next section

                if (StartsWithKey(data, s, e, "Phase"))
                {
                    int v = ValueStart(data, s + 5, e);
                    if (v >= 0)
                        gotPhase = CopyPhase(data, v, e);
                }
                else if (StartsWithKey(data, s, e, "Color"))
                {
                    int v = ValueStart(data, s + 5, e);
                    if (v >= 0)
                        color = ParseHexColor(data, v, e);
                }

                i = lineEnd + 1;
            }

            if (gotPhase)
                _explicitRgb = color;
            return gotPhase;
        }

        private static bool StartsWithKey(string data, int s, int e, string key)
        {
            if (e - s < key.Length)
                return false;
            return string.Compare(data, s, key, 0, key.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        private static int ValueStart(string data, int i, int e)
        {
            while (i < e && (data[i] == ' ' || data[i] == '\t')) i++;
            if (i >= e || (data[i] != '=' && data[i] != ':'))
                return -1;
            i++;
            while (i < e && (data[i] == ' ' || data[i] == '\t')) i++;
            return i < e ? i : -1;
        }

        private static uint ParseHexColor(string data, int i, int e)
        {
            if (i < e && data[i] == '#') i++;
            if (e - i < 6)
                return 0;
            uint rgb = 0;
            for (int k = 0; k < 6; k++)
            {
                int h = HexVal(data[i + k]);
                if (h < 0)
                    return 0;
                rgb = (rgb << 4) | (uint)h;
            }
            return 0xFF000000u | rgb;
        }

        private static int HexVal(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        private static bool IsPhaseChar(char c)
        {
            return char.IsLetterOrDigit(c) || c == '_' || c == '-';
        }

        private static bool CopyPhase(string data, int i, int e)
        {
            _phaseLen = 0;
            while (i < e && _phaseLen < MaxPhaseLength && IsPhaseChar(data[i]))
            {
                PhaseBuf[_phaseLen++] = char.ToUpperInvariant(data[i]);
                i++;
            }
            return _phaseLen > 0;
        }

        // ---------------- Echo / DetailedInfo: [SV:X] / SV_PHASE=X / SV_PHASE: X ----------------
        private static bool ParseEcho(StringBuilder sb)
        {
            if (sb == null)
                return false;
            int len = sb.Length;
            for (int i = 0; i < len; i++)
            {
                char c = sb[i];
                if (c == '[' && Match(sb, i + 1, "SV:"))
                {
                    int j = i + 4;
                    while (j < len && sb[j] == ' ') j++;
                    if (CopyPhaseSb(sb, j) && j + _phaseLen < len)
                    {
                        int k = j + _phaseLen;
                        while (k < len && sb[k] == ' ') k++;
                        if (k < len && sb[k] == ']')
                            return true;
                    }
                    _phaseLen = 0;
                }
                else if ((c == 'S' || c == 's') && Match(sb, i, "SV_PHASE"))
                {
                    int j = i + 8;
                    while (j < len && sb[j] == ' ') j++;
                    if (j < len && (sb[j] == '=' || sb[j] == ':'))
                    {
                        j++;
                        while (j < len && sb[j] == ' ') j++;
                        if (CopyPhaseSb(sb, j))
                            return true;
                    }
                    _phaseLen = 0;
                }
            }
            return false;
        }

        private static bool Match(StringBuilder sb, int i, string token)
        {
            if (i + token.Length > sb.Length)
                return false;
            for (int k = 0; k < token.Length; k++)
                if (char.ToUpperInvariant(sb[i + k]) != token[k])
                    return false;
            return true;
        }

        private static bool CopyPhaseSb(StringBuilder sb, int i)
        {
            _phaseLen = 0;
            int len = sb.Length;
            while (i < len && _phaseLen < MaxPhaseLength && IsPhaseChar(sb[i]))
            {
                PhaseBuf[_phaseLen++] = char.ToUpperInvariant(sb[i]);
                i++;
            }
            return _phaseLen > 0;
        }

        // ---------------- Palette ----------------
        /// <summary>Packed 0xAARRGGBB (alpha always 0xFF so non-zero). 0 = no phase.</summary>
        public static uint GetPhaseRgba(string phase)
        {
            if (string.IsNullOrEmpty(phase))
                return 0;
            switch (phase)
            {
                // MissileGuidance
                case "DETACH": return 0xFFD8DEE6u;      // silver-white
                case "BOOST": return 0xFFFFA020u;       // orange-amber
                case "CRUISE": return 0xFF40C8FFu;      // sky-blue / cyan
                case "LOCK": return 0xFFFF30C0u;        // magenta / hot pink
                case "TERMINAL": return 0xFFFF2030u;    // crimson-red
                // Flight Systems
                case "ORBIT_CLIMB": return 0xFF20FFE0u; // teal / aqua
                case "AUTO_LAND": return 0xFFFFD020u;   // gold / yellow
                case "DOCK": return 0xFF20E070u;        // emerald
                case "HOLD": return 0xFFB8A0FFu;        // lavender
            }
            return HashColor(phase);
        }

        private static uint HashColor(string phase)
        {
            uint h = 2166136261u;
            for (int i = 0; i < phase.Length; i++)
            {
                h ^= phase[i];
                h *= 16777619u;
            }
            float hue = (h % 360u) / 60f;
            const float s = 0.75f, v = 1.0f;
            int sector = (int)hue % 6;
            float f = hue - (int)hue;
            float p = v * (1f - s), q = v * (1f - s * f), t = v * (1f - s * (1f - f));
            float r, g, b;
            switch (sector)
            {
                case 0: r = v; g = t; b = p; break;
                case 1: r = q; g = v; b = p; break;
                case 2: r = p; g = v; b = t; break;
                case 3: r = p; g = q; b = v; break;
                case 4: r = t; g = p; b = v; break;
                default: r = v; g = p; b = q; break;
            }
            return 0xFF000000u | ((uint)(r * 255f) << 16) | ((uint)(g * 255f) << 8) | (uint)(b * 255f);
        }

        public static byte R(uint rgba) { return (byte)(rgba >> 16); }
        public static byte G(uint rgba) { return (byte)(rgba >> 8); }
        public static byte B(uint rgba) { return (byte)rgba; }
    }
}
