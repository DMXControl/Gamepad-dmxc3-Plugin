using GamepadPlugin.InputControllers;
using Lumos.GUI.Input.v2;
using Lumos.GUI.Plugin;
using LumosLIB.Tools;
using LumosProtobuf.Input;
using org.dmxc.lumos.Kernel.Input.v2.Nodes;
using org.dmxc.lumos.Kernel.Input.v2.PluginNodes;
using org.dmxc.lumos.Kernel.PropertyType;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace GamepadPlugin
{
    /// <summary>
    /// The node type of the gamepads: one element per opened gamepad with its buttons, sticks and triggers.
    /// </summary>
    internal sealed class GamepadNodeType : IDisposable
    {
        public const string TYPE_ID = "Gamepad";
        public const string LEFT_STICK_PORT_ID = "LeftStick";
        public const string RIGHT_STICK_PORT_ID = "RightStick";
        public const string LEFT_STICK_ABSOLUTE_PORT_ID = "LeftStickAbsolute";
        public const string RIGHT_STICK_ABSOLUTE_PORT_ID = "RightStickAbsolute";
        public const string LEFT_TRIGGER_PORT_ID = "LeftTrigger";
        public const string RIGHT_TRIGGER_PORT_ID = "RightTrigger";

        private const string CATEGORY = "Gamepads";
        private const string INDEX_ELEMENT_ID_PREFIX = "Index-";
        private const double TRIGGER_MAX_RAW_VALUE = 32767;

        // A new node shows only the sticks, the triggers and these buttons, the user can show the other ones
        private static readonly string[] DEFAULT_VISIBLE_BUTTON_PORT_IDS = { "A", "B", "X", "Y" };

        private static readonly IReadOnlyList<(byte ButtonIndex, string PortID, string Name)> BUTTONS = new[]
        {
            (GamepadController.A_BUTTON_INDEX, "A", "Button A"),
            (GamepadController.B_BUTTON_INDEX, "B", "Button B"),
            (GamepadController.X_BUTTON_INDEX, "X", "Button X"),
            (GamepadController.Y_BUTTON_INDEX, "Y", "Button Y"),
            (GamepadController.BACK_BUTTON_INDEX, "Back", "Back"),
            (GamepadController.START_BUTTON_INDEX, "Start", "Start"),
            (GamepadController.LEFT_THUMB_INDEX, "LeftStickClick", "Left Stick Click"),
            (GamepadController.RIGHT_THUMB_INDEX, "RightStickClick", "Right Stick Click"),
            (GamepadController.LB_INDEX, "LB", "LB"),
            (GamepadController.RB_INDEX, "RB", "RB"),
            (GamepadController.UP_INDEX, "Up", "Up"),
            (GamepadController.DOWN_INDEX, "Down", "Down"),
            (GamepadController.LEFT_INDEX, "Left", "Left"),
            (GamepadController.RIGHT_INDEX, "Right", "Right"),
        };

        private readonly GuiPluginBase _plugin;
        private readonly GamepadManager _manager;
        private readonly object _sync = new object();
        private readonly Dictionary<GamepadController, string> _elementIDs = new Dictionary<GamepadController, string>();
        private volatile IPluginNodeType _type;
        private bool _isDisposed;

        public GamepadNodeType(GuiPluginBase plugin, GamepadManager manager)
        {
            _plugin = plugin ?? throw new ArgumentNullException(nameof(plugin));
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _manager.ControllerOpened += Manager_ControllerOpened;
            _manager.ControllerClosed += Manager_ControllerClosed;
        }

        public void Register()
        {
            lock (_sync)
            {
                if (_isDisposed || _type is not null)
                    return;

                _type = InputManager.getInstance().RegisterPluginNodeType(CreateBuilder());
                foreach (var controller in _manager.Controllers.Values)
                    AddController(controller);
            }
        }

        public void Unregister()
        {
            lock (_sync)
            {
                foreach (var controller in _elementIDs.Keys.ToList())
                    RemoveController(controller);

                _type?.Dispose();
                _type = null;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_isDisposed)
                    return;

                _isDisposed = true;
            }

            _manager.ControllerOpened -= Manager_ControllerOpened;
            _manager.ControllerClosed -= Manager_ControllerClosed;
            Unregister();
        }

        private NodeTypeBuilder CreateBuilder()
        {
            var builder = NodeTypeBuilder.Create(_plugin, TYPE_ID, "Gamepad")
                .WithCategory(CATEGORY)
                .WithDescription("The buttons, sticks and triggers of a gamepad. The absolute sticks move a position as long as the stick is pushed.");

            foreach (var button in BUTTONS)
                builder.AddOutput(button.PortID, button.Name, EWellKnownInputType.Bool);

            return builder
                .AddOutput(LEFT_STICK_PORT_ID, "Left Stick", EWellKnownInputType.Position)
                .AddOutput(RIGHT_STICK_PORT_ID, "Right Stick", EWellKnownInputType.Position)
                .AddOutput(LEFT_STICK_ABSOLUTE_PORT_ID, "Left Stick Absolute", EWellKnownInputType.Position)
                .AddOutput(RIGHT_STICK_ABSOLUTE_PORT_ID, "Right Stick Absolute", EWellKnownInputType.Position)
                .AddOutput(LEFT_TRIGGER_PORT_ID, "Left Trigger", EWellKnownInputType.Numeric, 0, 1)
                .AddOutput(RIGHT_TRIGGER_PORT_ID, "Right Trigger", EWellKnownInputType.Numeric, 0, 1)
                .WithHideablePorts(BUTTONS.Select(button => button.PortID).Except(DEFAULT_VISIBLE_BUTTON_PORT_IDS).ToArray());
        }

        private void Manager_ControllerOpened(object sender, GamepadController controller)
        {
            lock (_sync)
            {
                if (_type is not null)
                    AddController(controller);
            }
        }

        private void Manager_ControllerClosed(object sender, GamepadController controller)
        {
            lock (_sync)
            {
                RemoveController(controller);
            }
        }

        /// <summary>
        /// Gives the gamepad the serial number as element ID, so that it keeps its node after replugging.
        /// Gamepads without serial number or with the serial number of another gamepad get their index instead.
        /// </summary>
        private void AddController(GamepadController controller)
        {
            if (_elementIDs.ContainsKey(controller))
                return;

            var serial = controller.Serial;
            var elementID = string.IsNullOrWhiteSpace(serial) || _elementIDs.ContainsValue(serial)
                ? INDEX_ELEMENT_ID_PREFIX + controller.ControllerIndex
                : serial;
            _elementIDs.Add(controller, elementID);

            controller.ButtonEvent += Controller_ButtonEvent;
            controller.AxisEvent += Controller_AxisEvent;
            controller.TriggerEvent += Controller_TriggerEvent;
            controller.LeftThumbAbsoluteChanged += Controller_LeftThumbAbsoluteChanged;
            controller.RightThumbAbsoluteChanged += Controller_RightThumbAbsoluteChanged;

            UpdateElements();
            SendCurrentValues(controller, elementID);
        }

        private void RemoveController(GamepadController controller)
        {
            if (!_elementIDs.Remove(controller))
                return;

            controller.ButtonEvent -= Controller_ButtonEvent;
            controller.AxisEvent -= Controller_AxisEvent;
            controller.TriggerEvent -= Controller_TriggerEvent;
            controller.LeftThumbAbsoluteChanged -= Controller_LeftThumbAbsoluteChanged;
            controller.RightThumbAbsoluteChanged -= Controller_RightThumbAbsoluteChanged;

            UpdateElements();
        }

        private void UpdateElements()
        {
            var elements = _elementIDs
                .OrderBy(entry => entry.Key.ControllerIndex)
                .Select(entry => new NodeElement(entry.Value, $"{entry.Key.Name} ({entry.Key.ControllerIndex + 1})", CATEGORY))
                .ToList();
            _type?.SetElements(elements);
        }

        private void SendCurrentValues(GamepadController controller, string elementID)
        {
            var type = _type;
            if (type is null)
                return;

            foreach (var button in BUTTONS)
                type.SetOutputValue(elementID, button.PortID, controller.ButtonStates.TryGetValue(button.ButtonIndex, out var state) && state > 0);

            type.SetOutputValue(elementID, LEFT_STICK_PORT_ID, ToPosition(controller.LeftThumbStick));
            type.SetOutputValue(elementID, RIGHT_STICK_PORT_ID, ToPosition(controller.RightThumbStick));
            type.SetOutputValue(elementID, LEFT_STICK_ABSOLUTE_PORT_ID, ToPosition(controller.LeftThumbAbsolutePoint));
            type.SetOutputValue(elementID, RIGHT_STICK_ABSOLUTE_PORT_ID, ToPosition(controller.RightThumbAbsolutePoint));
            type.SetOutputValue(elementID, LEFT_TRIGGER_PORT_ID, ToTriggerValue(controller.LeftTriggerValue));
            type.SetOutputValue(elementID, RIGHT_TRIGGER_PORT_ID, ToTriggerValue(controller.RightTriggerValue));
        }

        private void Controller_ButtonEvent(object sender, ButtonEventArgs args)
        {
            var portID = BUTTONS.FirstOrDefault(button => button.ButtonIndex == args.ButtonId).PortID;
            if (portID is not null)
                SetOutputValue(sender, portID, args.State > 0);
        }

        private void Controller_AxisEvent(object sender, AxisEventArgs args)
        {
            var controller = (GamepadController)sender;
            switch (args.AxisId)
            {
                case GamepadController.LEFT_STICK_X_AXIS:
                case GamepadController.LEFT_STICK_Y_AXIS:
                    SetOutputValue(controller, LEFT_STICK_PORT_ID, ToPosition(controller.LeftThumbStick));
                    break;
                case GamepadController.RIGHT_STICK_X_AXIS:
                case GamepadController.RIGHT_STICK_Y_AXIS:
                    SetOutputValue(controller, RIGHT_STICK_PORT_ID, ToPosition(controller.RightThumbStick));
                    break;
            }
        }

        private void Controller_TriggerEvent(object sender, TriggerEventArgs args)
        {
            switch (args.TriggerId)
            {
                case GamepadController.LEFT_TRIGGER_AXIS:
                    SetOutputValue(sender, LEFT_TRIGGER_PORT_ID, ToTriggerValue(args.Value));
                    break;
                case GamepadController.RIGHT_TRIGGER_AXIS:
                    SetOutputValue(sender, RIGHT_TRIGGER_PORT_ID, ToTriggerValue(args.Value));
                    break;
            }
        }

        private void Controller_LeftThumbAbsoluteChanged(object sender, EventArgs args)
        {
            var controller = (GamepadController)sender;
            SetOutputValue(controller, LEFT_STICK_ABSOLUTE_PORT_ID, ToPosition(controller.LeftThumbAbsolutePoint));
        }

        private void Controller_RightThumbAbsoluteChanged(object sender, EventArgs args)
        {
            var controller = (GamepadController)sender;
            SetOutputValue(controller, RIGHT_STICK_ABSOLUTE_PORT_ID, ToPosition(controller.RightThumbAbsolutePoint));
        }

        private void SetOutputValue(object sender, string portID, object value)
        {
            string elementID;
            lock (_sync)
            {
                if (!_elementIDs.TryGetValue((GamepadController)sender, out elementID))
                    return;
            }

            _type?.SetOutputValue(elementID, portID, value);
        }

        private static Position ToPosition(Point point) => new Position(point.X, point.Y);

        private static double ToTriggerValue(short rawValue) => (rawValue / TRIGGER_MAX_RAW_VALUE).Limit(0, 1);
    }
}
