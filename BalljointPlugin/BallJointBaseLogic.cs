using System;
using System.Collections.Generic;
using Sandbox.Common.ObjectBuilders;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.ObjectBuilders;
using VRageMath;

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
        private BallJointConstraint _constraint;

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

            // Subscribe to terminal-info refresh on all peers, not just the server.
            var fb = Entity as Sandbox.ModAPI.IMyTerminalBlock;
            if (fb != null) fb.AppendingCustomInfo += AppendCustomInfo;

            // Server is sole authority for spawn + attachment.
            if (MyAPIGateway.Multiplayer != null && !MyAPIGateway.Multiplayer.IsServer) return;

            if (State.TopEntityId != 0L)
            {
                // Reconnect path — session.UpdateAfterSimulation does the lookup
                // (Task 16). Don't try to attach here; the top entity may not have
                // finished spawning yet.
                return;
            }

            // Fresh build — spawn a top subgrid above us.
            SpawnTopGrid();
        }

        public override void Close()
        {
            var fb = Entity as Sandbox.ModAPI.IMyTerminalBlock;
            if (fb != null) fb.AppendingCustomInfo -= AppendCustomInfo;
            _constraint?.Dispose(Entity as IMyCubeBlock);
            _constraint = null;
            s_byEntityId.Remove(Entity.EntityId);
            base.Close();
        }

        public void Persist()
        {
            if (MyAPIGateway.Multiplayer != null && !MyAPIGateway.Multiplayer.IsServer) return;
            if (Entity == null) return;
            try
            {
                BallJointStorage.SaveBase(Entity, State);
            }
            catch (System.Exception ex)
            {
                VRage.Utils.MyLog.Default.WriteLine("[Balljoint] Persist failed: " + ex);
            }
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

        // ---- Motor setters --------------------------------------------------
        // Three pairs (target velocity rad/s, max torque N·m) covering pitch
        // (around base.Right), yaw (around base.Forward), twist (around
        // base.Up). EnforceLimits reads these every tick; no extra wiring
        // needed.

        public void SetMotorPitchVel   (float v) { State.MotorPitchVel    = v; Persist(); }
        public void SetMotorYawVel     (float v) { State.MotorYawVel      = v; Persist(); }
        public void SetMotorTwistVel   (float v) { State.MotorTwistVel    = v; Persist(); }
        public void SetMotorPitchTorque(float t) { State.MotorPitchTorque = t; Persist(); }
        public void SetMotorYawTorque  (float t) { State.MotorYawTorque   = t; Persist(); }
        public void SetMotorTwistTorque(float t) { State.MotorTwistTorque = t; Persist(); }

        private void SpawnTopGrid()
        {
            // Position the head grid so the head BLOCK's connecting face
            // (its local +Y face, which is world-Down given
            var blockEntity = Entity as IMyCubeBlock;
            if (blockEntity == null) return;
            var baseWorld = blockEntity.WorldMatrix;

            // The grid origin → block-center offset depends on SE's
            // grid-axis convention, and getting it wrong by a sign on
            // any axis lands the head meters off in world. Instead of
            // computing that here, spawn the grid at the base block's
            // position with matching orientation, then in OnTopSpawned
            // measure where the head BLOCK actually ended up and shift
            // the grid by the delta to its desired position.
            var spawnMatrix = MatrixD.CreateWorld(baseWorld.Translation, baseWorld.Forward, baseWorld.Up);

            var topBlockOB = new MyObjectBuilder_CubeBlock
            {
                SubtypeName = "BallJointHeadLarge",
                EntityId = 0L,
                Min = new SerializableVector3I(0, 0, 0),
                // Default orientation. MotorRotor model has the bolt on its
                // local -Y (Bottom) face — facing world-Down toward the
                // stator socket — and the mountpoint on local +Y (Top).
                BlockOrientation = new SerializableBlockOrientation(Base6Directions.Direction.Forward, Base6Directions.Direction.Up),
                ColorMaskHSV = new SerializableVector3(0f, -1f, 0f),
                Owner = blockEntity.OwnerId,
                ShareMode = MyOwnershipShareModeEnum.None
            };

            var gridOB = new MyObjectBuilder_CubeGrid
            {
                GridSizeEnum = MyCubeSize.Large,
                IsStatic = false,
                PositionAndOrientation = new MyPositionAndOrientation(spawnMatrix),
                EntityId = 0L,
                DisplayName = "Ball Joint Head",
                DampenersEnabled = false,
                Editable = true,
                CreatePhysics = true,
                DestructibleBlocks = true,
                IsRespawnGrid = false
            };
            gridOB.CubeBlocks.Add(topBlockOB);

            MyAPIGateway.Entities.CreateFromObjectBuilderParallel(gridOB, false, OnTopSpawned);
        }

        private void OnTopSpawned(IMyEntity gridEntity)
        {
            if (gridEntity == null || gridEntity.MarkedForClose) return;
            var grid = gridEntity as IMyCubeGrid;
            if (grid == null) return;
            MyAPIGateway.Entities.AddEntity(grid, true);

            // Find our block on the new grid.
            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks, b => b.FatBlock != null && b.BlockDefinition.Id.SubtypeName == "BallJointHeadLarge");
            if (blocks.Count == 0) return;
            var topBlock = blocks[0].FatBlock as IMyCubeBlock;
            if (topBlock == null) return;

            // Reposition the head BLOCK to its desired world pose without
            // assuming anything about how SE maps the block's orientation
            // onto the grid's local axes. Query where SE actually put the
            // block, build the desired block matrix from the base's
            // orientation, compute the rigid transform that takes one to
            // the other, and apply it to the grid:
            //   newBlock = currentBlock · delta = desiredBlock
            //   → delta = currentBlock⁻¹ · desiredBlock
            //   newGrid  = currentGrid · delta
            // This is correct for any block-to-grid coordinate convention.
            var baseBlock = Entity as IMyCubeBlock;
            if (baseBlock != null)
            {
                var baseWorld = baseBlock.WorldMatrix;
                var gridSize = baseBlock.CubeGrid.GridSize;
                var totalInset = BallJointConstraint.BASE_PIVOT_INSET_M + BallJointConstraint.TOP_PIVOT_INSET_M;
                var desiredHeadCenter = baseWorld.Translation + baseWorld.Up * (gridSize - totalInset);

                // Head's local Up should align with base.Up (cone math reads
                // 0° at rest) and head's Forward with base.Forward (twist
                // math reads 0° at rest).
                var desiredBlockMatrix = MatrixD.CreateWorld(desiredHeadCenter, baseWorld.Forward, baseWorld.Up);

                var currentBlockMatrix = topBlock.WorldMatrix;
                MatrixD invCurrentBlock;
                MatrixD.Invert(ref currentBlockMatrix, out invCurrentBlock);
                var delta = invCurrentBlock * desiredBlockMatrix;
                var newGridMatrix = grid.WorldMatrix * delta;
                grid.PositionComp.SetWorldMatrix(ref newGridMatrix, source: null, forceUpdate: true);
            }

            // Wait one frame for the top's logic component to register itself
            // in the static dictionary, then attach. Setting NeedsUpdate
            // causes UpdateBeforeSimulation to fire once next tick.
            State.TopEntityId = topBlock.EntityId;
            // Don't Persist() inline — we're inside MyEntities.InitEntityData
            // .OnEntityInitialized() and adding a MyModStorageComponent during
            // that callback NPE's somewhere in MyEntity.Components.Add.
            // _needsPersist is consumed on the next UpdateBeforeSimulation.
            _needsPersist = true;
            NeedsUpdate |= MyEntityUpdateEnum.EACH_FRAME;
        }

        private bool _needsPersist;

        // Tuning constants — see Task 17 smoke tests.
        private const double LIMIT_SPRING_K        = 5.0e6; // N·m per radian of overshoot
        private const double LIMIT_DAMPING_K       = 5.0e5; // N·m per (rad/s) of angular velocity along the constrained axis
        private const double FRICTION_VELOCITY_REF = 0.5;   // rad/s — friction reaches MaxFrictionTorque at this angular speed
        private const double MAX_IMPULSE_NM        = 5.0e7; // hard cap to prevent solver explosion

        public override void UpdateBeforeSimulation()
        {
            // Deferred persist from OnTopSpawned (or anywhere else that
            // couldn't safely call Persist during a callback).
            if (_needsPersist) { _needsPersist = false; Persist(); }

            if (IsAttached)
            {
                EnforceLimits();
                // Stay subscribed for custom-info refresh and Task 18 limiter.
            }
            else
            {
                if (MyAPIGateway.Multiplayer != null && !MyAPIGateway.Multiplayer.IsServer) return;
                if (State.TopEntityId == 0L) { NeedsUpdate &= ~MyEntityUpdateEnum.EACH_FRAME; return; }
                var top = BallJointTopLogic.Find(State.TopEntityId);
                if (top == null) return;
                top.SetBaseId(Entity.EntityId);
                Attach(top);
                // Attach can fail (Havok rejection, missing physics, …). Don't
                // spin retrying every frame — back off to the 1Hz reattach poll.
                if (!IsAttached) { NeedsUpdate &= ~MyEntityUpdateEnum.EACH_FRAME; }
            }

            // Refresh custom info ~1Hz (cheap; only the terminal viewer redraws).
            var fb2 = Entity as Sandbox.ModAPI.IMyTerminalBlock;
            if (_infoTick++ >= 60) { _infoTick = 0; fb2?.RefreshCustomInfo(); fb2?.SetDetailedInfoDirty(); }
        }

        public void AttemptManualAttach()
        {
            // Attach button: proximity scan, matching vanilla
            // MyMechanicalConnectionBlockBase.FindMatchingTop. Look in a
            // small box around the socket for any free BallJointHeadLarge
            // block and constrain to it. No registry lookup — vanilla
            // doesn't remember the previously-detached top either.
            if (IsAttached) return;
            var blockEntity = Entity as IMyCubeBlock;
            if (blockEntity == null) return;
            var world = blockEntity.WorldMatrix;
            var socket = world.Translation + world.Up * 0.5;
            var aabb = new BoundingBoxD(socket - new Vector3D(0.5), socket + new Vector3D(0.5));

            var candidates = MyAPIGateway.Entities.GetEntitiesInAABB(ref aabb);
            // AABB intersection alone is a loose filter — restrict to heads
            // whose actual block position is within 0.75 m of the socket
            // so a ship's bounding box clipping the socket doesn't drag in
            // a head from elsewhere on that ship.
            const double MAX_HEAD_DISTANCE_SQ = 0.75 * 0.75;

            BallJointTopLogic found = null;
            foreach (var ent in candidates)
            {
                var grid = ent as IMyCubeGrid;
                if (grid == null) continue;
                var blocks = new System.Collections.Generic.List<IMySlimBlock>();
                grid.GetBlocks(blocks, b => b.FatBlock != null && b.BlockDefinition.Id.SubtypeName == "BallJointHeadLarge");
                foreach (var sb in blocks)
                {
                    var fb = sb.FatBlock as IMyCubeBlock;
                    if (fb == null) continue;
                    if (Vector3D.DistanceSquared(fb.WorldMatrix.Translation, socket) > MAX_HEAD_DISTANCE_SQ) continue;
                    var top = fb.GameLogic?.GetAs<BallJointTopLogic>();
                    if (top == null) continue;
                    found = top;
                    break;
                }
                if (found != null) break;
            }

            if (found != null) Attach(found);
        }

        internal void Attach(BallJointTopLogic top)
        {
            if (IsAttached) return;
            var baseBlock = Entity as IMyCubeBlock;
            var topBlock = top.Entity as IMyCubeBlock;
            if (baseBlock == null || topBlock == null) return;
            if (baseBlock.CubeGrid?.Physics == null || topBlock.CubeGrid?.Physics == null) return;
            if (baseBlock.CubeGrid == topBlock.CubeGrid) return; // would over-constrain same body

            var c = new BallJointConstraint();
            if (!c.Create(baseBlock, topBlock))
            {
                VRage.Utils.MyLog.Default.WriteLine("[Balljoint] Attach failed: Havok rejected constraint for entity " + Entity.EntityId);
                return;
            }
            _constraint = c;
            Top = top;
            IsAttached = true;
            State.TopEntityId = top.Entity.EntityId;
            Persist();
            top.SetBaseId(Entity.EntityId);
        }

        internal void Detach()
        {
            if (!IsAttached) { return; }
            _constraint?.Dispose(Entity as IMyCubeBlock);
            _constraint = null;
            Top = null;
            IsAttached = false;
            State.TopEntityId = 0L;
            Persist();
        }

        private int _infoTick;

        private void AppendCustomInfo(Sandbox.ModAPI.IMyTerminalBlock block, System.Text.StringBuilder sb)
        {
            sb.Append("Cone: ").Append((State.ConeRad * 180.0 / System.Math.PI).ToString("F0")).AppendLine("°");
            sb.Append("Twist: ").Append((State.TwistRad * 180.0 / System.Math.PI).ToString("F0")).AppendLine("°");
            sb.Append("Friction: ").Append(State.Friction.ToString("F0")).AppendLine(" N·m");
            sb.Append("Attached: ").AppendLine(IsAttached ? "yes" : "no");
            if (IsAttached && Top != null)
            {
                var swing = ComputeSwingDeg();
                var twist = ComputeTwistDeg();
                sb.Append("Swing: ").Append(swing.ToString("F1")).AppendLine("°");
                sb.Append("Twist: ").Append(twist.ToString("F1")).AppendLine("°");
            }
        }

        private void EnforceLimits()
        {
            if (MyAPIGateway.Multiplayer != null && !MyAPIGateway.Multiplayer.IsServer) return;

            var baseBlock = Entity as IMyCubeBlock;
            var topEntity = Top?.Entity as IMyCubeBlock;
            if (baseBlock == null || topEntity == null) return;
            var basePhys = baseBlock.CubeGrid?.Physics;
            var topPhys  = topEntity.CubeGrid?.Physics;
            if (basePhys == null || topPhys == null) return;

            var bw = baseBlock.WorldMatrix;
            var tw = topEntity.WorldMatrix;
            var dtStep = 1.0 / 60.0; // SE simulation step is fixed at 60 Hz

            // --- Cone (swing) limit ---
            // With BlockOrientation(Forward, Up) the head's local Up axis
            // points world-Up at rest, so it's already parallel to base.Up
            // and the swing reads 0 in the rest pose.
            var baseUp = (Vector3D)bw.Up;
            var headAxis = (Vector3D)tw.Up;
            var dot      = System.Math.Min(1.0, System.Math.Max(-1.0, Vector3D.Dot(baseUp, headAxis)));
            var swing    = System.Math.Acos(dot);                // [0, π]

            if (swing > State.ConeRad)
            {
                var excess = swing - State.ConeRad;
                // Swing axis: cross product brings headAxis back toward
                // baseUp. If they're antiparallel (dot ≈ -1) the cross is
                // degenerate — pick any perpendicular fallback axis.
                var axis = Vector3D.Cross(baseUp, headAxis);
                var axisLen = axis.Length();
                if (axisLen < 1e-6)
                    axis = Vector3D.Cross(baseUp, bw.Forward);     // fallback
                else
                    axis /= axisLen;

                var relAngVel = (Vector3D)topPhys.AngularVelocity - (Vector3D)basePhys.AngularVelocity;
                var angVelAlongAxis = Vector3D.Dot(relAngVel, axis);

                var torqueMag = -LIMIT_SPRING_K * excess - LIMIT_DAMPING_K * angVelAlongAxis;
                if (torqueMag >  MAX_IMPULSE_NM) torqueMag =  MAX_IMPULSE_NM;
                if (torqueMag < -MAX_IMPULSE_NM) torqueMag = -MAX_IMPULSE_NM;

                var dtTorque = (Vector3)(axis * (torqueMag * dtStep));
                topPhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                    null, null, dtTorque);
                basePhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                    null, null, -dtTorque);
            }

            // --- Twist limit ---
            // Twist axis is base.Up (the joint's pivot axis at rest). Compute the
            // current twist angle by projecting top.Forward into the plane
            // perpendicular to base.Up, and measuring its angle from base.Forward.
            var twistAxis = baseUp;
            var topFwdProj = (Vector3D)tw.Forward - Vector3D.Dot((Vector3D)tw.Forward, twistAxis) * twistAxis;
            var baseFwdProj = (Vector3D)bw.Forward - Vector3D.Dot((Vector3D)bw.Forward, twistAxis) * twistAxis;
            if (topFwdProj.LengthSquared() > 1e-12 && baseFwdProj.LengthSquared() > 1e-12)
            {
                topFwdProj.Normalize();
                baseFwdProj.Normalize();
                var twistDot = System.Math.Min(1.0, System.Math.Max(-1.0, Vector3D.Dot(baseFwdProj, topFwdProj)));
                var cross = Vector3D.Cross(baseFwdProj, topFwdProj);
                var sign = System.Math.Sign(Vector3D.Dot(cross, twistAxis));
                var twist = sign * System.Math.Acos(twistDot);     // (-π, π]

                if (System.Math.Abs(twist) > State.TwistRad)
                {
                    var excess = System.Math.Abs(twist) - State.TwistRad;
                    var direction = -System.Math.Sign(twist);
                    var relAngVel = (Vector3D)topPhys.AngularVelocity - (Vector3D)basePhys.AngularVelocity;
                    var angVelAlongTwist = Vector3D.Dot(relAngVel, twistAxis);

                    var torqueMag = direction * LIMIT_SPRING_K * excess - LIMIT_DAMPING_K * angVelAlongTwist;
                    if (torqueMag >  MAX_IMPULSE_NM) torqueMag =  MAX_IMPULSE_NM;
                    if (torqueMag < -MAX_IMPULSE_NM) torqueMag = -MAX_IMPULSE_NM;

                    var dtTorque = (Vector3)(twistAxis * (torqueMag * dtStep));
                    topPhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                        null, null, dtTorque);
                    basePhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                        null, null, -dtTorque);
                }
            }

            // --- Friction (passive damping along ALL relative-rotation axes) ---
            if (State.Friction > 1e-3)
            {
                var relAngVel = (Vector3D)topPhys.AngularVelocity - (Vector3D)basePhys.AngularVelocity;
                var speed = relAngVel.Length();
                if (speed > 1e-6)
                {
                    var mag = State.Friction * System.Math.Min(1.0, speed / FRICTION_VELOCITY_REF);
                    var dtTorque = (Vector3)(-(relAngVel / speed) * (mag * dtStep));
                    topPhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                        null, null, dtTorque);
                    basePhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                        null, null, -dtTorque);
                }
            }

            // --- Motors (per-axis velocity + torque cap) ---
            // P-controller on angular velocity along each base-rest axis.
            // Zero torque cap = motor off for that axis. The cone/twist
            // limit-enforcement above will still kick in if a motor drives
            // the head past its angular limit.
            const double MOTOR_GAIN = 5.0e5;     // N·m per (rad/s) of error — saturates the torque cap at ~10 RPM error.
            var motorRelAngVel = (Vector3D)topPhys.AngularVelocity - (Vector3D)basePhys.AngularVelocity;
            ApplyMotor(motorRelAngVel, (Vector3D)bw.Right,   State.MotorPitchVel, State.MotorPitchTorque, MOTOR_GAIN, dtStep, topPhys, basePhys);
            ApplyMotor(motorRelAngVel, (Vector3D)bw.Forward, State.MotorYawVel,   State.MotorYawTorque,   MOTOR_GAIN, dtStep, topPhys, basePhys);
            ApplyMotor(motorRelAngVel, baseUp,               State.MotorTwistVel, State.MotorTwistTorque, MOTOR_GAIN, dtStep, topPhys, basePhys);
        }

        // P-controller: torque = clamp(gain * (targetVel - currentVel), ±maxTorque).
        // Applied as equal-and-opposite angular impulses to top and base so
        // momentum is conserved.
        private static void ApplyMotor(
            Vector3D relAngVel, Vector3D axis,
            float targetVel, float maxTorque,
            double gain, double dtStep,
            VRage.Game.Components.MyPhysicsComponentBase topPhys,
            VRage.Game.Components.MyPhysicsComponentBase basePhys)
        {
            if (maxTorque <= 1e-3f) return;
            var currentAlongAxis = Vector3D.Dot(relAngVel, axis);
            var error = targetVel - currentAlongAxis;
            var torque = error * gain;
            if (torque >  maxTorque) torque =  maxTorque;
            if (torque < -maxTorque) torque = -maxTorque;
            var dtTorque = (Vector3)(axis * (torque * dtStep));
            topPhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                null, null, dtTorque);
            basePhys.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE,
                null, null, -dtTorque);
        }

        private double ComputeSwingDeg()
        {
            var baseBlock = Entity as IMyCubeBlock;
            var topEntity = Top?.Entity as IMyCubeBlock;
            if (baseBlock == null || topEntity == null) return 0;
            var dot = Vector3D.Dot(baseBlock.WorldMatrix.Up, topEntity.WorldMatrix.Up);
            dot = System.Math.Min(1.0, System.Math.Max(-1.0, dot));
            return System.Math.Acos(dot) * 180.0 / System.Math.PI;
        }

        private double ComputeTwistDeg()
        {
            var baseBlock = Entity as IMyCubeBlock;
            var topEntity = Top?.Entity as IMyCubeBlock;
            if (baseBlock == null || topEntity == null) return 0;
            var dot = Vector3D.Dot(baseBlock.WorldMatrix.Forward, topEntity.WorldMatrix.Forward);
            dot = System.Math.Min(1.0, System.Math.Max(-1.0, dot));
            return System.Math.Acos(dot) * 180.0 / System.Math.PI;
        }
    }
}
