using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using VRage.Game;

namespace SESensorView.Core
{
    /// <summary>
    /// Resolves an ammo definition (projectile or missile) to its proper player-facing name.
    /// Vanilla ammo uses fixed English names; modded ammo uses its magazine DisplayNameText
    /// (trimmed of container words), then the ammo DisplayNameText, then the subtype.
    /// Results are cached per MyDefinitionId; the cache is cleared on session reset.
    /// </summary>
    internal static class AmmoNameHelper
    {
        private static readonly Dictionary<string, string> Vanilla = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "SmallCaliber", "5.56x45mm NATO" },
            { "SmallPiercingCaliber", "5.56x45mm Piercing" },
            { "AntiPersonnelTurretMunition", "Anti-Personnel Round" },
            { "PistolCaliber", "Pistol Round" },
            { "LargeCaliber", "25x184mm NATO" },
            { "AutocannonShell", "Autocannon Shell" },
            { "Missile", "Rocket" },
            { "MissileHoming", "Homing Rocket" },
            { "Torpedo", "Standard Torpedo" },
            { "Torpedo_Heavy", "Heavy Torpedo" },
            { "Torpedo_Seeking", "Seeking Torpedo" },
            { "Torpedo_Piercing", "Piercing Torpedo" },
            { "LargeCalibreShell", "Artillery Shell" },
            { "MediumCalibreShell", "Assault Cannon Shell" },
            { "LargeRailgunSlug", "Large Railgun Sabot" },
            { "SmallRailgunSlug", "Small Railgun Sabot" },
            { "Flare", "Flare" },
            { "FireworkBlue", "Firework Blue" },
            { "FireworkGreen", "Firework Green" },
            { "FireworkRed", "Firework Red" },
            { "FireworkPink", "Firework Pink" },
            { "FireworkYellow", "Firework Yellow" },
            { "FireworkRainbow", "Firework Rainbow" },
        };

        private static readonly string[] TrimWords = { " Magazine", " Container", " Clip", " Box", " Ammo", " Mag" };

        private static readonly Dictionary<MyDefinitionId, string> Cache = new Dictionary<MyDefinitionId, string>();
        private static Dictionary<MyDefinitionId, string> _magNames;

        private static readonly Dictionary<MyDefinitionId, string> MagCache = new Dictionary<MyDefinitionId, string>();

        /// <summary>
        /// Missiles/torpedoes: vanilla ammo subtypes map to fixed names; otherwise prefer the fired
        /// magazine's name, since modded magazines can share a single base ammo definition.
        /// </summary>
        public static string ResolveMissile(MyDefinitionBase ammoDef, MyDefinitionBase magDef, string fallback)
        {
            if (magDef == null || ammoDef == null || Vanilla.ContainsKey(ammoDef.Id.SubtypeName ?? string.Empty))
                return Resolve(ammoDef, fallback);

            string name;
            if (MagCache.TryGetValue(magDef.Id, out name))
                return name;

            name = !string.IsNullOrEmpty(magDef.DisplayNameText) ? Trim(magDef.DisplayNameText) : null;
            if (string.IsNullOrEmpty(name))
                name = Resolve(ammoDef, fallback);
            else if (name.Length > 28)
                name = name.Substring(0, 28);

            MagCache[magDef.Id] = name;
            return name;
        }

        public static string Resolve(MyDefinitionBase ammoDef, string fallback)
        {
            if (ammoDef == null)
                return fallback;

            string name;
            if (Cache.TryGetValue(ammoDef.Id, out name))
                return name;

            string subtype = ammoDef.Id.SubtypeName ?? string.Empty;
            if (!Vanilla.TryGetValue(subtype, out name))
            {
                name = null;
                try
                {
                    BuildMagazineMap();
                    if (_magNames != null)
                        _magNames.TryGetValue(ammoDef.Id, out name);
                }
                catch
                {
                    name = null;
                }

                if (string.IsNullOrEmpty(name))
                    name = !string.IsNullOrEmpty(ammoDef.DisplayNameText) ? ammoDef.DisplayNameText : subtype;
                if (string.IsNullOrEmpty(name))
                    name = fallback;
                if (name != null && name.Length > 28)
                    name = name.Substring(0, 28);
            }

            Cache[ammoDef.Id] = name;
            return name;
        }

        private static void BuildMagazineMap()
        {
            if (_magNames != null || MyDefinitionManager.Static == null)
                return;

            var map = new Dictionary<MyDefinitionId, string>();
            foreach (var def in MyDefinitionManager.Static.GetAllDefinitions())
            {
                var mag = def as MyAmmoMagazineDefinition;
                if (mag == null || map.ContainsKey(mag.AmmoDefinitionId))
                    continue;
                string text = mag.DisplayNameText;
                if (string.IsNullOrEmpty(text))
                    continue;
                map[mag.AmmoDefinitionId] = Trim(text);
            }
            _magNames = map;
        }

        private static string Trim(string text)
        {
            string t = text.Trim();
            bool changed = true;
            while (changed)
            {
                changed = false;
                for (int i = 0; i < TrimWords.Length; i++)
                {
                    if (t.Length > TrimWords[i].Length + 2 && t.EndsWith(TrimWords[i], StringComparison.OrdinalIgnoreCase))
                    {
                        t = t.Substring(0, t.Length - TrimWords[i].Length).TrimEnd();
                        changed = true;
                    }
                }
            }
            return t;
        }

        public static void Clear()
        {
            Cache.Clear();
            MagCache.Clear();
            _magNames = null;
        }
    }
}
