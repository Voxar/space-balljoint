// MDK01 is the analyzer rule that bans the Havok namespace from mod code.
// We deliberately use HkBallAndSocketConstraintData (it's the only
// mod-instantiable constraint that gives us 3-DOF rotation), so we
// suppress MDK01 for this file. See Task 2 spike findings in the spec.
#pragma warning disable MDK01

using System;
using System.Reflection;
using Havok;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRageMath;

namespace Balljoint
{
    // Creates and disposes the Havok ball-and-socket constraint between a
    // base block's grid and a top block's grid. Server only — never called
    // from a client. This is a pure 3-DOF point joint; cone and twist
    // limits are enforced in software in BallJointBaseLogic (Task 18),
    // NOT here.
    internal sealed class BallJointConstraint
    {
        public HkConstraint Hk;

        // Cached reflection handles for methods that are not on the public
        // mod-API base class (MyPhysicsComponentBase):
        //
        //   SetInBodySpaceInternal — Havok-native method, no public mod-API path.
        //     The SetInBodySpace extension (MyPhysicsExtensions) requires
        //     MyPhysicsBody args (Sandbox.Engine.Physics, Sandbox.Game.dll) which
        //     is unsafe to use directly from a mod. Resolved via reflection.
        //
        //   AddConstraint / RemoveConstraint — on MyPhysicsBody only, not on the
        //     public base class MyPhysicsComponentBase. Resolved via reflection.
        //
        // `dynamic` was the first choice but requires Microsoft.CSharp.dll which
        // is not present in the netframework48 mod project. Reflection is the
        // pragmatic fallback per the Task 9 spec.

        private static MethodInfo s_setInBodySpaceInternal;
        private static MethodInfo s_addConstraint;
        private static MethodInfo s_removeConstraint;

        private static void EnsureReflectionHandles(MyPhysicsComponentBase physicsInstance)
        {
            if (s_addConstraint != null) return;

            Type physType = physicsInstance.GetType(); // MyPhysicsBody at runtime

            // SetInBodySpaceInternal(ref Vector3 pivotA, ref Vector3 pivotB)
            // on HkBallAndSocketConstraintData in HavokWrapper.dll.
            s_setInBodySpaceInternal = typeof(HkBallAndSocketConstraintData)
                .GetMethod("SetInBodySpaceInternal",
                           BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                           null,
                           new[] { typeof(Vector3).MakeByRefType(), typeof(Vector3).MakeByRefType() },
                           null);

            // AddConstraint(HkConstraint) and RemoveConstraint(HkConstraint) on
            // the concrete physics body type (MyPhysicsBody).
            s_addConstraint = physType.GetMethod("AddConstraint",
                                                  BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                                                  null,
                                                  new[] { typeof(HkConstraint) },
                                                  null);

            s_removeConstraint = physType.GetMethod("RemoveConstraint",
                                                     BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                                                     null,
                                                     new[] { typeof(HkConstraint) },
                                                     null);
        }

        // baseBlock's grid is body A; topBlock's grid is body B.
        // Friction is also software-enforced in Task 18.
        public bool Create(IMyCubeBlock baseBlock, IMyCubeBlock topBlock)
        {
            MyPhysicsComponentBase physA = baseBlock.CubeGrid.Physics;
            MyPhysicsComponentBase physB = topBlock.CubeGrid.Physics;
            if (physA == null || physB == null) return false;

            HkRigidBody rbA = physA.RigidBody;
            HkRigidBody rbB = physB.RigidBody;
            if (rbA == null || rbB == null) return false;
            if (rbA == rbB) return false; // same body — Havok rejects this

            EnsureReflectionHandles(physA);
            if (s_setInBodySpaceInternal == null || s_addConstraint == null || s_removeConstraint == null)
                return false;

            // Pivot: the socket center in each body's local space.
            // Base socket: 0.5 grid-unit above base origin along base.Up.
            // Top mount:   0.5 grid-unit below top  origin along top.Up.
            var baseLocal = baseBlock.LocalMatrix;
            var topLocal  = topBlock.LocalMatrix;
            var pivotBaseLocal = baseLocal.Translation + baseLocal.Up * (baseBlock.CubeGrid.GridSize * 0.5f);
            var pivotTopLocal  = topLocal.Translation  + topLocal.Up  * (topBlock.CubeGrid.GridSize * -0.5f);

            var data = new HkBallAndSocketConstraintData();
            data.SetSolvingMethod(HkSolvingMethod.MethodStabilized);

            // SetInBodySpaceInternal via reflection (Havok-native, no public mod path).
            var pivA = (Vector3)pivotBaseLocal;
            var pivB = (Vector3)pivotTopLocal;
            object[] siParams = new object[] { pivA, pivB };
            s_setInBodySpaceInternal.Invoke(data, siParams);

            Hk = new HkConstraint(rbA, rbB, data);
            Hk.WantRuntime = true;

            // AddConstraint via reflection (on MyPhysicsBody, not base class).
            s_addConstraint.Invoke(physA, new object[] { Hk });

            if (!Hk.InWorld)
            {
                s_removeConstraint.Invoke(physA, new object[] { Hk });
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
            var phys = baseBlock?.CubeGrid?.Physics;
            if (phys != null && s_removeConstraint != null)
            {
                // RemoveConstraint via reflection (same pattern as in Create).
                s_removeConstraint.Invoke(phys, new object[] { Hk });
            }
            Hk.Dispose();
            Hk = null;
        }
    }
}

#pragma warning restore MDK01
