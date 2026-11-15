using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using VoxelEngine;

namespace EvoCore
{
    // Turns a ship's logic into a graph for one Lua Computer, without touching the ship (step 1 of 2; the refit that
    // rewires the ship comes later and reads the .refit file written here).
    //  - Converted exactly: logic gates (CommandLogic: OR, AND, XOR, NOR, NAND, XNOR, any number of inputs) become
    //    `gate` nodes and timer gates (CommandDelay: none, repeat, toggle) become `delay` nodes.
    //  - Event gates (CommandEventGate) that watch a block of the ship become `event gate` nodes fed by a `port in`
    //    reading that block's readout (2026-11-13). Ones on a yoke (fire groups, HUD entries) and ones watching a
    //    one-off event stay as blocks.
    //  - Every other block linked to them is the edge of the converted logic and keeps its own game behaviour: a block
    //    feeding the logic becomes a `port in`, a block the logic drives goes in a `port out` (a block that's both is
    //    both). Blocks driven by the same signal share one port out (a group).
    //  - Sequencer gates (CommandSequencerController: one value while their input is off, another while it is on)
    //    become `sequencer` nodes (2026-11-14).
    //  - A block or timer fed by several links takes whichever signal reached it last, so its inputs go through a
    //    `gate op=LATEST`.
    // Written to scripts\<ship> logic.graph, with <ship> logic.refit (which block goes in which port) and a report.
    public static class LogicConverter
    {
        static bool Convertible(ICommand c) => c is CommandLogic || c is CommandDelay || c is CommandSequencerController;

        internal static readonly HarmonyLib.AccessTools.FieldRef<CommandEventGate, CommandEventGate.EventGateDataSave> gateSave =
            HarmonyLib.AccessTools.FieldRefAccess<CommandEventGate, CommandEventGate.EventGateDataSave>("saveData");

        // An event gate that can go inside the program: it watches a block of this ship (not a yoke: those are fire
        // groups and HUD entries), and what it watches is a steady state EvoCore reads as a readout. A one-off event
        // (the game's "pulse" states) could come and go between two ticks of a circuit, so those stay as blocks.
        static bool Packable(CommandEventGate gate, ParentEntity ship, out ICommand source, out string readout, out bool value)
        {
            source = null; readout = null; value = false;
            try
            {
                foreach (var i in gate.predecessors.Items) if (i.Command != null) source = i.Command;
                if (source == null || source is CommandYoke || !(source is ICommandEventStateProvider) || source.brickCoord.entity?.Parent != ship) return false;
                var chosen = gateSave(gate).eventSelected;
                var field = chosen >= 0 && chosen < CommandEventGateResources.FieldInfos.Length ? CommandEventGateResources.FieldInfos[chosen] : null;
                if (field == null || !field.DeclaringType.IsAssignableFrom(source.GetType())) return false;
                var kind = ((CommandStateData)field.GetValue(source)).stateType;
                if (kind == CommandStateData.StateType.pulse) return false;
                value = kind == CommandStateData.StateType.value || kind == CommandStateData.StateType.percentage;
                readout = Lua.ReadoutsOf(source.GetType()).FirstOrDefault(r => r.Field.Name == field.Name)?.Name;
                return readout != null && Lua.Read(source, readout).HasValue;
            }
            catch { return false; }
        }

        // An RGB gate that can go inside the program (2026-11-14): one the logic drives, with lights on it. It
        // becomes a colour part for each of its colours wired into a colour sequence, whose colour goes out of a
        // link out to the gate's lights. The gate's command is a copy of its data, made afresh on each ask.
        static readonly System.Reflection.FieldInfo rgbData = HarmonyLib.AccessTools.Field(typeof(RGBControllerCommandData), "gateData");

        static bool IsRgb(ICommand c) => c is RGBControllerCommandData;

        static bool RgbOf(ICommand c, out RGBControllerCommandData.RGBGateData data, out List<ICommand> lights)
        {
            data = default; lights = new List<ICommand>();
            try
            {
                var fresh = c.brickCoord.Command ?? c;
                if (!(fresh is RGBControllerCommandData gate) || rgbData == null) return false;
                data = (RGBControllerCommandData.RGBGateData)rgbData.GetValue(fresh);
                foreach (var i in gate.targets.Items) if (i.Command != null) lights.Add(i.Command);
                lights.Reverse();
                return lights.Count > 0 && data.colorsNb >= 1;
            }
            catch { return false; }
        }

