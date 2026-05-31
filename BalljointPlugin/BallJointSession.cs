using System;
using System.Collections.Generic;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Interfaces.Terminal;
using VRage.Game.Components;
using VRage.Utils;

namespace Balljoint
{
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class BallJointSession : MySessionComponentBase
    {
        public const string ControlIdPrefix = "Balljoint.";
        private const string SubtypeBase = "BallJointLarge";

        private static bool s_controlsRegistered;
        private static readonly List<IMyTerminalControl> s_controls = new List<IMyTerminalControl>();

        public static BallJointSession Instance { get; private set; }

        public override void LoadData()
        {
            Instance = this;
            RegisterEntityComponentsFromPlugin();
            RegisterControlsOnce();
            if (MyAPIGateway.Multiplayer != null) BallJointNetwork.Register();
        }

        // [MyEntityComponentDescriptor] types are normally discovered by
        // MyScriptManager when it compiles mod scripts. Plugin-loaded
        // assemblies are NOT scanned. We mimic the registration manually so
        // SE's entity-init path can find BallJointBaseLogic and
        // BallJointTopLogic for our SBC blocks.
        private static void RegisterEntityComponentsFromPlugin()
        {
            var scriptManager = MyScriptManager.Static;
            if (scriptManager == null)
            {
                MyLog.Default.WriteLine("[Balljoint] MyScriptManager unavailable; entity components will not register.");
                return;
            }
            var asm = typeof(BallJointSession).Assembly;
            foreach (var type in asm.GetTypes())
            {
                var attrs = type.GetCustomAttributes(typeof(MyEntityComponentDescriptor), false);
                if (attrs == null || attrs.Length == 0) continue;
                var desc = (MyEntityComponentDescriptor)attrs[0];
                if (desc.EntityBuilderSubTypeNames == null) continue;
                foreach (var sub in desc.EntityBuilderSubTypeNames)
                {
                    var key = new Tuple<Type, string>(desc.EntityBuilderType, sub);
                    HashSet<Type> set;
                    if (!scriptManager.SubEntityScripts.TryGetValue(key, out set))
                    {
                        set = new HashSet<Type>();
                        scriptManager.SubEntityScripts.Add(key, set);
                    }
                    set.Add(type);
                }
            }
            MyLog.Default.WriteLine("[Balljoint] Registered entity components from plugin assembly.");
        }

        protected override void UnloadData()
        {
            Instance = null;
            BallJointNetwork.Unregister();
        }

        private bool _didReconnectPass;

        public override void UpdateAfterSimulation()
        {
            if (MyAPIGateway.Multiplayer != null && !MyAPIGateway.Multiplayer.IsServer) return;

            if (!_didReconnectPass)
            {
                _didReconnectPass = true;
                foreach (var b in BallJointBaseLogic.All)
                {
                    if (b.State.TopEntityId == 0L) continue;
                    if (b.IsAttached) continue;
                    var top = BallJointTopLogic.Find(b.State.TopEntityId);
                    if (top != null) b.Attach(top);
                }
            }

            // No proximity reattach poll: matches vanilla rotor/hinge UX —
            // once you Detach you Detach. Re-engaging requires either
            // pressing the Attach button (which uses the registry lookup
            // for the remembered TopEntityId) or building a fresh base.
        }

        private static void RegisterControlsOnce()
        {
            if (s_controlsRegistered) return;
            s_controlsRegistered = true;

            // Visibility predicate — applied to every control. Returns true
            // only for our base block, so vanilla terminal blocks are
            // unaffected.
            System.Func<IMyTerminalBlock, bool> visibleOnOurBase = b =>
                b != null && b.BlockDefinition.SubtypeName == SubtypeBase;

            var coneSlider = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSlider, IMyTerminalBlock>(ControlIdPrefix + "Cone");
            coneSlider.Title = MyStringId.GetOrCompute("Cone half-angle");
            coneSlider.Tooltip = MyStringId.GetOrCompute("Maximum swing angle from rest, in degrees. 0 = fully locked off-axis, 89 = nearly hemispherical.");
            coneSlider.SetLimits(0f, 89f);
            coneSlider.Visible = visibleOnOurBase;
            // --- Cone slider ---
            coneSlider.Getter = b =>
            {
                var lg = BallJointBaseLogic.Find(b.EntityId);
                if (lg == null) return 45f;
                return (float)(lg.State.ConeRad * 180.0 / System.Math.PI);
            };
            coneSlider.Setter = (b, deg) =>
            {
                var rad = (float)(deg * System.Math.PI / 180.0);
                if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
                {
                    BallJointBaseLogic.Find(b.EntityId)?.SetCone(rad);
                }
                else
                {
                    BallJointNetwork.SendToServer(BallJointMsg.Op.SetCone, b.EntityId, rad);
                }
            };
            coneSlider.Writer = (b, sb) =>
            {
                var lg = BallJointBaseLogic.Find(b.EntityId);
                sb.AppendFormat("{0:F0}°", lg == null ? 45.0 : lg.State.ConeRad * 180.0 / System.Math.PI);
            };
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(coneSlider);
            s_controls.Add(coneSlider);

            var twistSlider = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSlider, IMyTerminalBlock>(ControlIdPrefix + "Twist");
            twistSlider.Title = MyStringId.GetOrCompute("Twist limit");
            twistSlider.Tooltip = MyStringId.GetOrCompute("Maximum rotation around the joint's own axis (degrees). 0 = locked twist.");
            twistSlider.SetLimits(0f, 180f);
            twistSlider.Visible = visibleOnOurBase;
            // --- Twist slider ---
            twistSlider.Getter = b =>
            {
                var lg = BallJointBaseLogic.Find(b.EntityId);
                if (lg == null) return 45f;
                return (float)(lg.State.TwistRad * 180.0 / System.Math.PI);
            };
            twistSlider.Setter = (b, deg) =>
            {
                var rad = (float)(deg * System.Math.PI / 180.0);
                if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
                    BallJointBaseLogic.Find(b.EntityId)?.SetTwist(rad);
                else
                    BallJointNetwork.SendToServer(BallJointMsg.Op.SetTwist, b.EntityId, rad);
            };
            twistSlider.Writer = (b, sb) =>
            {
                var lg = BallJointBaseLogic.Find(b.EntityId);
                sb.AppendFormat("{0:F0}°", lg == null ? 45.0 : lg.State.TwistRad * 180.0 / System.Math.PI);
            };
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(twistSlider);
            s_controls.Add(twistSlider);

            var frictionSlider = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSlider, IMyTerminalBlock>(ControlIdPrefix + "Friction");
            frictionSlider.Title = MyStringId.GetOrCompute("Friction");
            frictionSlider.Tooltip = MyStringId.GetOrCompute("Resistive torque applied to motion (N·m). Higher = stiffer joint.");
            frictionSlider.SetLimits(0f, 50000f);
            frictionSlider.Visible = visibleOnOurBase;
            // --- Friction slider ---
            frictionSlider.Getter = b =>
            {
                var lg = BallJointBaseLogic.Find(b.EntityId);
                return lg == null ? 2000f : lg.State.Friction;
            };
            frictionSlider.Setter = (b, v) =>
            {
                if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
                    BallJointBaseLogic.Find(b.EntityId)?.SetFriction(v);
                else
                    BallJointNetwork.SendToServer(BallJointMsg.Op.SetFriction, b.EntityId, v);
            };
            frictionSlider.Writer = (b, sb) =>
            {
                var lg = BallJointBaseLogic.Find(b.EntityId);
                sb.AppendFormat("{0:F0} N·m", lg == null ? 2000f : lg.State.Friction);
            };
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(frictionSlider);
            s_controls.Add(frictionSlider);

            var attachBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, IMyTerminalBlock>(ControlIdPrefix + "Attach");
            attachBtn.Title = MyStringId.GetOrCompute("Attach");
            attachBtn.Tooltip = MyStringId.GetOrCompute("Attach a free ball top part if one is within range and within cone limits.");
            attachBtn.Visible = visibleOnOurBase;
            // --- Attach button ---
            attachBtn.Enabled = b =>
            {
                var lg = BallJointBaseLogic.Find(b.EntityId);
                return lg != null && !lg.IsAttached;
            };
            attachBtn.Action = b =>
            {
                if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
                    BallJointBaseLogic.Find(b.EntityId)?.AttemptManualAttach();
                else
                    BallJointNetwork.SendToServer(BallJointMsg.Op.Attach, b.EntityId, 0f);
            };
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(attachBtn);
            s_controls.Add(attachBtn);

            var detachBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, IMyTerminalBlock>(ControlIdPrefix + "Detach");
            detachBtn.Title = MyStringId.GetOrCompute("Detach");
            detachBtn.Tooltip = MyStringId.GetOrCompute("Release the attached ball. It becomes a free-floating subgrid.");
            detachBtn.Visible = visibleOnOurBase;
            // --- Detach button ---
            detachBtn.Enabled = b =>
            {
                var lg = BallJointBaseLogic.Find(b.EntityId);
                return lg != null && lg.IsAttached;
            };
            detachBtn.Action = b =>
            {
                if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
                    BallJointBaseLogic.Find(b.EntityId)?.Detach();
                else
                    BallJointNetwork.SendToServer(BallJointMsg.Op.Detach, b.EntityId, 0f);
            };
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(detachBtn);
            s_controls.Add(detachBtn);

            // --- Motor axes ---
            // Three (velocity, torque) pairs in the base block's rest
            // frame. Velocity is a target angular speed; torque caps the
            // impulse the motor applies per tick. Zero torque = motor off
            // for that axis (so v1 ships with motor effectively disabled
            // until the player dials a torque budget).
            var separator = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSeparator, IMyTerminalBlock>(ControlIdPrefix + "MotorSep");
            separator.Visible = visibleOnOurBase;
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(separator);
            s_controls.Add(separator);

            MakeMotorSlider(ControlIdPrefix + "MotorPitchVel",
                "Motor pitch velocity",
                "Target angular velocity around the base's Right axis (rad/s). Tilts the head forward/backward.",
                -BallJointMsg.MAX_MOTOR_VEL_RAD_S, BallJointMsg.MAX_MOTOR_VEL_RAD_S, "{0:F2} rad/s",
                lg => lg.State.MotorPitchVel, BallJointMsg.Op.SetMotorPitchVel, (lg, v) => lg.SetMotorPitchVel(v),
                visibleOnOurBase);

            MakeMotorSlider(ControlIdPrefix + "MotorPitchTorque",
                "Motor pitch torque",
                "Maximum torque the pitch motor will apply (N·m). 0 disables the pitch motor.",
                0f, BallJointMsg.MAX_MOTOR_TORQUE_NM, "{0:F0} N·m",
                lg => lg.State.MotorPitchTorque, BallJointMsg.Op.SetMotorPitchTrq, (lg, v) => lg.SetMotorPitchTorque(v),
                visibleOnOurBase);

            MakeMotorSlider(ControlIdPrefix + "MotorYawVel",
                "Motor yaw velocity",
                "Target angular velocity around the base's Forward axis (rad/s). Tilts the head left/right.",
                -BallJointMsg.MAX_MOTOR_VEL_RAD_S, BallJointMsg.MAX_MOTOR_VEL_RAD_S, "{0:F2} rad/s",
                lg => lg.State.MotorYawVel, BallJointMsg.Op.SetMotorYawVel, (lg, v) => lg.SetMotorYawVel(v),
                visibleOnOurBase);

            MakeMotorSlider(ControlIdPrefix + "MotorYawTorque",
                "Motor yaw torque",
                "Maximum torque the yaw motor will apply (N·m). 0 disables the yaw motor.",
                0f, BallJointMsg.MAX_MOTOR_TORQUE_NM, "{0:F0} N·m",
                lg => lg.State.MotorYawTorque, BallJointMsg.Op.SetMotorYawTrq, (lg, v) => lg.SetMotorYawTorque(v),
                visibleOnOurBase);

            MakeMotorSlider(ControlIdPrefix + "MotorTwistVel",
                "Motor twist velocity",
                "Target angular velocity around the base's Up axis (rad/s). Spins the head around the joint axis.",
                -BallJointMsg.MAX_MOTOR_VEL_RAD_S, BallJointMsg.MAX_MOTOR_VEL_RAD_S, "{0:F2} rad/s",
                lg => lg.State.MotorTwistVel, BallJointMsg.Op.SetMotorTwistVel, (lg, v) => lg.SetMotorTwistVel(v),
                visibleOnOurBase);

            MakeMotorSlider(ControlIdPrefix + "MotorTwistTorque",
                "Motor twist torque",
                "Maximum torque the twist motor will apply (N·m). 0 disables the twist motor.",
                0f, BallJointMsg.MAX_MOTOR_TORQUE_NM, "{0:F0} N·m",
                lg => lg.State.MotorTwistTorque, BallJointMsg.Op.SetMotorTwistTrq, (lg, v) => lg.SetMotorTwistTorque(v),
                visibleOnOurBase);
        }

        // Shared factory for the six motor sliders. Reduces boilerplate;
        // each slider is otherwise just a different getter/setter pair.
        // The returned slider is registered with TerminalControls + tracked
        // in s_controls. PB scripts can address each one by its ControlId
        // via block.SetValueFloat(id, value) / block.GetValueFloat(id).
        private static IMyTerminalControlSlider MakeMotorSlider(
            string id, string title, string tooltip,
            float min, float max, string format,
            System.Func<BallJointBaseLogic, float> getter,
            BallJointMsg.Op op,
            System.Action<BallJointBaseLogic, float> setter,
            System.Func<IMyTerminalBlock, bool> visibility)
        {
            var s = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSlider, IMyTerminalBlock>(id);
            s.Title = MyStringId.GetOrCompute(title);
            s.Tooltip = MyStringId.GetOrCompute(tooltip);
            s.SetLimits(min, max);
            s.Visible = visibility;
            s.Getter = b =>
            {
                var lg = BallJointBaseLogic.Find(b.EntityId);
                return lg == null ? 0f : getter(lg);
            };
            s.Setter = (b, v) =>
            {
                if (MyAPIGateway.Multiplayer == null || MyAPIGateway.Multiplayer.IsServer)
                {
                    var lg = BallJointBaseLogic.Find(b.EntityId);
                    if (lg != null) setter(lg, v);
                }
                else
                {
                    BallJointNetwork.SendToServer(op, b.EntityId, v);
                }
            };
            s.Writer = (b, sb) =>
            {
                var lg = BallJointBaseLogic.Find(b.EntityId);
                sb.AppendFormat(format, lg == null ? 0f : getter(lg));
            };
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(s);
            s_controls.Add(s);
            return s;
        }
    }
}
