using GamepadPlugin.InputControllers;
using LumosLIB.Kernel.Log;
using SDL2;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace GamepadPlugin
{
    class GamepadManager
    {
        internal static readonly GamepadManager Instance = new GamepadManager();

        private readonly ConcurrentDictionary<int, GamepadController> controllers = new();

        public IReadOnlyDictionary<int, GamepadController> Controllers => controllers;

        /// <summary>
        /// Raised after a gamepad was opened and added to <see cref="Controllers"/>, which has the instance IDs as keys.
        /// </summary>
        public event EventHandler<GamepadController> ControllerOpened;

        /// <summary>
        /// Raised after a gamepad was removed from <see cref="Controllers"/> and closed.
        /// </summary>
        public event EventHandler<GamepadController> ControllerClosed;

        private static readonly ILumosLog Log = LumosLogger.getInstance(nameof(GamepadManager));

        // The absolute sticks move by a fixed step per poll, so their speed depends on this interval
        private const int POLL_INTERVAL_MS = 50;

        // SDL is initialized and polled on this thread, so the gamepads are opened, closed and reported here as well
        private readonly Dispatcher _dispatcher;
        private DispatcherTimer _eventTimer;


        public GamepadManager()
        {
            // The plugin creates the manager on the GUI thread (see GamepadPlugin.initializePlugin)
            _dispatcher = Dispatcher.CurrentDispatcher;

            // The gamepads are used while the GUI or no window of SDL has the focus
            SDL.SDL_SetHint(SDL.SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1");

            // SDL initialisieren
            if (SDL.SDL_Init(SDL.SDL_INIT_VIDEO | SDL.SDL_INIT_GAMECONTROLLER) < 0)
            {
                Log.Error("Unable to initialize SDL: " + SDL.SDL_GetError());
                // Console.WriteLine("SDL konnte nicht initialisiert werden: " + SDL.SDL_GetError());
                return;
            }

        }

        /// <summary>
        /// Opens the connected gamepads and follows the gamepads, which are plugged in or out, until <see cref="Stop"/>.
        /// </summary>
        public void Start()
        {
            if (!_dispatcher.CheckAccess())
            {
                _dispatcher.Invoke(Start);
                return;
            }

            OpenAllControllers();
            if (_eventTimer is not null)
                return;

            _eventTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromMilliseconds(POLL_INTERVAL_MS) };
            _eventTimer.Tick += EventTimer_Tick;
            _eventTimer.Start();
        }

        /// <summary>
        /// Stops polling the events and closes all gamepads
        /// </summary>
        public void Stop()
        {
            if (!_dispatcher.CheckAccess())
            {
                _dispatcher.Invoke(Stop);
                return;
            }

            if (_eventTimer is not null)
            {
                _eventTimer.Stop();
                _eventTimer.Tick -= EventTimer_Tick;
                _eventTimer = null;
            }

            foreach (var instanceID in controllers.Keys.ToList())
                CloseController(instanceID);
        }

        /// <summary>
        /// Opens the connected gamepads, which are not open yet. SDL also counts other joysticks (e.g. 3D mice), which are skipped.
        /// </summary>
        /// <returns>All open gamepads</returns>
        public IEnumerable<GamepadController> OpenAllControllers()
        {
            if (!_dispatcher.CheckAccess())
                return _dispatcher.Invoke(OpenAllControllers);

            int numJoysticks = SDL.SDL_NumJoysticks();
            for (int deviceIndex = 0; deviceIndex < numJoysticks; deviceIndex++)
                TryOpenController(deviceIndex);

            return controllers.Values.OrderBy(controller => controller.ControllerIndex).ToList();
        }

        private void EventTimer_Tick(object sender, EventArgs args)
        {
            while (SDL.SDL_PollEvent(out var ev) != 0)
            {
                switch (ev.type)
                {
                    case SDL.SDL_EventType.SDL_CONTROLLERDEVICEADDED:
                        // A device event carries the device index
                        TryOpenController(ev.cdevice.which);
                        break;
                    case SDL.SDL_EventType.SDL_CONTROLLERDEVICEREMOVED:
                        // A device event carries the instance ID
                        CloseController(ev.cdevice.which);
                        break;
                    case SDL.SDL_EventType.SDL_CONTROLLERAXISMOTION:
                        FindController(ev.caxis.which)?.HandleEvent(ev);
                        break;
                    case SDL.SDL_EventType.SDL_CONTROLLERBUTTONDOWN:
                    case SDL.SDL_EventType.SDL_CONTROLLERBUTTONUP:
                        FindController(ev.cbutton.which)?.HandleEvent(ev);
                        break;
                }
            }

            foreach (var controller in controllers.Values)
                controller.Poll();
        }

        private GamepadController FindController(int instanceID) => controllers.TryGetValue(instanceID, out var controller) ? controller : null;

        private void TryOpenController(int deviceIndex)
        {
            if (SDL.SDL_IsGameController(deviceIndex) != SDL.SDL_bool.SDL_TRUE)
            {
                Log.Debug("Skipped joystick {0} ({1}), it is no gamepad", deviceIndex, SDL.SDL_JoystickNameForIndex(deviceIndex));
                return;
            }

            // SDL also reports the gamepads, which were connected at the start, as added
            if (controllers.ContainsKey(SDL.SDL_JoystickGetDeviceInstanceID(deviceIndex)))
                return;

            GamepadController controller;
            try
            {
                controller = GamepadController.GetController(deviceIndex);
            }
            catch (Exception exception)
            {
                Log.Warn("Unable to open gamepad {0}", exception, deviceIndex);
                return;
            }

            if (!controllers.TryAdd(controller.InstanceID, controller))
            {
                controller.Close();
                return;
            }

            Log.Info("Opened gamepad {0} ({1})", deviceIndex, controller.Name);
            ControllerOpened?.Invoke(this, controller);
        }

        private void CloseController(int instanceID)
        {
            if (!controllers.TryRemove(instanceID, out var controller))
                return;

            Log.Info("Closed gamepad {0}", controller.Name);
            controller.Close();
            ControllerClosed?.Invoke(this, controller);
        }
    }
}
