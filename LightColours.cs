using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VoxelEngine;

namespace EvoCore
{
    // Colour wires (Computer rules, 2026-11-14): a colour wired into a link out paints the lights linked there, as
    // the game's RGB gate does. A colour is one number, 0xRRGGBB; below zero means "no colour", and the lights show
    // their own paint again. Each coloured link out takes a slot in the game's table of colours
    // (MaterialDynamicData), writes its colour there and points its lights at it; lights on one link out share it.
    // The game fades a slot towards its colour itself, so a circuit ticking ten times a second still looks smooth.
    // Nothing is saved: a circuit sends its colours again when it starts, which points the lights again.
    internal static class LightColours
    {
        class Slot
        {
            public int Id;
            public double Last = double.NaN;
            public HashSet<string> Pointed = new HashSet<string>();
        }

        static readonly Dictionary<LuaComputer, Dictionary<string, Slot>> slots = new Dictionary<LuaComputer, Dictionary<string, Slot>>();

        // A light's command is a copy of its data, made afresh each time it's asked for (BrickCommandData.GetCommand).
        static ICommand Fresh(ICommand c)
        {
            try { return c.brickCoord.Command ?? c; } catch { return c; }
        }

        static bool Point(ICommand target, bool ours, int id)
        {
            var c = Fresh(target);
            if (c is LightCommandData light) { light.ReassignPixelDataPointer(ours, id); return true; }
            if (c is CommandDataHose hose) { hose.ReassignPixelDataPointer(ours, id); return true; }
            return false;
        }

        internal static Vector4 Unpack(double colour)
        {
            var packed = (int)System.Math.Max(0, System.Math.Min(0xFFFFFF, System.Math.Round(colour)));
            return new Vector4((packed >> 16 & 255) / 255f, (packed >> 8 & 255) / 255f, (packed & 255) / 255f, 0f);
        }

        // Sends a colour down one link out (named by `port`, a number or a port's name) to the blocks on it.
        internal static void Set(LuaComputer computer, string port, List<ICommand> targets, double colour)
        {
            if (computer == null || targets == null) return;
            if (!slots.TryGetValue(computer, out var mine)) slots[computer] = mine = new Dictionary<string, Slot>();
            mine.TryGetValue(port, out var slot);
            if (double.IsNaN(colour) || colour < 0)
            {
                // No colour: the lights show their own paint again, lit.
                foreach (var t in targets)
                    if (Point(t, false, 0)) LuaComputer.Send(t, 1f);
                if (slot != null) { slot.Pointed.Clear(); slot.Last = double.NaN; }
                return;
            }
            var value = Unpack(colour);
            if (slot == null)
            {
                mine[port] = slot = new Slot { Id = MaterialDynamicData.RegisterVector().id };
                MaterialDynamicData.VectorDynDatas[slot.Id] = value;
            }
            else if (slot.Last != colour)
            {
                // Reached within about a tick of the circuit, whatever the distance.
                var distance = (MaterialDynamicData.VectorDynDatas[slot.Id] - value).magnitude;
                MaterialDynamicData.AddTargetVector(slot.Id, value, Mathf.Max(0.05f, distance * 10f));
            }
            slot.Last = colour;
            foreach (var t in targets)
            {
                var key = Lua.KeyOf(t);
                if (slot.Pointed.Contains(key)) continue;
                // Anything that isn't a light takes the colour as on or off: black is off.
                if (!(Fresh(t) is LightCommandData) && !(Fresh(t) is CommandDataHose)) { LuaComputer.Send(t, colour > 0 ? 1f : 0f); continue; }
                LuaComputer.Send(t, 1f);        // lit, so its glow shows; the colour itself carries the brightness
                Point(t, true, slot.Id);
                slot.Pointed.Add(key);
            }
        }

        // A computer's program stopped (or the computer is gone): its lights get their own paint back and its slots
        // go back to the game.
        internal static void Release(LuaComputer computer)
        {
            if (computer == null || !slots.TryGetValue(computer, out var mine)) return;
            slots.Remove(computer);
            List<ICommand> outputs = null;
            try { outputs = computer.Outputs; } catch { }
            foreach (var slot in mine.Values)
            {
                try
                {
                    if (outputs != null)
                        foreach (var t in outputs.Where(t => slot.Pointed.Contains(Lua.KeyOf(t)))) Point(t, false, 0);
                    MaterialDynamicData.RemoveTargetVector(slot.Id);
                    MaterialDynamicData.VectorDynDatas.ReleaseId(slot.Id);
                }
                catch { }
            }
        }

        // For DevBridge: the colour slots in use, by computer and link out.
        public static string Report() => slots.Count == 0 ? "no colour slots" : string.Join("; ", slots.SelectMany(c => c.Value.Select(s =>
            $"{c.Key.ScriptName} {s.Key}: slot {s.Value.Id} = {MaterialDynamicData.VectorDynDatas[s.Value.Id]}, {s.Value.Pointed.Count} light(s)")).ToArray());
    }
}
