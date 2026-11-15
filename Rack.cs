using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Manager;
using UnityEngine;
using VoxelEngine;

namespace EvoCore
{
    // Boards in a Server Rack (the "Computer build brief" in the notes vault, first slice). A rack has slots, and
    // each holds a board the way a Lua Computer does. A board in a rack is a computer in everything but being a block:
    // it is a LuaComputer object of its own, so the runner, the parts and the editor treat it as one, and it stands
    // where its rack stands.
    //  - Saving goes through the rack. The game saves a block by asking that one object for its data, so a board
    //    asking for itself to be saved would put one board's data where the whole rack's belongs: a rack board's
    //    Saved() asks the rack, and the rack writes every slot.
    //  - With no main set, every board that has a program runs it, side by side (rule 9).
    // Core's RackBoards setting switches all of it off: boards stay in their slots and run nothing.
    public class RackBoard : LuaComputer
    {
        public readonly ServerRack Rack;
        public readonly int Slot;   // from 0

        static readonly Action<Command, BrickCoord> place = (Action<Command, BrickCoord>)Delegate.CreateDelegate(
            typeof(Action<Command, BrickCoord>), HarmonyLib.AccessTools.PropertySetter(typeof(Command), nameof(brickCoord)));

        public RackBoard(ServerRack rack, int slot)
        {
            Rack = rack;
            Slot = slot;
            Follow();
        }

        // It stands where its rack stands (a block's place can be handed to it again, when it's damaged).
        internal void Follow() => place(this, Rack.brickCoord);

        protected override void Saved() => Rack.Changed();
        protected override string DefaultScript => "rack board " + (Slot + 1);
        public override string OverTextIndirect => "Rack board " + (Slot + 1);

        // Links by board come with the link tool's board picking (rule 25); until then a rack board has none.
        public override List<ICommand> Inputs => new List<ICommand>();
        public override List<ICommand> Outputs => new List<ICommand>();

        public bool Fitted => Parts.Of(this).Board != null;
        // An empty slot holds nothing, so it runs nothing: a rack has no built-in program of its own.
        public bool Runs => Fitted && HasProgram;

        // An emptied slot, when the rack's saved data comes in with nothing for it.
        internal void Clear()
        {
            Program = null;
            ProgramKind = "lua";
            Anims = null;
            PortMap = null;
            InstalledApps = null;
            Hardware = null;
        }
    }

    public partial class ServerRack
    {
        public static int SlotCount = 6;   // a placeholder (rule 23)

        RackBoard[] boards;
        bool written;   // once it has saved boards it always writes its data: with nothing written the game keeps the last

        public RackBoard[] Boards
        {
            get
            {
                if (boards == null)
                {
                    boards = new RackBoard[SlotCount];
                    for (int i = 0; i < boards.Length; i++) boards[i] = new RackBoard(this, i);
                }
                else foreach (var b in boards) b.Follow();
                return boards;
            }
        }

        internal void Changed()
        {
            written = true;
            OnEdited();
        }

        // evorack1\n<slots>\n, then for each slot "<characters>\n" and that board's own saved data (a Lua
        // Computer's, LuaComputer.GetCustomData), nothing for an empty one.
        public override byte[] GetCustomData(bool isBlueprintExport)
        {
            if (boards == null && !written) return null;
            var datas = Boards.Select(b =>
            {
                var d = b.GetCustomData(isBlueprintExport);
                return d == null ? "" : Encoding.UTF8.GetString(d);
            }).ToArray();
            if (!written && datas.All(d => d == "")) return null;
            var sb = new StringBuilder("evorack1\n").Append(datas.Length).Append('\n');
            foreach (var d in datas) sb.Append(d.Length).Append('\n').Append(d);
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        public override void OnSaveLoaded(byte[] customData, bool onInit)
        {
            base.OnSaveLoaded(customData, onInit);
            if (customData == null || customData.Length == 0) return;
            try
            {
                var text = Encoding.UTF8.GetString(customData);
                if (!text.StartsWith("evorack1\n")) return;
                written = true;
                var at = "evorack1\n".Length;
                int Number()
                {
                    var end = text.IndexOf('\n', at);
                    var n = int.Parse(text.Substring(at, end - at));
                    at = end + 1;
                    return n;
                }
                var count = Number();
                var slots = Boards;
                for (int i = 0; i < count; i++)
                {
                    var length = Number();
                    var data = text.Substring(at, length);
                    at += length;
                    if (i >= slots.Length) continue;
                    if (length == 0) slots[i].Clear();
                    else slots[i].OnSaveLoaded(Encoding.UTF8.GetBytes(data), onInit);
                }
            }
            catch (Exception e) { Core.Log.Error("Server Rack: couldn't read its boards: " + e.Message); }
        }
    }

    public static class Racks
    {
        public static List<ServerRack> All() => CommandManager.commands.Datas.OfType<ServerRack>().Where(r =>
        {
            try { return r.brickCoord.entity != null; }
            catch { return false; }
        }).ToList();

