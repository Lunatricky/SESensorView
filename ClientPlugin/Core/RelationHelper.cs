using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRage.Game;
using VRageMath;

namespace SESensorView.Core
{
    public enum SensorRelation
    {
        Own = 0,
        Friendly = 1,
        Enemy = 2,
        Neutral = 3
    }

    internal static class RelationHelper
    {
        // War Thunder Sensor View inspired palette
        public static readonly Color ColorOwn = new Color(255, 220, 60, 255);       // Bright yellow
        public static readonly Color ColorFriendly = new Color(70, 185, 255, 255);  // Cyan-blue
        public static readonly Color ColorEnemy = new Color(255, 70, 60, 255);      // Bright red
        public static readonly Color ColorNeutral = new Color(210, 215, 220, 255);  // Light grey-white

        public static SensorRelation ClassifyGrid(MyCubeGrid grid)
        {
            if (grid == null)
                return SensorRelation.Neutral;

            long localPlayerId = MySession.Static != null ? MySession.Static.LocalPlayerId : 0L;
            if (localPlayerId == 0L)
                return SensorRelation.Neutral;

            long ownerId = 0L;
            if (grid.BigOwners != null && grid.BigOwners.Count > 0)
                ownerId = grid.BigOwners[0];
            else if (grid.SmallOwners != null && grid.SmallOwners.Count > 0)
                ownerId = grid.SmallOwners[0];

            return ClassifyOwner(ownerId, localPlayerId);
        }

        public static SensorRelation ClassifyOwner(long ownerId, long localPlayerId)
        {
            if (ownerId == 0L || localPlayerId == 0L)
                return SensorRelation.Neutral;

            if (ownerId == localPlayerId)
                return SensorRelation.Own;

            MyRelationsBetweenPlayerAndBlock rel = MyIDModule.GetRelationPlayerBlock(
                ownerId,
                localPlayerId,
                MyOwnershipShareModeEnum.Faction,
                MyRelationsBetweenPlayerAndBlock.Neutral,
                MyRelationsBetweenFactions.Neutral,
                MyRelationsBetweenPlayerAndBlock.FactionShare,
                MyRelationsBetweenPlayerAndBlock.NoOwnership);

            switch (rel)
            {
                case MyRelationsBetweenPlayerAndBlock.Owner:
                    return SensorRelation.Own;
                case MyRelationsBetweenPlayerAndBlock.FactionShare:
                case MyRelationsBetweenPlayerAndBlock.Friends:
                    return SensorRelation.Friendly;
                case MyRelationsBetweenPlayerAndBlock.Enemies:
                    return SensorRelation.Enemy;
                default:
                    return SensorRelation.Neutral;
            }
        }

        public static Color GetColor(SensorRelation relation)
        {
            switch (relation)
            {
                case SensorRelation.Own: return ColorOwn;
                case SensorRelation.Friendly: return ColorFriendly;
                case SensorRelation.Enemy: return ColorEnemy;
                default: return ColorNeutral;
            }
        }

        public static Vector4 GetVector4Color(SensorRelation relation, float alpha = 1.0f)
        {
            Color c = GetColor(relation);
            return new Vector4(c.R / 255f, c.G / 255f, c.B / 255f, alpha);
        }
    }
}
