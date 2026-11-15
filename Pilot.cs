using System;
using System.Linq;
using System.Collections.Generic;
using HarmonyLib;
using MoonSharp.Interpreter;
using UnityEngine;
using Game;
using VoxelEngine;

namespace EvoCore
{
    // The `pilot` global: a script's flight input, added to the ship's own each frame. It only acts while you are
    // flying the ship from its pilot seat on this machine, and never while the game's autopilot is engaged; the game
    // itself stops updating a ship's flight soon after its pilot leaves, so a script can assist but not fly an empty
    // ship. A stopped or reloaded script lets go at once.
    //   pilot.move(right, up, forward)   held until changed; each -1 to 1, added to your keys and clamped
    //   pilot.turn(pitch, yaw, roll)     the same for turning
    //   pilot.mode                        "standard", "boost", "cruise", "warp" or "dropoff"; set "boost", "cruise" or "standard"
    //   pilot.release()                   let go of everything
    //   pilot.flying, pilot.autopilot     whether you're flying it, and whether the autopilot has it
    // ship.velocity() gives the ship's speed along its own right, up and forward axes, for scripts that hold a speed.
    public static partial class Lua
    {
        class PilotInput
        {
            public Vector3 Move, Turn;
            public string Mode;
        }

        static readonly Dictionary<ParentEntity, List<PilotInput>> pilotInputs = new Dictionary<ParentEntity, List<PilotInput>>();
        static readonly Dictionary<ParentEntity, Spaceship> spaceships = new Dictionary<ParentEntity, Spaceship>();

        static void ExposePilot()
        {
            Expose("pilot", c => new PilotApi(c));
            Expose("helm", c => new HelmApi(c));
            Expose("machines", c => new MachinesApi(c));
            Expose("matter", c => new MatterApi(c));
        }

        // What the pilot is asking for this frame, before any script adds to it: by ship, with the frame it was read.
        static readonly Dictionary<ParentEntity, (Vector3 move, Vector3 turn, int frame)> pilotRaw = new Dictionary<ParentEntity, (Vector3, Vector3, int)>();

        // The `helm` global: the ship computer this Lua Computer is linked from (link a Spaceship Computer, or any
        // vehicle computer, into the Lua Computer). The link is what gives a program the helm: without it everything
        // here reads 0 and the flight part does nothing. One Lua Computer reads one helm, so a second seat's
        // computer linked to a second Lua Computer is a co-pilot's station.
        //   helm.linked                 a ship computer is linked into this computer
        //   helm.pilot                  someone is flying from it
        //   helm.move()                 the pilot's own right, up, forward, each -1 to 1 (before scripts add to it)
        //   helm.turn()                 the pilot's own pitch, yaw, roll
        //   helm.mode                   "standard", "boost", "cruise", "warp" or "dropoff"
        //   helm.yoke                   a Flight Yoke is linked with this computer: the helm is that seat's
        //   helm.button(name)           the yoke's fire, fire2, gear, hotkey1 to hotkey4, while someone flies from it
        public class HelmApi
        {
            readonly Context c;
            public HelmApi(Context context) { c = context; }

            // Linked either way round: the game allows one link between two blocks, and the same link carries the
            // helm in and the pilot's view out.
            // A Flight Yoke linked with this computer makes the helm that seat's: the ship computer is found
            // through the yoke where it isn't linked itself, and only whoever flies from that yoke counts as the pilot.
            ComputerBaseVehicle Vehicle
            {
                get
                {
                    if (!(c.Host is LuaComputer host)) return null;
                    return host.Inputs.OfType<ComputerBaseVehicle>().FirstOrDefault() ?? host.Outputs.OfType<ComputerBaseVehicle>().FirstOrDefault()
                        ?? Yokes.Select(VehicleOf).FirstOrDefault(v => v != null);
                }
            }

            static ComputerBaseVehicle VehicleOf(CommandYoke y)
            {
                foreach (var item in y.targets.Items)
                    if (item.Command is ComputerBaseVehicle v) return v;
                return null;
            }

            List<CommandYoke> Yokes => c.Host is LuaComputer host ? host.Inputs.OfType<CommandYoke>().Concat(host.Outputs.OfType<CommandYoke>()).ToList() : new List<CommandYoke>();

            // A yoke is linked with this computer: the helm belongs to that seat.
            public bool yoke => Yokes.Count > 0;