        // For the runner's scan: every block as it comes, and after a rack the boards in it that run.
        internal static IEnumerable<object> WithBoards(System.Collections.IEnumerable commands)
        {
            foreach (var command in commands)
            {
                yield return command;
                if (!Core.RackBoards || !(command is ServerRack rack)) continue;
                RackBoard[] slots = null;
                try { if (rack.brickCoord.entity != null) slots = rack.Boards; }
                catch { }
                if (slots == null) continue;
                foreach (var board in slots) if (board.Runs) yield return board;
            }
        }

        // ---- DevBridge: racks are numbered from 0 as All() lists them, slots from 1 as a player would count ----

        static RackBoard Slot(int rack, int slot)
        {
            var all = All();
            if (rack < 0 || rack >= all.Count) return null;
            var slots = all[rack].Boards;
            return slot >= 1 && slot <= slots.Length ? slots[slot - 1] : null;
        }

        public static string Report()
        {
            var all = All();
            if (all.Count == 0) return "No Server Racks.";
            return string.Join("\n", all.Select((r, i) =>
                $"rack {i} on {r.brickCoord.entity.Parent?.EntityName}: " + string.Join(" | ", r.Boards.Select(b =>
                {
                    var hw = Parts.Of(b);
                    if (hw.Board == null) return $"{b.Slot + 1} empty";
                    var program = b.HasProgram ? $"{b.ProgramKind}, {Lua.Memory(b.ProgramKind == "lua" ? b.Program : "")} words" : "no program";
                    return $"{b.Slot + 1} {hw.Board.Name}: {program}, {(Lua.Runs(b) ? "running" : "not running")}";
                }).ToArray())).ToArray());
        }

        public static string InstallSeed(int rack, int slot, string seed)
        {
            var b = Slot(rack, slot);
            if (b == null) return "no such rack slot";
            var ship = b.brickCoord.entity.Parent;
            var held = Parts.Reachable(ship).FirstOrDefault(x => x.Seed.ToString() == seed);
            return held == null ? "you don't have part " + seed : Parts.Install(b, held, ship);
        }

        public static string Remove(int rack, int slot)
        {
            var b = Slot(rack, slot);
            return b == null ? "no such rack slot" : Parts.Remove(b, -1, b.brickCoord.entity.Parent);
        }

        public static string SetProgram(int rack, int slot, string lua)
        {
            var b = Slot(rack, slot);
            if (b == null) return "no such rack slot";
            if (!b.Fitted) return "that slot is empty";
            b.SetProgram("lua", lua);
            return "set";
        }

        public static string ProgramOf(int rack, int slot) =>
            Slot(rack, slot) is RackBoard b ? $"{b.ProgramKind}: {(b.Program ?? "(none)").Split('\n')[0]}" : "no such rack slot";

        public static string Status(int rack, int slot) =>
            Slot(rack, slot) is RackBoard b ? Lua.ComputerStatus(b).Replace("\n", " | ") : "no such rack slot";

        // ---- A test rig: one hull cube with a Server Rack on it, ahead of the player ----

        const string RigName = "EvoCore Rack Rig";

        public static string BuildRig(float ahead)
        {
            if (UnityEngine.Object.FindObjectsByType<ParentEntity>().Any(e => e.EntityName == RigName || e.name == RigName)) return "a rig already exists; RemoveRig() first";
            var player = Dependency.PlayerManager;
            var view = Dependency.RenderPipeline.playerCamera.transform;
            var origin = view.position + view.forward * ahead - view.up * 0.5f;
            var hull = new BrickInstanceData
            {
                brickId = (ushort)TabHull.HULL_A.ItemID, gridPosition = new Vector3i(0, 0, 0), color = TabHull.HULL_A.defaultPaint,
                rotation = Quaternion.identity.ToByte(), healthScore = byte.MaxValue, gridLevel = 3,
            };
            var rig = player.NetworkSetup.ServerCreateEntity(hull, new WorldTransform(origin, Quaternion.LookRotation(-view.forward, view.up)), EntityType.spaceship);
            if (rig == null) return "the game didn't create an entity (not the server?)";
            rig.EntityName = rig.name = RigName;
            var brick = Brick.BRICK_INDEX[MainframeBlocks.RackId];
            player.NetworkedBuilder.LocalVoxelAction(new VoxelActionData
            {
                type = VoxelActionType.build, entityID = rig.ID,
                brickData = new BrickInstanceData
                {
                    brickId = (ushort)brick.ItemID, gridPosition = new Vector3i(0, 16, 0), color = brick.defaultPaint,
                    rotation = Quaternion.identity.ToByte(), healthScore = byte.MaxValue, gridLevel = (byte)brick.gridLevel,
                },
            });
            return $"built {RigName} {ahead} m ahead; its rack shows in Report() in a few seconds";
        }

        public static string RemoveRig()
        {
            var found = UnityEngine.Object.FindObjectsByType<ParentEntity>().Where(e => e.EntityName == RigName || e.name == RigName).ToList();
            foreach (var e in found) BlockEntityManager.instance.RemoveAndDestroy(e, removeFromLocationMapping: true);
            return $"removed {found.Count}";
        }
    }
}
