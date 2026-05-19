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

        private void SpawnTopGrid()
        {
            // Position: 0.5m above the socket center along the block's local Up.
            var blockEntity = Entity as IMyCubeBlock;
            if (blockEntity == null) return;
            var baseWorld = blockEntity.WorldMatrix;
            var spawnPos = baseWorld.Translation + baseWorld.Up * 0.5;
            var spawnMatrix = MatrixD.CreateWorld(spawnPos, baseWorld.Forward, baseWorld.Up);

            var topBlockOB = new MyObjectBuilder_CubeBlock
            {
                SubtypeName = "BallJointHeadLarge",
                EntityId = 0L,
                Min = new SerializableVector3I(0, 0, 0),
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

            // Wait one frame for the top's logic component to register itself in
            // the static dictionary, then attach. Setting NeedsUpdate causes
            // UpdateBeforeSimulation to fire once next tick.
            State.TopEntityId = topBlock.EntityId;
            Persist();
            NeedsUpdate |= MyEntityUpdateEnum.EACH_FRAME;
        }

        public override void UpdateBeforeSimulation()
        {
            if (IsAttached)
            {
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
            }

            // Refresh custom info ~1Hz (cheap; only the terminal viewer redraws).
            var fb2 = Entity as Sandbox.ModAPI.IMyTerminalBlock;
            if (_infoTick++ >= 60) { _infoTick = 0; fb2?.RefreshCustomInfo(); fb2?.SetDetailedInfoDirty(); }
        }

        public void AttemptManualAttach()
        {
            if (IsAttached) return;
            // Fast path: try the remembered top.
            if (State.TopEntityId != 0L)
            {
                var top = BallJointTopLogic.Find(State.TopEntityId);
                if (top != null) { Attach(top); if (IsAttached) return; }
            }
            // Fallback: scan nearby for any matching/free top.
            TryReattachNearby();
        }

        public void TryReattachNearby()
        {
            if (IsAttached) return;
            var blockEntity = Entity as IMyCubeBlock;
            if (blockEntity == null) return;
            var world = blockEntity.WorldMatrix;
            var socket = world.Translation + world.Up * 0.5;
            var aabb = new BoundingBoxD(socket - new Vector3D(0.5), socket + new Vector3D(0.5));

            var candidates = MyAPIGateway.Entities.GetEntitiesInAABB(ref aabb);

            BallJointTopLogic best = null;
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
                    var top = fb.GameLogic?.GetAs<BallJointTopLogic>();
                    if (top == null) continue;
                    // Prefer the top whose remembered base id matches ours.
                    if (top.BaseEntityId == Entity.EntityId) { best = top; break; }
                    if (best == null) best = top;     // first free top is fallback
                }
                if (best != null && best.BaseEntityId == Entity.EntityId) break;
            }

            if (best != null) Attach(best);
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
