using System;
using ProtoBuf;
using Sandbox.ModAPI;

namespace Balljoint
{
    [ProtoContract]
    public sealed class BallJointMsg
    {
        public const ushort Channel = 0x4231; // arbitrary stable id ("B1")

        public enum Op : byte
        {
            SetCone = 1,
            SetTwist = 2,
            SetFriction = 3,
            Attach = 4,
            Detach = 5
        }

        [ProtoMember(1)] public Op Operation;
        [ProtoMember(2)] public long BaseEntityId;
        [ProtoMember(3)] public float Value;
        [ProtoMember(4)] public ulong SenderSteamId;
    }

    internal static class BallJointNetwork
    {
        private static bool s_registered;

        public static void Register()
        {
            if (s_registered) return;
            s_registered = true;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(BallJointMsg.Channel, OnReceive);
        }

        public static void Unregister()
        {
            if (!s_registered) return;
            s_registered = false;
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(BallJointMsg.Channel, OnReceive);
        }

        public static void SendToServer(BallJointMsg.Op op, long baseId, float value)
        {
            var msg = new BallJointMsg
            {
                Operation = op,
                BaseEntityId = baseId,
                Value = value,
                SenderSteamId = MyAPIGateway.Multiplayer.MyId
            };
            var bytes = MyAPIGateway.Utilities.SerializeToBinary(msg);
            MyAPIGateway.Multiplayer.SendMessageToServer(BallJointMsg.Channel, bytes);
        }

        private static void OnReceive(ushort handlerId, byte[] data, ulong senderSteamId, bool fromServer)
        {
            BallJointMsg msg;
            try { msg = MyAPIGateway.Utilities.SerializeFromBinary<BallJointMsg>(data); }
            catch (Exception ex)
            {
                VRage.Utils.MyLog.Default.WriteLine("[Balljoint] Bad message: " + ex);
                return;
            }
            if (!MyAPIGateway.Multiplayer.IsServer) return; // clients ignore

            // Authorize: sender must resolve to a known player identity AND
            // have terminal access to the block. Rejecting identity==0 prevents
            // messages from unauthenticated/unresolved senders being applied.
            var block = MyAPIGateway.Entities.GetEntityById(msg.BaseEntityId) as Sandbox.ModAPI.IMyTerminalBlock;
            if (block == null) return;
            var senderIdentity = MyAPIGateway.Players.TryGetIdentityId(senderSteamId);
            if (senderIdentity == 0 || !block.HasPlayerAccess(senderIdentity)) return;

            var logic = BallJointBaseLogic.Find(msg.BaseEntityId);
            if (logic == null) return;

            switch (msg.Operation)
            {
                case BallJointMsg.Op.SetCone:     logic.SetCone((float)Math.Min(89.0 * Math.PI / 180.0, Math.Max(0.0, msg.Value))); break;
                case BallJointMsg.Op.SetTwist:    logic.SetTwist((float)Math.Min(Math.PI, Math.Max(0.0, msg.Value))); break;
                case BallJointMsg.Op.SetFriction: logic.SetFriction(Math.Min(50000f, Math.Max(0f, msg.Value))); break;
                case BallJointMsg.Op.Attach:      logic.AttemptManualAttach(); break;
                case BallJointMsg.Op.Detach:      logic.Detach(); break;
            }
        }
    }
}