            // The yoke's own buttons, while someone flies from it: fire, fire2, gear, hotkey1 to hotkey4.
            public bool button(string name)
            {
                foreach (var y in Yokes)
                {
                    if (!y.isControlled.IsTrue) continue;
                    switch ((name ?? "").ToLowerInvariant())
                    {
                        case "fire": if (y.isFirePrimary.IsTrue) return true; break;
                        case "fire2": if (y.isFireSecondary.IsTrue) return true; break;
                        case "gear": if (y.isLandingGear.IsTrue) return true; break;
                        case "hotkey1": if (y.isHotkey1.IsTrue) return true; break;
                        case "hotkey2": if (y.isHotkey2.IsTrue) return true; break;
                        case "hotkey3": if (y.isHotkey3.IsTrue) return true; break;
                        case "hotkey4": if (y.isHotkey4.IsTrue) return true; break;
                    }
                }
                return false;
            }

            // A key, only while someone is flying from this helm: a control that belongs to the seat.
            public bool key(string name) => pilot && !InputBlocked && Keys(name).Any(held.Contains);

            public bool linked => Vehicle != null;

            public bool pilot
            {
                get
                {
                    var v = Vehicle;
                    if (v == null) return false;
                    var yokes = Yokes;
                    if (yokes.Count > 0 && !yokes.Any(y => y.isControlled.IsTrue)) return false;
                    var craft = SpaceshipOf(c.Ship);
                    return v.State > 0.5f || craft != null && craft.IsControlledByLocalPlayer;
                }
            }

            (Vector3 move, Vector3 turn) Raw()
            {
                if (!pilot || c.Ship == null || !pilotRaw.TryGetValue(c.Ship, out var raw) || Time.frameCount - raw.frame > 10) return (Vector3.zero, Vector3.zero);
                return (raw.move, raw.turn);
            }

            static DynValue Three(Vector3 v) => DynValue.NewTuple(DynValue.NewNumber(v.x), DynValue.NewNumber(v.y), DynValue.NewNumber(v.z));
            public DynValue move() => Three(Raw().move);
            public DynValue turn() => Three(Raw().turn);
            public string mode { get { var craft = SpaceshipOf(c.Ship); return linked && craft != null && craft.Drive != null ? ModeName(craft.Drive.Mode) : ""; } }
        }

        // A Flight Yoke may link to a Lua Computer (the game only lets it link to vehicle computers, turrets,
        // cameras, hotkeys and other yokes). Only this way round: the computer never drives the yoke.
        [HarmonyPatch(typeof(CommandYoke), nameof(CommandYoke.CanLinkToCommand))]
        static class YokeLinksToComputer
        {
            static void Postfix(ICommand target, ref bool __result)
            {
                if (target is LuaComputer) __result = true;
            }
        }

        internal static Spaceship SpaceshipOf(ParentEntity ship)
        {
            if (ship == null) return null;
            if (spaceships.TryGetValue(ship, out var found) && found != null) return found;
            found = ship.GetComponentInChildren<Spaceship>();
            if (found != null) spaceships[ship] = found;
            return found;
        }

        static string ModeName(SpaceshipDrive.DriveMode mode)
        {
            switch (mode)
            {
                case SpaceshipDrive.DriveMode.boost: return "boost";
                case SpaceshipDrive.DriveMode.lightcruise: return "cruise";
                case SpaceshipDrive.DriveMode.warp: return "warp";
                case SpaceshipDrive.DriveMode.lightcruiseDropoff: return "dropoff";
                default: return "standard";
            }
        }

        static Vector3 Clamp(Vector3 v) =>
            new Vector3(Mathf.Clamp(v.x, -1f, 1f), Mathf.Clamp(v.y, -1f, 1f), Mathf.Clamp(v.z, -1f, 1f));

        // Speed along the pilot's right, up and forward axes, in m/s.
        static DynValue LocalVelocity(ParentEntity ship)
        {
            var craft = SpaceshipOf(ship);
            if (craft == null || ship.Rigidbody == null) return DynValue.NewTuple(DynValue.NewNumber(0), DynValue.NewNumber(0), DynValue.NewNumber(0));
            var v = ship.Rigidbody.LinearVelocity;
            return DynValue.NewTuple(
                DynValue.NewNumber(Vector3.Dot(v, craft.WorldRight)),
                DynValue.NewNumber(Vector3.Dot(v, craft.WorldUp)),
                DynValue.NewNumber(Vector3.Dot(v, craft.WorldForward)));
        }

