using System.Collections.Generic;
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
            RegisterControlsOnce();
            if (MyAPIGateway.Multiplayer != null) BallJointNetwork.Register();
        }

        protected override void UnloadData()
        {
            Instance = null;
            BallJointNetwork.Unregister();
        }

        public override void UpdateAfterSimulation()
        {
            // Reattach-when-touched poll lives here in Task 14.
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
            coneSlider.Getter = b => 45f;   // wired to real state in Task 12
            coneSlider.Setter = (b, v) => { /* wired in Task 12 */ };
            coneSlider.Writer = (b, sb) => sb.AppendFormat("{0:F0}°", 45);
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(coneSlider);
            s_controls.Add(coneSlider);

            var twistSlider = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSlider, IMyTerminalBlock>(ControlIdPrefix + "Twist");
            twistSlider.Title = MyStringId.GetOrCompute("Twist limit");
            twistSlider.Tooltip = MyStringId.GetOrCompute("Maximum rotation around the joint's own axis (degrees). 0 = locked twist.");
            twistSlider.SetLimits(0f, 180f);
            twistSlider.Visible = visibleOnOurBase;
            twistSlider.Getter = b => 45f;
            twistSlider.Setter = (b, v) => { };
            twistSlider.Writer = (b, sb) => sb.AppendFormat("{0:F0}°", 45);
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(twistSlider);
            s_controls.Add(twistSlider);

            var frictionSlider = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlSlider, IMyTerminalBlock>(ControlIdPrefix + "Friction");
            frictionSlider.Title = MyStringId.GetOrCompute("Friction");
            frictionSlider.Tooltip = MyStringId.GetOrCompute("Resistive torque applied to motion (N·m). Higher = stiffer joint.");
            frictionSlider.SetLimits(0f, 50000f);
            frictionSlider.Visible = visibleOnOurBase;
            frictionSlider.Getter = b => 1000f;
            frictionSlider.Setter = (b, v) => { };
            frictionSlider.Writer = (b, sb) => sb.AppendFormat("{0:F0} N·m", 1000);
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(frictionSlider);
            s_controls.Add(frictionSlider);

            var attachBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, IMyTerminalBlock>(ControlIdPrefix + "Attach");
            attachBtn.Title = MyStringId.GetOrCompute("Attach");
            attachBtn.Tooltip = MyStringId.GetOrCompute("Attach a free ball top part if one is within range and within cone limits.");
            attachBtn.Visible = visibleOnOurBase;
            attachBtn.Enabled = b => true;     // refined in Task 13
            attachBtn.Action = b => { };       // wired in Task 13
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(attachBtn);
            s_controls.Add(attachBtn);

            var detachBtn = MyAPIGateway.TerminalControls.CreateControl<IMyTerminalControlButton, IMyTerminalBlock>(ControlIdPrefix + "Detach");
            detachBtn.Title = MyStringId.GetOrCompute("Detach");
            detachBtn.Tooltip = MyStringId.GetOrCompute("Release the attached ball. It becomes a free-floating subgrid.");
            detachBtn.Visible = visibleOnOurBase;
            detachBtn.Enabled = b => true;     // refined in Task 13
            detachBtn.Action = b => { };       // wired in Task 13
            MyAPIGateway.TerminalControls.AddControl<IMyTerminalBlock>(detachBtn);
            s_controls.Add(detachBtn);
        }
    }
}
