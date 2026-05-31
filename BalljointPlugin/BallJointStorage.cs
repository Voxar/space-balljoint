using System;
using System.Globalization;
using Sandbox.Game.EntityComponents;
using Sandbox.ModAPI;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.ModAPI;

namespace Balljoint
{
    // Helpers for reading/writing per-block settings via MyModStorageComponent.
    // Storage guids must match Content/Data/EntityComponents.sbc — if they
    // diverge, save data never persists (the engine silently strips
    // unregistered guids on save).
    public static class BallJointStorage
    {
        public static readonly Guid BaseGuid = new Guid("bf23b6d1-a42d-49e9-aff8-7382cee18a97");
        public static readonly Guid TopGuid  = new Guid("984a4672-8562-490d-b3a2-79deec02f100");

        public struct BaseState
        {
            public float ConeRad;          // half-angle, radians
            public float TwistRad;         // ±limit, radians
            public float Friction;         // N·m

            // Three independent motor axes in the base block's rest frame.
            // Pitch rotates around base.Right; yaw around base.Forward;
            // twist around base.Up. Targets are angular velocities in rad/s
            // (signed). Torque caps the impulse the motor can apply per
            // tick. No min/max angle — the existing cone+twist limits act
            // as the hard stops.
            public float MotorPitchVel;
            public float MotorYawVel;
            public float MotorTwistVel;
            public float MotorPitchTorque;
            public float MotorYawTorque;
            public float MotorTwistTorque;

            public long  TopEntityId;      // 0 if detached

            public static BaseState Default => new BaseState
            {
                ConeRad          = (float)(45.0 * Math.PI / 180.0),
                TwistRad         = (float)(45.0 * Math.PI / 180.0),
                Friction         = 2000f,
                MotorPitchVel    = 0f,
                MotorYawVel      = 0f,
                MotorTwistVel    = 0f,
                MotorPitchTorque = 0f,
                MotorYawTorque   = 0f,
                MotorTwistTorque = 0f,
                TopEntityId      = 0L
            };
        }

        public static BaseState LoadBase(IMyEntity entity)
        {
            var s = BaseState.Default;
            var store = entity.Storage;
            if (store == null) return s;
            string raw;
            if (!store.TryGetValue(BaseGuid, out raw) || string.IsNullOrEmpty(raw)) return s;
            // Format (semicolon-delimited, missing trailing fields keep
            // their Default values — keeps old saves loadable):
            //   cone;twist;friction;topId
            //     ;pitchVel;yawVel;twistVel
            //     ;pitchTrq;yawTrq;twistTrq
            var parts = raw.Split(';');
            if (parts.Length >=  1) float.TryParse(parts[0], NumberStyles.Float,   CultureInfo.InvariantCulture, out s.ConeRad);
            if (parts.Length >=  2) float.TryParse(parts[1], NumberStyles.Float,   CultureInfo.InvariantCulture, out s.TwistRad);
            if (parts.Length >=  3) float.TryParse(parts[2], NumberStyles.Float,   CultureInfo.InvariantCulture, out s.Friction);
            if (parts.Length >=  4) long .TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out s.TopEntityId);
            if (parts.Length >=  5) float.TryParse(parts[4], NumberStyles.Float,   CultureInfo.InvariantCulture, out s.MotorPitchVel);
            if (parts.Length >=  6) float.TryParse(parts[5], NumberStyles.Float,   CultureInfo.InvariantCulture, out s.MotorYawVel);
            if (parts.Length >=  7) float.TryParse(parts[6], NumberStyles.Float,   CultureInfo.InvariantCulture, out s.MotorTwistVel);
            if (parts.Length >=  8) float.TryParse(parts[7], NumberStyles.Float,   CultureInfo.InvariantCulture, out s.MotorPitchTorque);
            if (parts.Length >=  9) float.TryParse(parts[8], NumberStyles.Float,   CultureInfo.InvariantCulture, out s.MotorYawTorque);
            if (parts.Length >= 10) float.TryParse(parts[9], NumberStyles.Float,   CultureInfo.InvariantCulture, out s.MotorTwistTorque);
            return s;
        }

        public static void SaveBase(IMyEntity entity, BaseState s)
        {
            if (entity == null)
            {
                VRage.Utils.MyLog.Default.WriteLine("[Balljoint] SaveBase: entity is null, skipping persist");
                return;
            }
            var store = entity.Storage;
            if (store == null)
            {
                store = new MyModStorageComponent();
                entity.Storage = store;
                // Vanilla MyTerminalBlock.SetCustomData_Internal does this
                // belt-and-braces (setter calls Components.Add, then explicit
                // Components.Add again). Reading entity.Storage after the
                // setter has sometimes returned null in fresh-spawn paths;
                // hold onto the local reference instead of re-reading.
                if (entity.Storage == null)
                {
                    entity.Components.Add<MyModStorageComponentBase>(store);
                }
            }
            store[BaseGuid] = string.Format(CultureInfo.InvariantCulture,
                "{0};{1};{2};{3};{4};{5};{6};{7};{8};{9}",
                s.ConeRad, s.TwistRad, s.Friction, s.TopEntityId,
                s.MotorPitchVel, s.MotorYawVel, s.MotorTwistVel,
                s.MotorPitchTorque, s.MotorYawTorque, s.MotorTwistTorque);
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
            if (entity == null) return;
            var store = entity.Storage;
            if (store == null)
            {
                store = new MyModStorageComponent();
                entity.Storage = store;
                if (entity.Storage == null) entity.Components.Add<MyModStorageComponentBase>(store);
            }
            store[TopGuid] = baseId.ToString(CultureInfo.InvariantCulture);
        }
    }
}