        public class PilotApi
        {
            readonly Context c;
            readonly PilotInput input = new PilotInput();

            public PilotApi(Context context)
            {
                c = context;
                c.Stopped += release;
            }

            void Hold()
            {
                if (c.Ship == null) return;
                if (!pilotInputs.TryGetValue(c.Ship, out var list)) pilotInputs[c.Ship] = list = new List<PilotInput>();
                if (!list.Contains(input)) list.Add(input);
            }

            public void move(double right, double up, double forward)
            {
                input.Move = Clamp(new Vector3((float)right, (float)up, (float)forward));
                Hold();
            }

            public void turn(double pitch, double yaw, double roll)
            {
                input.Turn = Clamp(new Vector3((float)pitch, (float)yaw, (float)roll));
                Hold();
            }

            public string mode
            {
                get { var craft = SpaceshipOf(c.Ship); return craft != null && craft.Drive != null ? ModeName(craft.Drive.Mode) : ""; }
                set
                {
                    var wanted = (value ?? "").Trim().ToLowerInvariant();
                    input.Mode = wanted == "boost" || wanted == "standard" || wanted == "cruise" ? wanted : null;
                    Hold();
                }
            }

            public void release()
            {
                input.Move = input.Turn = Vector3.zero;
                input.Mode = null;
                if (c.Ship != null && pilotInputs.TryGetValue(c.Ship, out var list))
                {
                    list.Remove(input);
                    if (list.Count == 0) pilotInputs.Remove(c.Ship);
                }
            }

            public bool flying { get { var craft = SpaceshipOf(c.Ship); return craft != null && craft.IsControlledByLocalPlayer; } }
            public bool autopilot { get { var craft = SpaceshipOf(c.Ship); return craft != null && craft.autoPilot != null && craft.autoPilot.autopilotEngaged; } }
        }

        // Adds the scripts' input to what the ship is about to fly with this frame.
        [HarmonyPatch(typeof(SpaceshipDrive), nameof(SpaceshipDrive.UpdateShipTransform))]
        static class PilotPatch
        {
            static readonly AccessTools.FieldRef<SpaceshipDrive, Spaceship> craftOf = AccessTools.FieldRefAccess<SpaceshipDrive, Spaceship>("spaceship");

            static void Prefix(SpaceshipDrive __instance, ref VehicleControlInput input)
            {
                try
                {
                    var craft = craftOf(__instance);
                    if (craft == null || craft.entity == null) return;
                    spaceships[craft.entity] = craft;
                    // What the pilot asks for, kept for the helm before anything is added to it.
                    pilotRaw[craft.entity] = craft.IsControlledByLocalPlayer ? (input.translation, input.orient, Time.frameCount) : (Vector3.zero, Vector3.zero, Time.frameCount);
                    if (!craft.IsControlledByLocalPlayer || (craft.autoPilot != null && craft.autoPilot.autopilotEngaged)) return;
                    if (!pilotInputs.TryGetValue(craft.entity, out var list) || list.Count == 0) return;
                    Vector3 move = Vector3.zero, turn = Vector3.zero;
                    string wanted = null;
                    foreach (var script in list)
                    {
                        move += script.Move;
                        turn += script.Turn;
                        if (script.Mode != null) wanted = script.Mode;
                    }
                    input.translation = Clamp(input.translation + move);
                    input.orient = Clamp(input.orient + turn);
                    // Boost is a toggle in the game: press it once when the drive isn't in the wanted mode.
                    var current = __instance.Mode;
                    if ((wanted == "boost" && current == SpaceshipDrive.DriveMode.standard) ||
                        (wanted == "standard" && current == SpaceshipDrive.DriveMode.boost))
                        input.boostKeyDown = true;
                    // Light cruise is a key the game reads while it is held: hold it until the drive is where it's wanted.
                    if ((wanted == "cruise" && (current == SpaceshipDrive.DriveMode.standard || current == SpaceshipDrive.DriveMode.boost)) ||
                        (wanted == "standard" && current == SpaceshipDrive.DriveMode.lightcruise))
                        input.lightCruiseKey = true;
                }
                catch (Exception e) { Core.Log.Error("Lua pilot input failed: " + e); }
            }
        }
    }
}
