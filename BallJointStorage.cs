using System;
using System.Globalization;
using Sandbox.Game.EntityComponents;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRage.ModAPI;

namespace Balljoint
{
    // Helpers for reading/writing per-block settings via MyModStorageComponent.
    // Storage guids must match Content/Data/EntityComponents.sbc — if they
    // diverge, save data never persists (the engine silently strips
    // unregistered guids on save).
    internal static class BallJointStorage
    {
        public static readonly Guid BaseGuid = new Guid("bf23b6d1-a42d-49e9-aff8-7382cee18a97");
        public static readonly Guid TopGuid  = new Guid("984a4672-8562-490d-b3a2-79deec02f100");

        public struct BaseState
        {
            public float ConeRad;       // half-angle, radians
            public float TwistRad;      // ±limit, radians
            public float Friction;      // N·m
            public long  TopEntityId;   // 0 if detached

            public static BaseState Default => new BaseState
            {
                ConeRad     = (float)(45.0 * Math.PI / 180.0),
                TwistRad    = (float)(45.0 * Math.PI / 180.0),
                Friction    = 1000f,
                TopEntityId = 0L
            };
        }

        public static BaseState LoadBase(IMyEntity entity)
        {
            var s = BaseState.Default;
            var store = entity.Storage;
            if (store == null) return s;
            string raw;
            if (!store.TryGetValue(BaseGuid, out raw) || string.IsNullOrEmpty(raw)) return s;
            // Format: "cone;twist;friction;topId"
            var parts = raw.Split(';');
            if (parts.Length >= 1) float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out s.ConeRad);
            if (parts.Length >= 2) float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out s.TwistRad);
            if (parts.Length >= 3) float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out s.Friction);
            if (parts.Length >= 4) long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out s.TopEntityId);
            return s;
        }

        public static void SaveBase(IMyEntity entity, BaseState s)
        {
            if (entity.Storage == null) entity.Storage = new MyModStorageComponent();
            entity.Storage[BaseGuid] = string.Format(CultureInfo.InvariantCulture,
                "{0};{1};{2};{3}", s.ConeRad, s.TwistRad, s.Friction, s.TopEntityId);
        }

        public static long LoadTopBaseId(IMyEntity entity)
        {
            var store = entity.Storage;
            string raw;
            if (store == null || !store.TryGetValue(TopGuid, out raw) || string.IsNullOrEmpty(raw)) return 0L;
            long v;
            long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);
            return v;
        }

        public static void SaveTopBaseId(IMyEntity entity, long baseId)
        {
            if (entity.Storage == null) entity.Storage = new MyModStorageComponent();
            entity.Storage[TopGuid] = baseId.ToString(CultureInfo.InvariantCulture);
        }
    }
}
