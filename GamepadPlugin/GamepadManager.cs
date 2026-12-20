using GamepadPlugin.InputControllers;
using LumosLIB.Kernel.Log;
using SDL2;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace GamepadPlugin
{
    class GamepadManager
    {
        internal static readonly GamepadManager Instance = new GamepadManager();

        private readonly ConcurrentDictionary<int, GamepadController> controllers = new();

        public IReadOnlyDictionary<int, GamepadController> Controllers => controllers;

        /// <summary>
        /// Raised after a gamepad was opened and added to <see cref="Controllers"/>.
        /// </summary>
        public event EventHandler<GamepadController> ControllerOpened;

        /// <summary>
        /// Raised after a gamepad was removed from <see cref="Controllers"/> and closed.
        /// </summary>
        public event EventHandler<GamepadController> ControllerClosed;

        private static readonly ILumosLog Log = LumosLogger.getInstance(nameof(GamepadManager));


        public GamepadManager()
        {
            // SDL initialisieren
            if (SDL.SDL_Init(SDL.SDL_INIT_VIDEO | SDL.SDL_INIT_GAMECONTROLLER) < 0)
            {
                Log.Error("Unable to initialize SDL: " + SDL.SDL_GetError());
                // Console.WriteLine("SDL konnte nicht initialisiert werden: " + SDL.SDL_GetError());
                return;
            }

        }

        public GamepadController GetController(int index)
        {
            if (!controllers.TryGetValue(index, out var controller))
            {
                controller = GamepadController.GetController(index);
                var success = controllers.TryAdd(index, controller);
                if (success)
                {
                    ControllerOpened?.Invoke(this, controller);
                }
            }
            return controller;
        }



        /// <summary>
        /// Opens the connected gamepads. SDL also counts other joysticks (e.g. 3D mice), which are skipped, like gamepads that can't be opened.
        /// </summary>
        public IEnumerable<GamepadController> GetAllControllers()
        {
            int numJoysticks = SDL.SDL_NumJoysticks();
            for (int joystickIndex = 0; joystickIndex < numJoysticks; joystickIndex++)
            {
                if (SDL.SDL_IsGameController(joystickIndex) != SDL.SDL_bool.SDL_TRUE)
                {
                    Log.Debug("Skipped joystick {0} ({1}), it is no gamepad", joystickIndex, SDL.SDL_JoystickNameForIndex(joystickIndex));
                    continue;
                }

                GamepadController controller;
                try
                {
                    controller = GetController(joystickIndex);
                }
                catch (Exception exception)
                {
                    Log.Warn("Unable to open gamepad {0}", exception, joystickIndex);
                    continue;
                }

                yield return controller;
            }
        }

        public void CloseController(int index)
        {
            if (controllers.TryRemove(index, out var controller))
            {
                controller.Close();
                ControllerClosed?.Invoke(this, controller);
            }
        }
    }
}
