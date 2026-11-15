using System.Collections.Generic;
using HarmonyLib;
using VoxelEngine;

namespace EvoCore
{
    // The game's logic can't hold a loop of links: a ship saved with one crashes the game as it loads (CX-036 Hyperion
    // in the Test save, 2026-11-14, after a refit linked a switch into a computer and the computer back into the
    // switch). The game refuses such a link itself (CommandCommon.IsNotPredecessor), but its check stamps every block
    // it walks with the frame number and skips stamped blocks for the rest of that frame. So of several links made
    // in one frame, as a refit makes them, only the first is checked in full and a later one can close a loop.
    //  - Closes() is the same check without the stamp, for our own linking.
    //  - A saved link that closes a loop through a Lua Computer is left out as the ship loads, so a save that
    //    already holds one opens again; saving then writes the ship without it.
    public static class LinkLoops
    {
        // Would a link from -> to close a loop? Walks what feeds `from`, as the game does: not past a timer gate
        // (a loop through a timer is allowed).
        public static bool Closes(ICommand from, ICommand to) => Closes(from, to, out _);

        static bool Closes(ICommand from, ICommand to, out bool computer)
        {
            computer = from is LuaComputer || to is LuaComputer;
            if (from == null || to == null) return false;
            var target = Key(to);
            var seen = new HashSet<(VoxelEntityID, int)>();
            var queue = new Queue<ICommand>();
            queue.Enqueue(from);
            while (queue.Count > 0 && seen.Count < 2048)
            {
                var c = queue.Dequeue();
                if (c == null || !seen.Add(Key(c))) continue;
                if (seen.Count > 1 && Key(c).Equals(target)) return true;
                if (c is LuaComputer) computer = true;
                if (c is CommandDelay) continue;
                foreach (var i in c.predecessors.Items) queue.Enqueue(i.Command);
            }
            return false;
        }

        static (VoxelEntityID, int) Key(ICommand c) => (c.brickCoord.entityID, (int)c.brickCoord.brickData.instanceId);

        [HarmonyPatch(typeof(CommandCommon), nameof(CommandCommon.LinkToCommand))]
        static class Loading
        {
            [HarmonyPriority(Priority.First)]
            static bool Prefix(ICommandLinkSource command, ICommand target, bool onLoad, ref ICommandLinkSource __result)
            {
                if (!onLoad || command == null || target == null) return true;
                try
                {
                    if (command.targets.Contains(target) || !Closes(command, target, out var computer) || !computer) return true;
                    Core.Log.Warning($"Left out a saved link that closes a loop: {Lua.Describe(command)} {Lua.KeyOf(command)} -> {Lua.Describe(target)} {Lua.KeyOf(target)} " +
                                     $"on {command.brickCoord.entity?.Parent?.EntityName}. The game can't hold loops and crashes loading one.");
                }
                catch { return true; }
                __result = command;
                return false;
            }
        }
    }
}