        static string Hex(Color32 c) => $"#{c.r:X2}{c.g:X2}{c.b:X2}";

        static string GateOp(CommandLogic g)
        {
            try { return ((CommandLogic.Type)g.Data).ToString(); }
            catch { return "OR"; }
        }

        static float DelaySeconds(CommandDelay d) => Mathf.Max(0.1f, d.delay);

        static string DelayMode(CommandDelay d)
        {
            switch (d.CurrentRepeatMode)
            {
                case CommandDelay.RepeatMode.RepeatHigh: return "repeat";
                case CommandDelay.RepeatMode.RepeatToggle: return "toggle";
                default: return "none";
            }
        }

        static readonly Regex unsafeChars = new Regex(@"[^\w\-]+");

        // A port name from a block: its Tag label, else its kind, made unique ("door", "door_2").
        static string PortName(ICommand c, HashSet<string> used, string reading = null)
        {
            string label = null;
            try { label = c.brickCoord.TagData.label; } catch { }
            var kind = c.OverTextIndirect;
            if (string.IsNullOrWhiteSpace(kind) || kind == "Command")
                try { kind = c.brickCoord.brickData.Brick.name; } catch { kind = c.GetType().Name; }
            var raw = unsafeChars.Replace((string.IsNullOrWhiteSpace(label) ? kind : label).Trim().ToLowerInvariant(), "_").Trim('_');
            if (raw.Length == 0 || !char.IsLetter(raw[0])) raw = "b_" + raw;
            if (reading != null) raw = raw.Substring(0, Math.Min(raw.Length, Math.Max(4, 27 - reading.Length))).TrimEnd('_') + "_" + reading;   // piston_extension_pct
            if (raw.Length > 28) raw = raw.Substring(0, 28).TrimEnd('_');
            var name = raw;
            for (int n = 2; used.Contains(name); n++) name = $"{raw}_{n}";
            used.Add(name);
            return name;
        }

        public class Result
        {
            public string Graph, Refit, Report, GraphPath;
            public int Gates, Delays, Events, Inputs, Outputs, OutLinks;   // Outputs: blocks driven; OutLinks: the ports out they share
            public int Rgb;                                                // RGB gates turned into colour parts
            public int Sequencers;
            public int Parts => Gates + Delays + Events + Sequencers;
            public string Name;                    // the program's (and the files') name
            public int Pieces, Here, Left, TooBig;  // separate pieces of logic: on the ship, converted, left for other computers, too big for this board
        }

        // A separate piece of a ship's logic: gates, timers and event gates wired to each other, or driving the same
        // block. Two pieces may be fed by the same switch (it links into both), never drive the same block.
        class Piece
        {
            public List<ICommand> Logic = new List<ICommand>();
            public HashSet<string> Ins = new HashSet<string>();    // the blocks (or readouts) feeding it
            public HashSet<string> Outs = new HashSet<string>();   // its links out: blocks on the same signal share one
        }

        // The name of what one computer takes: the ship's whole logic, or the part of it on that computer's board.
        static string NameFor(ParentEntity ship, LuaComputer board) =>
            ship.EntityName + " logic" + (board != null && Core.BoardLimit ? " " + Lua.KeyOf(board).Replace('.', '-') : "");

        // A ship's bricks (and so its gates) exist before its links do: the game applies the saved links a frame or more
        // later and only then marks the ship initialized. Converting before that sees a half-linked network.
        public static string NotReady(ParentEntity ship) =>
            ship.IsInitialized ? null : $"{ship.EntityName} is still loading (its links aren't all in place yet); try again in a moment.";

