using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.ModAPI;
using VRage.ObjectBuilders;

namespace Balljoint
{
    // Component attached to every BallJointHeadLarge block. Owns its
    // BaseEntityId in mod storage and registers itself in a static
    // lookup so the base component can find it after a save/load.
    [MyEntityComponentDescriptor(typeof(MyObjectBuilder_TerminalBlock), false, "BallJointHeadLarge")]
    public class BallJointTopLogic : MyGameLogicComponent
    {
        private static readonly Dictionary<long, BallJointTopLogic> s_byEntityId = new Dictionary<long, BallJointTopLogic>();

        public long BaseEntityId;

        public static BallJointTopLogic Find(long topEntityId)
        {
            BallJointTopLogic t;
            return s_byEntityId.TryGetValue(topEntityId, out t) ? t : null;
        }

        public override void Init(MyObjectBuilder_EntityBase objectBuilder)
        {
            base.Init(objectBuilder);
            NeedsUpdate = MyEntityUpdateEnum.BEFORE_NEXT_FRAME;
        }

        public override void UpdateOnceBeforeFrame()
        {
            BaseEntityId = BallJointStorage.LoadTopBaseId(Entity);
            s_byEntityId[Entity.EntityId] = this;

            // Shrink the visual model. PositionComponent.Scale is rendering-
            // only — collision still uses the full grid-cell size, which is
            // fine for our purposes (the constraint pivots from the cell
            // center anyway).
            if (Entity?.PositionComp != null) Entity.PositionComp.Scale = 0.75f;
        }

        public override void Close()
        {
            s_byEntityId.Remove(Entity.EntityId);
            base.Close();
        }

        public void SetBaseId(long baseId)
        {
            BaseEntityId = baseId;
            if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
                BallJointStorage.SaveTopBaseId(Entity, baseId);
        }
    }
}
