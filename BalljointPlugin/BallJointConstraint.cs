using Havok;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using VRage.Game.ModAPI;
using VRageMath;
using GridLinkTypeEnum = VRage.Game.ModAPI.GridLinkTypeEnum;

namespace Balljoint
{
    // Creates and disposes a Havok ball-and-socket constraint between a
    // base block's grid and a top block's grid. Pure 3-DOF point joint;
    // cone and twist limits are enforced in software in
    // BallJointBaseLogic.EnforceLimits, NOT here.
    //
    // The whole mod lives in a Pulsar-loaded plugin assembly, outside the
    // mod-script compiler. That gives us direct access to the Havok types
    // and to MyPhysicsBody's internal AddConstraint method — no reflection.
    internal sealed class BallJointConstraint
    {
        // Per-side pivot insets. Each value is meters that the constraint
        // pivot moves toward the block's center from its connecting face.
        // The two sides are independent — total reduction in distance
        // between the bodies after attach is BASE + TOP. Both default to
        // 1 m so the head's disc visually nests onto the stator socket
        // rim instead of perching a full block above it.
        public const float BASE_PIVOT_INSET_M = 1.0f;
        public const float TOP_PIVOT_INSET_M  = 1.0f;

        public HkConstraint Hk;

        // Track the group links we created so Dispose can break them.
        // linkId is the base block's entity id, mirroring vanilla's
        // MyMechanicalConnectionBlockBase convention.
        private long _linkId;
        private MyCubeGrid _linkedBaseGrid;
        private MyCubeGrid _linkedTopGrid;

        public bool Create(IMyCubeBlock baseBlock, IMyCubeBlock topBlock)
        {
            var bodyA = baseBlock.CubeGrid.Physics as MyPhysicsBody;
            var bodyB = topBlock.CubeGrid.Physics as MyPhysicsBody;
            if (bodyA == null || bodyB == null) return false;
            var rbA = bodyA.RigidBody;
            var rbB = bodyB.RigidBody;
            if (rbA == null || rbB == null) return false;
            if (rbA == rbB) return false; // same body — Havok rejects this

            // Pivot in each body's local frame — the shared ball-center.
            //   base: +Y offset (stator socket on the block's Top face),
            //         pulled BASE_PIVOT_INSET_M toward the base's center.
            //   top:  -Y offset (bolt on the head's Bottom face since
            //         BlockOrientation is (Forward, Up)),
            //         pulled TOP_PIVOT_INSET_M toward the head's center.
            //
            // BallJointBaseLogic.SpawnTopGrid reads both constants so the
            // head spawns at the position where pivots already coincide
            // — no on-attach yank.
            var baseLocal = baseBlock.LocalMatrix;
            var topLocal  = topBlock.LocalMatrix;
            var basePivotOffset = baseBlock.CubeGrid.GridSize * 0.5f - BASE_PIVOT_INSET_M;
            var topPivotOffset  = topBlock.CubeGrid.GridSize  * 0.5f - TOP_PIVOT_INSET_M;
            var pivotBaseLocal = baseLocal.Translation + baseLocal.Up * basePivotOffset;
            var pivotTopLocal  = topLocal.Translation  - topLocal.Up  * topPivotOffset;

            var data = new HkBallAndSocketConstraintData();
            data.SetSolvingMethod(HkSolvingMethod.MethodStabilized);
            var pivA = (Vector3)pivotBaseLocal;
            var pivB = (Vector3)pivotTopLocal;
            data.SetInBodySpaceInternal(ref pivA, ref pivB);

            // Match the head's linear+angular velocity to the base before
            // the constraint engages. Without this, between spawn and
            // attach (~2 ticks) gravity gives the head a small downward
            // velocity, then Havok's first constraint solve has to absorb
            // that mismatch with a sharp impulse — the "fliggle on spawn".
            rbB.LinearVelocity  = rbA.LinearVelocity;
            rbB.AngularVelocity = rbA.AngularVelocity;

            Hk = new HkConstraint(rbA, rbB, data);
            Hk.WantRuntime = true;
            bodyA.AddConstraint(Hk);
            if (!Hk.InWorld)
            {
                bodyA.RemoveConstraint(Hk);
                Hk.Dispose();
                Hk = null;
                return false;
            }
            Hk.Enabled = true;

            // Register the grid pair in SE's group registries the way vanilla
            // mechanical connections do (MyMechanicalConnectionBlockBase.cs
            // :964-968). The Physical link is the one that gates the
            // grid-vs-grid collision check at MyGridPhysics.cs:615; the
            // others keep the pair coherent for terminal grouping and the
            // mass/damage hierarchy.
            var baseGrid = baseBlock.CubeGrid as MyCubeGrid;
            var topGrid  = topBlock.CubeGrid as MyCubeGrid;
            if (baseGrid != null && topGrid != null && MyCubeGridGroups.Static != null)
            {
                _linkId = baseBlock.EntityId;
                _linkedBaseGrid = baseGrid;
                _linkedTopGrid  = topGrid;
                MyCubeGridGroups.Static.CreateLink(GridLinkTypeEnum.Physical,   _linkId, baseGrid, topGrid);
                MyCubeGridGroups.Static.CreateLink(GridLinkTypeEnum.Logical,    _linkId, baseGrid, topGrid);
                MyCubeGridGroups.Static.CreateLink(GridLinkTypeEnum.Mechanical, _linkId, baseGrid, topGrid);
                // Electrical link merges the resource distributors — power
                // (and any other resource type the distributor manages,
                // e.g. oxygen/hydrogen if generated by attached blocks)
                // flows between the two grids. Matches what
                // MyMechanicalConnectionBlockBase.cs:967 does.
                MyCubeGridGroups.Static.CreateLink(GridLinkTypeEnum.Electrical, _linkId, baseGrid, topGrid);
                if (MyGridPhysicalHierarchy.Static != null)
                    MyGridPhysicalHierarchy.Static.CreateLink(_linkId, baseGrid, topGrid);
            }

            rbA.Activate();
            rbB.Activate();
            return true;
        }

        public void Dispose(IMyCubeBlock baseBlock)
        {
            if (Hk == null) return;
            var bodyA = baseBlock?.CubeGrid?.Physics as MyPhysicsBody;

            // Break all the group links we created.
            if (_linkedBaseGrid != null && _linkedTopGrid != null && MyCubeGridGroups.Static != null)
            {
                MyCubeGridGroups.Static.BreakLink(GridLinkTypeEnum.Physical,   _linkId, _linkedBaseGrid, _linkedTopGrid);
                MyCubeGridGroups.Static.BreakLink(GridLinkTypeEnum.Logical,    _linkId, _linkedBaseGrid, _linkedTopGrid);
                MyCubeGridGroups.Static.BreakLink(GridLinkTypeEnum.Mechanical, _linkId, _linkedBaseGrid, _linkedTopGrid);
                MyCubeGridGroups.Static.BreakLink(GridLinkTypeEnum.Electrical, _linkId, _linkedBaseGrid, _linkedTopGrid);
                if (MyGridPhysicalHierarchy.Static != null)
                    MyGridPhysicalHierarchy.Static.BreakLink(_linkId, _linkedBaseGrid, _linkedTopGrid);
                _linkedBaseGrid = null;
                _linkedTopGrid  = null;
            }

            if (bodyA != null) bodyA.RemoveConstraint(Hk);
            Hk.Dispose();
            Hk = null;
        }
    }
}
