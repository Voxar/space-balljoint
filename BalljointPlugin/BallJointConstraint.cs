using Havok;
using Sandbox.Engine.Physics;
using VRage.Game.ModAPI;
using VRageMath;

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
        public HkConstraint Hk;

        public bool Create(IMyCubeBlock baseBlock, IMyCubeBlock topBlock)
        {
            var bodyA = baseBlock.CubeGrid.Physics as MyPhysicsBody;
            var bodyB = topBlock.CubeGrid.Physics as MyPhysicsBody;
            if (bodyA == null || bodyB == null) return false;
            var rbA = bodyA.RigidBody;
            var rbB = bodyB.RigidBody;
            if (rbA == null || rbB == null) return false;
            if (rbA == rbB) return false; // same body — Havok rejects this

            // Pivot: the socket center in each body's local space.
            //   base socket: 0.5 grid-unit above base origin along base.Up.
            //   top mount:   0.5 grid-unit below top  origin along top.Up.
            var baseLocal = baseBlock.LocalMatrix;
            var topLocal  = topBlock.LocalMatrix;
            var pivotBaseLocal = baseLocal.Translation + baseLocal.Up * (baseBlock.CubeGrid.GridSize * 0.5f);
            var pivotTopLocal  = topLocal.Translation  + topLocal.Up  * (topBlock.CubeGrid.GridSize * -0.5f);

            var data = new HkBallAndSocketConstraintData();
            data.SetSolvingMethod(HkSolvingMethod.MethodStabilized);
            var pivA = (Vector3)pivotBaseLocal;
            var pivB = (Vector3)pivotTopLocal;
            data.SetInBodySpaceInternal(ref pivA, ref pivB);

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
            rbA.Activate();
            rbB.Activate();
            return true;
        }

        public void Dispose(IMyCubeBlock baseBlock)
        {
            if (Hk == null) return;
            var bodyA = baseBlock?.CubeGrid?.Physics as MyPhysicsBody;
            if (bodyA != null) bodyA.RemoveConstraint(Hk);
            Hk.Dispose();
            Hk = null;
        }
    }
}