        // With no computer (or the board limit off) the whole ship's logic becomes one program. With a computer, as
        // many separate pieces as its board's edges have room for (2026-11-14: a big ship's logic as one program
        // wants hundreds of links, more than any board carries); the rest is for the ship's other computers.
        // `only`: just the logic blocks with these keys, whatever the board has room for (the refit, putting back the
        // pieces whose test didn't come through clean).
        public static Result Convert(ParentEntity ship, LuaComputer board = null, ICollection<string> only = null)
        {
            var all = CommandManager.commands.Datas.OfType<ICommand>()
                .Where(c => c is Command && c.brickCoord.entity != null && c.brickCoord.entity.Parent == ship).ToList();
            // What each packable event gate watches: a block and one of its readouts.
            var watched = new Dictionary<ICommand, (ICommand source, string readout, bool value)>();
            foreach (var e in all.OfType<CommandEventGate>())
                if (Packable(e, ship, out var source, out var readout, out var value)) watched[e] = (source, readout, value);
            var logic = all.Where(c => Convertible(c) || watched.ContainsKey(c)).ToList();
            if (only != null) logic = logic.Where(c => only.Contains(Lua.KeyOf(c))).ToList();
            var r = new Result();
            var report = new StringBuilder();
            report.AppendLine($"Logic of {ship.EntityName}: {logic.Count(c => c is CommandLogic)} gate(s), {logic.Count(c => c is CommandDelay)} timer gate(s), {all.Count(c => c is CommandEventGate)} event gate(s), {logic.Count(c => c is CommandSequencerController)} sequencer(s).");

            List<ICommand> Preds(ICommand c) { var l = new List<ICommand>(); foreach (var i in c.predecessors.Items) if (i.Command != null && i.Command.brickCoord.entity?.Parent == ship) l.Add(i.Command); l.Reverse(); return l; }
            List<ICommand> Targets(ICommand c)
            {
                var l = new List<ICommand>();
                if (c is ICommandLinkSource s) foreach (var i in s.targets.Items) if (i.Command != null && i.Command.brickCoord.entity?.Parent == ship) l.Add(i.Command);
                l.Reverse();
                return l;
            }

            // The separate pieces. Logic wired together is one piece, and so is logic driving the same block.
            var whole = new HashSet<ICommand>(logic);
            var parent = logic.ToDictionary(c => c, c => c);
            ICommand Root(ICommand c) { while (parent[c] != c) c = parent[c] = parent[parent[c]]; return c; }
            foreach (var c in logic)
                if (!watched.ContainsKey(c))
                    foreach (var p in Preds(c)) if (whole.Contains(p)) parent[Root(c)] = Root(p);
            var drivenByAll = logic.SelectMany(Targets).Where(t => !whole.Contains(t)).Distinct().ToList();
            foreach (var t in drivenByAll)
            {
                var drivers = Preds(t).Where(whole.Contains).ToList();
                for (int k = 1; k < drivers.Count; k++) parent[Root(drivers[k])] = Root(drivers[0]);
            }
            var pieceOf = new Dictionary<ICommand, Piece>();
            foreach (var c in logic)
            {
                if (!pieceOf.TryGetValue(Root(c), out var piece)) pieceOf[Root(c)] = piece = new Piece();
                piece.Logic.Add(c);
                if (watched.TryGetValue(c, out var w)) piece.Ins.Add(Lua.KeyOf(w.source) + " " + w.readout);
                else foreach (var p in Preds(c)) if (!whole.Contains(p)) piece.Ins.Add(Lua.KeyOf(p));
            }
            foreach (var t in drivenByAll)
            {
                var drivers = Preds(t).Where(whole.Contains).ToList();
                if (drivers.Count > 0) pieceOf[Root(drivers[0])].Outs.Add(string.Join(",", drivers.Select(Lua.KeyOf).Distinct().OrderBy(k => k).ToArray()) + (IsRgb(t) ? "|" + Lua.KeyOf(t) : ""));
            }
            var pieces = pieceOf.Values.OrderByDescending(p => p.Ins.Count + p.Outs.Count).ToList();
            r.Pieces = pieces.Count;
            r.Name = NameFor(ship, board);
            if (pieces.Count > 1)
                report.AppendLine($"That is {pieces.Count} separate piece(s) of logic (wired to each other, or driving the same block); the biggest takes " +
                                  $"{pieces.Max(p => p.Ins.Count)} link(s) in and {pieces.Max(p => p.Outs.Count)} link(s) out.");
            var fitted = board != null && Core.BoardLimit && only == null;
            if (fitted)
            {
                // Biggest first, so the hard ones get a board to themselves while there is one; then whatever still fits.
                var room = Parts.BoardRoom(board, out var boardName, true).rows;
                var here = new List<Piece>();
                var ins = new HashSet<string>();
                var outs = 0;
                foreach (var p in pieces)
                {
                    if (p.Outs.Count == 0) continue;   // drives nothing: nothing to move
                    var more = p.Ins.Count(i => !ins.Contains(i));
                    if (ins.Count + more > room || outs + p.Outs.Count > room) continue;
                    here.Add(p);
                    ins.UnionWith(p.Ins);
                    outs += p.Outs.Count;
                }
                var idle = pieces.Count(p => p.Outs.Count == 0);
                r.Here = here.Count;
                r.Left = pieces.Count - here.Count - idle;
                r.TooBig = pieces.Count(p => p.Outs.Count > 0 && (p.Ins.Count > room || p.Outs.Count > room));
                report.AppendLine($"This computer's {boardName} has room for {room} link(s) on each edge: {here.Count} piece(s) are converted here ({ins.Count} in, {outs} out)" +
                                  (r.Left > 0 ? $"; {r.Left} are left for other computers" : "") +
                                  (r.TooBig > 0 ? $", {r.TooBig} of them too big for this board" : "") +
                                  (idle > 0 ? $"; {idle} drive nothing and stay as they are" : "") + ".");
                var chosen = new HashSet<ICommand>(here.SelectMany(p => p.Logic));
                logic = logic.Where(chosen.Contains).ToList();
                watched = watched.Where(kv => chosen.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            }

            // The edges: blocks feeding the logic (ports in) and blocks it drives (ports out).
            var logicSet = new HashSet<ICommand>(logic);
            var feeders = logic.Where(c => !watched.ContainsKey(c)).SelectMany(Preds).Where(p => !logicSet.Contains(p)).Distinct().ToList();
            var driven = logic.SelectMany(Targets).Where(t => !logicSet.Contains(t)).Distinct().ToList();

            var g = new Graphs.Graph();
            var id = 1;
            var nodeOf = new Dictionary<ICommand, int>();
            var usedIn = new HashSet<string>();
            var usedOut = new HashSet<string>();
            var refit = new StringBuilder();
            refit.AppendLine($"# which block goes in which port when {ship.EntityName}'s logic is refitted onto a computer (LogicConverter)");
            Graphs.Node Add(string type, float x, float y)
            {
                var n = new Graphs.Node { Id = id++, Type = Graphs.Types[type], X = x, Y = y, Placed = true };
                g.Nodes[n.Id] = n;
                return n;
            }

            // Depth: how many logic steps from the edge, for the layout (columns left to right).
            var depth = new Dictionary<ICommand, int>();
            int Depth(ICommand c, int guard = 0)
            {
                if (depth.TryGetValue(c, out var d)) return d;
                if (!logicSet.Contains(c) || guard > 200) return 0;
                depth[c] = 1;
                var deepest = Preds(c).Select(p => Depth(p, guard + 1)).DefaultIfEmpty(0).Max();
                return depth[c] = deepest + 1;
            }
            foreach (var c in logic) Depth(c);
            var maxDepth = logic.Select(c => depth[c]).DefaultIfEmpty(0).Max();
            // Each column stacks its nodes by their real height (a title, a row per port pair, a row per setting).
            var nextY = new Dictionary<int, float>();
            (float x, float y) Spot(int column, int rows)
            {
                nextY.TryGetValue(column, out var y);
                nextY[column] = y + 42 + 22 * rows + 20;
                return (column * 240f, y);
            }

            foreach (var f in feeders)
            {
                var name = PortName(f, usedIn);
                var (x, y) = Spot(0, 2);
                var n = Add("port in", x, y);
                n.Settings["port"] = name;
                nodeOf[f] = n.Id;
                refit.AppendLine($"in\t{name}\t{Lua.KeyOf(f)}");
                r.Inputs++;
            }
            // A port in for each readout an event gate watches (two gates on the same readout share it).
            var readouts = new Dictionary<(ICommand, string), int>();
            foreach (var w in watched.Values)
            {
                if (readouts.ContainsKey((w.source, w.readout))) continue;
                var name = PortName(w.source, usedIn, w.readout);
                var (x, y) = Spot(0, 2);
                var n = Add("port in", x, y);
                n.Settings["port"] = name;
                readouts[(w.source, w.readout)] = n.Id;
                refit.AppendLine($"in\t{name}\t{Lua.KeyOf(w.source)}\t{w.readout}");
                r.Inputs++;
            }
            foreach (var c in logic.OrderBy(c => depth[c]))
            {
                var (x, y) = Spot(depth[c], c is CommandLogic ? Math.Max(1, Math.Min(Graphs.MaxLuaPorts, Preds(c).Count)) + 2 : 3);
                Graphs.Node n;
                if (c is CommandLogic gate)
                {
                    n = Add("gate", x, y);
                    n.Settings["op"] = GateOp(gate);
                    n.Settings["inputs"] = Math.Max(1, Math.Min(Graphs.MaxLuaPorts, Preds(c).Count)).ToString();
                    r.Gates++;
                }
                else if (c is CommandEventGate eventGate)
                {
                    // The game compares a value or percentage and passes that on as it is; only a signal is inverted
                    // or turned into pulses (CommandEventGate.OnStateChanged).
                    var save = gateSave(eventGate);
                    var w = watched[c];
                    n = Add("event gate", x, y);
                    if (w.value)
                    {
                        n.Settings["check"] = save.comparator == 0 ? ">" : save.comparator == 1 ? "<" : save.comparator == 2 ? ">=" : "<=";
                        n.Settings["threshold"] = save.valueThreshold.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        n.Settings["signal"] = save.signalType == 1 ? "pulse" : save.signalType == 2 ? "rising" : save.signalType == 3 ? "falling" : "state";
                        if (save.signalType != 0) n.Settings["seconds"] = Mathf.Max(0.1f, save.pulseLength).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                        if (save.isInverted) n.Settings["inverted"] = "yes";
                    }
                    g.Wires.Add((readouts[(w.source, w.readout)], "out", n.Id, "in", 0));
                    r.Events++;
                }
                else if (c is CommandSequencerController sequencer)
                {
                    // Below half its input sends bound A, from half up bound B (ComputeNewState).
                    n = Add("sequencer", x, y);
                    n.Settings["off"] = sequencer.sequencerParams.boundA.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
                    n.Settings["on"] = sequencer.sequencerParams.boundB.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
                    r.Sequencers++;
                }
                else
                {
                    var d = (CommandDelay)c;
                    n = Add("delay", x, y);
                    n.Settings["mode"] = DelayMode(d);
                    n.Settings["seconds"] = DelaySeconds(d).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                    r.Delays++;
                }
                nodeOf[c] = n.Id;
                refit.AppendLine($"logic\t{n.Id}\t{Lua.KeyOf(c)}");
            }

            // A node's inputs from its predecessors; one input fed by several goes through a LATEST gate.
            void Feed(Graphs.Node to, string port, List<ICommand> from, float x, float y)
            {
                var sources = from.Where(nodeOf.ContainsKey).ToList();
                if (sources.Count == 0) return;
                if (sources.Count == 1) { g.Wires.Add((nodeOf[sources[0]], "out", to.Id, port, 0)); return; }
                var latest = Add("gate", x, y);
                latest.Settings["op"] = "LATEST";
                latest.Settings["inputs"] = Math.Min(Graphs.MaxLuaPorts, sources.Count).ToString();
                for (int k = 0; k < sources.Count && k < Graphs.MaxLuaPorts; k++) g.Wires.Add((nodeOf[sources[k]], "out", latest.Id, "in" + (k + 1), 0));
                g.Wires.Add((latest.Id, "out", to.Id, port, 0));
            }
            foreach (var c in logic)
            {
                var n = g.Nodes[nodeOf[c]];
                var preds = Preds(c);
                if (c is CommandEventGate) continue;   // wired to its readout above
                if (c is CommandLogic)
                    for (int k = 0; k < preds.Count && k < Graphs.MaxLuaPorts; k++)
                    {
                        if (nodeOf.TryGetValue(preds[k], out var from)) g.Wires.Add((from, "out", n.Id, "in" + (k + 1), 0));
                    }
                else Feed(n, "in", preds, n.X - 120, n.Y + 50);
            }
            var alsoDirect = new List<string>();
            // Blocks driven by the same signal (the same gates and timers) share one port out, as one game gate links
            // to many blocks: fewer links out for the board to carry.
            string Drivers(ICommand t) => string.Join(",", Preds(t).Where(logicSet.Contains).Select(p => nodeOf[p]).Distinct().OrderBy(i => i).Select(i => i.ToString()).ToArray());
            // RGB gates first: colour parts into a colour sequence, run by what drove the gate, out to the gate's lights.
            var inside = new HashSet<ICommand>();
            foreach (var gate in driven.Where(IsRgb).ToList())
            {
                if (!RgbOf(gate, out var data, out var lights)) continue;
                inside.Add(gate);
                var count = Math.Max(1, Math.Min(4, data.colorsNb));
                var (sx, sy) = Spot(maxDepth + 2, 7);
                var sequence = Add("colour sequence", sx, sy);
                sequence.Settings["colours"] = count.ToString();
                sequence.Settings["seconds"] = Mathf.Max(0.1f, data.duration).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                sequence.Settings["mode"] = data.IsLoop ? "loop" : "ping-pong";
                var colours = new[] { data.color1, data.color2, data.color3, data.color4 };
                for (int k = 0; k < count; k++)
                {
                    var (cx, cy) = Spot(maxDepth + 1, 2);
                    var picker = Add("colour", cx, cy);
                    picker.Settings["preset"] = "custom";
                    picker.Settings["hex"] = Hex(colours[k]);
                    g.Wires.Add((picker.Id, "colour", sequence.Id, "c" + (k + 1), 0));
                }
                Feed(sequence, "run", Preds(gate).Where(logicSet.Contains).ToList(), sx - 120, sy + 50);
                var name = PortName(lights[0], usedOut);
                var (ox, oy) = Spot(maxDepth + 3, 2);
                var port = Add("port out", ox, oy);
                port.Settings["port"] = name;
                g.Wires.Add((sequence.Id, "colour", port.Id, "in", 0));
                refit.AppendLine($"logic\t{sequence.Id}\t{Lua.KeyOf(gate)}");
                foreach (var light in lights)
                {
                    refit.AppendLine($"out\t{name}\t{Lua.KeyOf(light)}");
                    r.Outputs++;
                }
                r.OutLinks++;
                r.Rgb++;
            }
            foreach (var group in driven.Where(t => !inside.Contains(t)).GroupBy(Drivers))
            {
                var first = group.First();
                var name = PortName(first, usedOut);
                var (x, y) = Spot(maxDepth + 1, Preds(first).Count(logicSet.Contains) > 1 ? 6 : 2);
                var n = Add("port out", x, y);
                n.Settings["port"] = name;
                Feed(n, "in", Preds(first).Where(logicSet.Contains).ToList(), x - 120, y + 50);
                r.OutLinks++;
                foreach (var t in group)
                {
                    refit.AppendLine($"out\t{name}\t{Lua.KeyOf(t)}");
                    r.Outputs++;
                    var direct = Preds(t).Where(p => !logicSet.Contains(p)).ToList();
                    if (direct.Count > 0) alsoDirect.Add($"{Lua.Describe(t)} is also linked straight from {string.Join(", ", direct.Select(Lua.Describe).ToArray())}");
                }
            }

            // Blocks also fed straight by blocks outside the logic: those links stay; the same line repeated is counted once.
            foreach (var line in alsoDirect.GroupBy(x => x))
                report.AppendLine($"- {line.Key}{(line.Count() > 1 ? $" (x{line.Count()})" : "")}; those links stay as they are.");
            var kept = all.Where(c => (c is CommandEventGate || c is CommandSequencerController) && !whole.Contains(c)).ToList();
            var keptLinked = kept.Where(c => feeders.Contains(c) || driven.Contains(c)).ToList();
            report.AppendLine($"Converted: {r.Gates} gate(s), {r.Delays} timer gate(s), {r.Events} event gate(s) and {r.Sequencers} sequencer(s) into parts; {r.Inputs} link(s) in feed it, " +
                              $"and it drives {r.Outputs} block(s) through {r.OutLinks} link(s) out (blocks on the same signal share one).");
            if (r.Rgb > 0)
                report.AppendLine($"RGB gates: {r.Rgb} became colour parts in a colour sequence; their lights link straight to the computer. The refit can't compare colours, so those links out are not tested.");
            if (r.Sequencers > 0)
                report.AppendLine($"Sequencers: {r.Sequencers} became sequencer parts with the same two values. What they drove now glides to those values from a link out.");
            if (r.Events > 0)
                report.AppendLine($"Event gates: {r.Events} now read their block's readout through {readouts.Count} link(s) in. The refit can only check them at the value their block has at the time.");
            if (kept.Count > 0)
            {
                var yoke = kept.OfType<CommandEventGate>().Count(c => Preds(c).Any(p => p is CommandYoke));
                report.AppendLine($"Kept as game blocks: {kept.Count(c => c is CommandEventGate)} event gate(s)" +
                                  (yoke > 0 ? $" ({yoke} on a yoke: fire groups and HUD entries)" : "") +
                                  $", {kept.Count(c => c is CommandSequencerController)} sequencer(s)" +
                                  (keptLinked.Count > 0 ? $"; {keptLinked.Count} of them talk to the converted logic through ports." : "."));
            }
            if (logic.Any(c => c is CommandDelay || c is CommandEventGate)) report.AppendLine("Timing: the circuit runs every 0.1 s (its rate), so timers and chains settle to the nearest tick; the game's logic reacts within a frame.");
            if (logic.Count == 0)
                report.AppendLine(whole.Count == 0 ? "Nothing to convert: no logic gates, timer gates or event gates watching a block on this ship."
                                                   : "Nothing converted: no piece of this ship's logic fits this board's edges. A bigger board takes more links.");

            // The logic as one program in a memory unit (Programs.cs): a ship's gates and timers are far too many
            // to stand on a board as parts. Where it can't be packed, the flat circuit is kept as before.
            if (logic.Count > 0 && Core.BoardLimit)
            {
                if (Graphs.PackProgram(g, r.Name, $"{(fitted ? "part of " : "")}the logic of {ship.EntityName}: {r.Gates} gate(s), {r.Delays} timer gate(s) and {r.Events} event gate(s), converted from the ship's own blocks", out var why))
                    report.AppendLine($"Packed as a program, \"{r.Name}\": it stands on the board as one part in a memory unit. Double-click it to see inside.");
                else report.AppendLine($"Not packed as a program ({why}); the logic stands on the board as parts.");
            }
            r.Graph = Graphs.Write(g, r.Name);
            r.Refit = refit.ToString();
            r.Report = report.ToString();
            return r;
        }

        // Converts and writes the files; returns the report (and the graph's path).
        public static string ConvertAndSave(ParentEntity ship, out string graphPath, LuaComputer board = null)
        {
            graphPath = null;
            if (ship == null) return "no ship";
            var wait = NotReady(ship);
            if (wait != null) return wait;
            var r = Convert(ship, board);
            if (r.Parts == 0) return r.Report;
            var name = new string(r.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray()).Trim();
            Directory.CreateDirectory(Lua.ScriptsDir);
            graphPath = Path.Combine(Lua.ScriptsDir, name + ".circuit");
            File.WriteAllText(graphPath, r.Graph);
            File.WriteAllText(Path.Combine(Lua.ScriptsDir, name + ".refit"), r.Refit);
            File.WriteAllText(Path.Combine(Lua.ScriptsDir, name + " report.txt"), r.Report);
            return r.Report + $"Written: scripts\\{name}.circuit (and .refit, report.txt). Nothing on the ship was changed.";
        }

        // ---- For DevBridge ----

        // Ships near the player with logic, and how much.
        public static string Survey() =>
            string.Join("\n", CommandManager.commands.Datas.OfType<ICommand>()
                .Where(c => c is Command && c.brickCoord.entity?.Parent != null && (Convertible(c) || c is CommandEventGate || c is CommandSequencerController))
                .GroupBy(c => c.brickCoord.entity.Parent)
                .Select(grp => $"{grp.Key.EntityName}: {grp.Count(c => c is CommandLogic)} gates, {grp.Count(c => c is CommandDelay)} timers, " +
                               $"{grp.Count(c => c is CommandEventGate)} event gates, {grp.Count(c => c is CommandSequencerController)} sequencers")
                .ToArray());

        // Where a ship's gates and timers link to and from, by kind of block, to see what the converter counts as an edge.
        public static string Edges(string shipName)
        {
            var ship = CommandManager.commands.Datas.OfType<ICommand>().Select(c => c.brickCoord.entity?.Parent)
                .FirstOrDefault(p => p != null && p.EntityName == shipName);
            if (ship == null) return "no ship named " + shipName;
            var logic = CommandManager.commands.Datas.OfType<ICommand>()
                .Where(c => c is Command && c.brickCoord.entity?.Parent == ship && Convertible(c)).ToList();
            var logicSet = new HashSet<ICommand>(logic);
            string Kind(ICommand c)
            {
                if (c == null) return "(no block)";
                var where = c.brickCoord.entity?.Parent == ship ? "" : $" on {c.brickCoord.entity?.Parent?.EntityName ?? "nothing"}";
                return (logicSet.Contains(c) ? "logic" : c.GetType().Name) + where;
            }
            var outs = new Dictionary<string, int>();
            var ins = new Dictionary<string, int>();
            void Count(Dictionary<string, int> d, string k) { d.TryGetValue(k, out var n); d[k] = n + 1; }
            foreach (var c in logic)
            {
                if (c is ICommandLinkSource s) foreach (var i in s.targets.Items) Count(outs, Kind(i.Command));
                foreach (var i in c.predecessors.Items) Count(ins, Kind(i.Command));
            }
            string List(Dictionary<string, int> d) => string.Join("\n", d.OrderByDescending(x => x.Value).Select(x => $"  {x.Value} x {x.Key}").ToArray());
            var sources = logic.Count(c => c is ICommandLinkSource);
            return $"{ship.EntityName}: {logic.Count} gates and timers ({sources} can link out)\nlinks out to:\n{List(outs)}\nlinks in from:\n{List(ins)}";
        }

        // A ship's event gates: what each watches and its value now, its settings, and the state it holds.
static List<string> Sent(CommandEventGate e)
        {
            var list = new List<string>();
            foreach (var i in e.targets.Items) if (i.Command != null) list.Add($"{Lua.Describe(i.Command)} {Lua.KeyOf(i.Command)} at {i.Command.State:0.##}");
            return list;
        }

        public static string EventGates(string shipName)
        {
            var lines = new List<string>();
            foreach (var e in CommandManager.commands.Datas.OfType<CommandEventGate>().Where(c => c.brickCoord.entity?.Parent?.EntityName == shipName))
            {
                var save = gateSave(e);
                var packs = Packable(e, e.brickCoord.entity.Parent, out var source, out var readout, out var value);
                lines.Add($"{Lua.KeyOf(e)}: watches {Lua.Describe(source)} {(source == null ? "" : Lua.KeyOf(source))} {readout ?? "?"}" +
                          $" = {(readout == null ? "?" : (Lua.Read(source, readout) ?? double.NaN).ToString("0.###"))}, event {save.eventSelected}, " +
                          $"{(value ? $"check {save.comparator} against {save.valueThreshold:0.###}" : $"signal {save.signalType}, pulse {save.pulseLength:0.##} s, inverted {save.isInverted}")}, " +
                          $"state {e.State:0.##}, {(packs ? "packs" : "stays a block")}; sends to " +
                          string.Join(", ", Sent(e).ToArray()));
            }
            return string.Join("\n", lines.ToArray());
        }

        public static string ConvertShip(string shipName)
        {
            var ship = CommandManager.commands.Datas.OfType<ICommand>().Select(c => c.brickCoord.entity?.Parent)
                .FirstOrDefault(p => p != null && p.EntityName == shipName);
            return ship == null ? "no ship named " + shipName : ConvertAndSave(ship, out _);
        }

        // For DevBridge: what a ship's first Lua Computer would take, as the editor's button does it.
        public static string ConvertFor(string shipName)
        {
            var c = CommandManager.commands.Datas.OfType<LuaComputer>().FirstOrDefault(x => x.brickCoord.entity?.Parent?.EntityName == shipName);
            return c == null ? "no Lua Computer on " + shipName : ConvertAndSave(c.brickCoord.entity.Parent, out _, c);
        }

        // For DevBridge: every separate piece of a ship's logic, biggest first: links in, links out, parts.
        public static string PiecesOf(string shipName)
        {
            var ship = CommandManager.commands.Datas.OfType<ICommand>().Select(c => c.brickCoord.entity?.Parent)
                .FirstOrDefault(p => p != null && p.EntityName == shipName);
            if (ship == null) return "no ship named " + shipName;
            var all = CommandManager.commands.Datas.OfType<LuaComputer>().FirstOrDefault(x => x.brickCoord.entity?.Parent == ship);
            return Convert(ship, all).Report;
        }
    }
}
