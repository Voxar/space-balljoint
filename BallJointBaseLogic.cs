using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.ModAPI;
using VRage.ObjectBuilders;

namespace Balljoint
{
    [MyEntityComponentDescriptor(typeof(MyObjectBuilder_TerminalBlock), false, "BallJointLarge")]
    public class BallJointBaseLogic : MyGameLogicComponent
    {
        private static readonly Dictionary<long, BallJointBaseLogic> s_byEntityId = new Dictionary<long, BallJointBaseLogic>();

        // Live state — cached in memory and persisted to storage on change.
        public BallJointStorage.BaseState State;
        public bool IsAttached { get; private set; }
        public BallJointTopLogic Top { get; private set; }

        public static BallJointBaseLogic Find(long baseEntityId)
        {
            BallJointBaseLogic b;
            return s_byEntityId.TryGetValue(baseEntityId, out b) ? b : null;
        }

        public static IEnumerable<BallJointBaseLogic> All => s_byEntityId.Values;

        public override void Init(MyObjectBuilder_EntityBase objectBuilder)
        {
            base.Init(objectBuilder);
            NeedsUpdate = MyEntityUpdateEnum.BEFORE_NEXT_FRAME;
        }

        public override void UpdateOnceBeforeFrame()
        {
            State = BallJointStorage.LoadBase(Entity);
            s_byEntityId[Entity.EntityId] = this;

            // Task 8 puts the spawn-on-build / reconnect-on-load decision here.
        }

        public override void Close()
        {
            // Task 10 disposes the constraint here on server.
            s_byEntityId.Remove(Entity.EntityId);
            base.Close();
        }

        public void Persist()
        {
            if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
                BallJointStorage.SaveBase(Entity, State);
        }

        // Setters used by Task 12 (terminal sliders) and Task 11 (MP messages).
        public void SetCone(float coneRad)
        {
            State.ConeRad = coneRad;
            Persist();
            // Task 9/10 will push to live constraint here.
        }

        public void SetTwist(float twistRad)
        {
            State.TwistRad = twistRad;
            Persist();
        }

        public void SetFriction(float friction)
        {
            State.Friction = friction;
            Persist();
        }
    }
}
