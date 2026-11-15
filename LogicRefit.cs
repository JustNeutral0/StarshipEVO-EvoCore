using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using VoxelEngine;

namespace EvoCore
{
    // Step 2 of the logic converter: refits a ship's logic onto one of its Lua Computers, and back. A computer takes
    // as many separate pieces of the logic as its board has room for (LogicConverter.Convert); the rest is for the
    // ship's other computers, each with an undo record of its own.
    //  - Converts the ship's logic again (so it matches the links as they are now), saves an undo record, then
    //    self-tests the graph against the old logic before switching over (see "Refit with a self-test" below): if
    //    every output matches, the old gates and timers are deleted; otherwise they stay, unlinked. Whatever the game
    //    refuses (a block that both feeds and is driven by the logic: the game allows no loops) is reported.
    //  - Undo puts every original link back, removes the computer's new links and restores its program and ports.
    // Links go through the game's own CommandCommon.LinkToCommand, which toggles a link (and marks the ship for
    // saving), so every call checks first whether the link is there.
    // The undo record: scripts\<ship> logic <computer>.undo (tab separated: computer, program kind and text and ports as base64,
    // then "link from to" for each original link and "added from to" for each new one; blocks by Lua.KeyOf).
    public static class LogicRefit
    {
        static string UndoPath(LuaComputer computer)
        {
            var ship = computer.brickCoord.entity.Parent;
            var name = new string((ship.EntityName ?? "ship").Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray()).Trim();
            return Path.Combine(Lua.ScriptsDir, $"{name} logic {Lua.KeyOf(computer).Replace('.', '-')}.undo");
        }

        public static bool CanUndo(LuaComputer computer) => computer?.brickCoord.entity?.Parent != null && File.Exists(UndoPath(computer));

        // A ship's blocks by key: its commands, and whatever they are linked to or from. A glow tile is a link
        // target the game keeps outside its list of commands, so it is only found through a link (2026-11-14: a
        // refit called two glow tiles "gone", and its undo couldn't give them their links back).
        static Dictionary<string, ICommand> Blocks(ParentEntity ship)
        {
            var own = CommandManager.commands.Datas.OfType<ICommand>().Where(c => c is Command && c.brickCoord.entity?.Parent == ship).ToList();
            var found = new Dictionary<string, ICommand>();
            var queue = new Queue<ICommand>();
            void Note(ICommand c)
            {
                if (c == null || c.brickCoord.entity?.Parent != ship) return;
                var key = Lua.KeyOf(c);
                if (key == "" || found.ContainsKey(key)) return;
                found[key] = c;
                queue.Enqueue(c);
            }
            foreach (var c in own) Note(c);
            // Onwards through what was found: an RGB gate is such a block too, and its lights are only reached through it.
            while (queue.Count > 0)
            {
                var c = queue.Dequeue();
                if (c is ICommandLinkSource s) foreach (var i in s.targets.Items) Note(i.Command);
                foreach (var i in c.predecessors.Items) Note(i.Command);
            }
            return found;
        }

        // A glow tile's command is a copy of its data, made afresh each time it's asked for (BrickCommandData.GetCommand),
        // so one held since before a link changed still carries the old links. Every link is made on a fresh one.
        static ICommand Fresh(ICommand c)
        {
            try { return c.brickCoord.Command ?? c; } catch { return c; }
        }

        static bool Linked(ICommand from, ICommand to) => Fresh(from) is ICommandLinkSource s && s.targets.Contains(Fresh(to));

        static bool Link(ICommand from, ICommand to)
        {
            from = Fresh(from); to = Fresh(to);
            if (Linked(from, to)) return true;
            // The game's own loop check misses loops among links made in the same frame (LinkLoops.cs).
            if (LinkLoops.Closes(from, to)) return false;
            if (!(from is ICommandLinkSource s)) return false;
            // A ship computer says no to every link out (the game lets it into an Event Gate by an exception of
            // its own), so it isn't asked: into a Lua Computer it is the helm link, and how converted logic reads
            // the ship's own readouts (hull integrity on Fenrir M2-Elkhound, 2026-11-14).
            var helm = from is ComputerBaseVehicle && to is LuaComputer && from.brickCoord.entity?.Parent == to.brickCoord.entity?.Parent;
            if (!helm && !CommandCommon.CanLinkToCommand(s, to)) return false;
            CommandCommon.LinkToCommand(s, to, onLoad: false, onInit: false);
            return Linked(from, to);
        }

        static void Unlink(ICommand from, ICommand to)
        {
            from = Fresh(from); to = Fresh(to);
            if (Linked(from, to)) CommandCommon.LinkToCommand((ICommandLinkSource)from, to, onLoad: false, onInit: false);
        }

        // Which value each event gate watches. Linking a block an event gate watches to anything new (the computer)
        // makes the game choose the gate's watched value afresh, and its choosing loses event 0 (a piston's
        // extension in metres comes back as its percentage: CommandEventGate.SetFirstValidId). So a refit and an
        // undo note every gate's choice first and put it back afterwards.
        static readonly System.Reflection.MethodInfo setStateData = HarmonyLib.AccessTools.Method(typeof(CommandEventGate), "SetStateData");

        // The game makes that choice a frame or more after the link, so the gates are also watched for a while.
        static Dictionary<CommandEventGate, int> guarded;
        static float guardUntil;

        static void Guard(Dictionary<CommandEventGate, int> events)
        {
            KeepWatching(events);
            if (events.Count == 0) return;
            guarded = events;
            guardUntil = UnityEngine.Time.time + 3f;
        }

        static void KeepWatching(Dictionary<CommandEventGate, int> events)
        {
            foreach (var pair in events)
            {
                try
                {
                    if (pair.Key.brickCoord.entity == null) continue;
                    ref var save = ref LogicConverter.gateSave(pair.Key);
                    if (save.eventSelected == pair.Value) continue;
                    save.eventSelected = pair.Value;
                    setStateData.Invoke(pair.Key, null);
                }
                catch (Exception e) { Core.Log.Warning("Refit: an event gate's watched value couldn't be put back: " + e.Message); }
            }
        }

        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? ""));
        static string FromB64(string s) => Encoding.UTF8.GetString(Convert.FromBase64String(s));

        // ---- Refit with a self-test ----
        // Prepare: cut the old logic's links to the blocks it drove (nothing real moves from here on), link the input
        // blocks into the computer as well (the old gates keep theirs, so both see the same inputs), put the graph on
        // the computer. Test (Update, a few seconds): feed both the same input patterns by setting the input blocks'
        // states, let timers settle, and compare what each old chain and the graph would send to every output. Finish:
        // put the input blocks back, link the computer to the outputs, and either delete the old gates and timers (every
        // output matched: permanent) or keep them unlinked and report what differed (Undo still works).

        class Test
        {
            public LuaComputer Computer;
            public ParentEntity Ship;
            public LogicConverter.Result Result;
            public List<string[]> Plan;
            public Dictionary<string, ICommand> Blocks;
            public List<ICommand> Logic = new List<ICommand>();
            public List<(ICommand block, string port)> Inputs = new List<(ICommand, string)>();          // feeding both, testable
            public List<ICommand> Watched = new List<ICommand>();   // blocks whose readout an event gate reads: linked in, never driven by the test
            public List<(ICommand block, string port, List<ICommand> drivers, string wire)> Outputs = new List<(ICommand, string, List<ICommand>, string)>();
            public List<string> Untestable = new List<string>(), Differences = new List<string>(), Notes = new List<string>();
            public int Colours;   // links out carrying a colour: nothing steady to compare, and not held against the test
            // Piece by piece (2026-11-14: "keep ones that didnt and log them for why"): the pieces whose test came
            // through clean are removed; the rest go back to being the ship's own logic, each with its reasons.
            public List<(ICommand from, ICommand to)> Original = new List<(ICommand, ICommand)>();
            public List<(ICommand from, ICommand to)> AddedLinks = new List<(ICommand, ICommand)>();
            public Dictionary<string, string> Piece = new Dictionary<string, string>();                    // logic block key -> its piece
            public Dictionary<string, List<string>> Issues = new Dictionary<string, List<string>>();       // piece -> why it stays
            public List<string> Global = new List<string>();                                               // reasons that hold every piece back
            public HashSet<string> Compared = new HashSet<string>(), ColourPieces = new HashSet<string>();
            public Dictionary<string, List<ICommand>> DriversOf = new Dictionary<string, List<ICommand>>(); // driven block key -> the logic driving it
            public Dictionary<ICommand, float> Real = new Dictionary<ICommand, float>();
            public List<float[]> Cases = new List<float[]>();
            public int Case = -1, Checked;
            public float Settle, Next, GiveUp;
            public StringBuilder Added = new StringBuilder();
            public int OldLinks;
            public Dictionary<CommandEventGate, int> Events = new Dictionary<CommandEventGate, int>();   // every event gate's watched value, as it was
        }

        static Test test;

        // A reason one or more pieces can't be removed, noted against the pieces these logic blocks belong to (or, with
        // none known, against the whole refit).
        static void Blame(Test t, IEnumerable<ICommand> logic, string why)
        {
            var pieces = (logic ?? new ICommand[0]).Select(b => t.Piece.TryGetValue(Lua.KeyOf(b), out var p) ? p : null).Where(p => p != null).Distinct().ToList();
            if (pieces.Count == 0) { if (!t.Global.Contains(why)) t.Global.Add(why); return; }
            foreach (var p in pieces)
            {
                if (!t.Issues.TryGetValue(p, out var list)) t.Issues[p] = list = new List<string>();
                if (!list.Contains(why)) list.Add(why);
            }
        }

        // Written to the undo record as each link is made, not at the end: a refit that never finished (the game
        // quit or crashed during the test) left links into the computer that no record knew of (2026-11-14: about
        // fifty on Fenrir M2-Elkhound's computer).
        static void NoteAdded(Test t, ICommand from, ICommand to)
        {
            t.AddedLinks.Add((from, to));
            try { File.AppendAllText(UndoPath(t.Computer), $"added\t{Lua.KeyOf(from)}\t{Lua.KeyOf(to)}\n"); }
            catch (Exception e) { Core.Log.Warning("Refit: couldn't note a link in the undo record: " + e.Message); }
        }
        public static int MaxLogic = 100, MaxOutputs = 64;
        public static bool Testing => test != null;
        static string lastResult = "";
        public static string LastResult => lastResult;

        public static string Refit(LuaComputer computer)
        {
            var ship = computer?.brickCoord.entity?.Parent;
            if (ship == null) return "no computer";
            if (test != null) return "a refit test is already running";
            if (CanUndo(computer)) return "This computer already has a refit; undo it first.";
            var wait = LogicConverter.NotReady(ship);
            if (wait != null) return wait;
            var r = LogicConverter.Convert(ship, computer);
            if (r.Parts == 0) return r.Report;
            // Without blocks on both edges there's nothing to test, and refitting would only disconnect the ship's logic.
            if (r.Inputs == 0 || r.Outputs == 0)
                return $"Not refitting {ship.EntityName}: the converter found {r.Inputs} block(s) feeding its logic and {r.Outputs} it drives, " +
                       "so the result couldn't be tested. Nothing was changed.\n" + r.Report;
            // Refitting Fenrir M2-Elkhound (359 gates and timers, 835 outputs) crashed the game natively right after the
            // computer took over, without a managed error. Until that's understood, big refits are refused.
            if (r.Parts > MaxLogic || r.Outputs > MaxOutputs)
                return $"Not refitting {ship.EntityName}: {r.Parts} gates and timers and {r.Outputs} outputs is more than a refit " +
                       $"handles safely yet (up to {MaxLogic} and {MaxOutputs}). Nothing was changed; the converted circuit is in scripts.";
            var t = new Test { Computer = computer, Ship = ship, Result = r, Blocks = Blocks(ship) };
            t.Plan = r.Refit.Split('\n').Select(l => l.TrimEnd('\r').Split('\t')).Where(w => w.Length >= 3).ToList();
            t.Logic = t.Plan.Where(w => w[0] == "logic").Select(w => t.Blocks.TryGetValue(w[2], out var b) ? b : null).Where(b => b != null).ToList();
            var logicSet = new HashSet<ICommand>(t.Logic);

            // Every link into or out of the converted logic, as it is now (the undo record, written before any change).
            var original = new List<(ICommand from, ICommand to)>();
            foreach (var b in t.Blocks.Values)
                if (b is ICommandLinkSource s)
                    foreach (var item in s.targets.Items)
                        if (item.Command != null && (logicSet.Contains(b) || logicSet.Contains(item.Command)) && item.Command.brickCoord.entity?.Parent == ship)
                            original.Add((b, item.Command));
            t.OldLinks = original.Count;
            t.Original = original;
            // The separate pieces among the converted logic: blocks linked to each other, or driving the same block.
            var pieceRoot = t.Logic.Select(Lua.KeyOf).Distinct().ToDictionary(k => k, k => k);
            string PieceRoot(string k) { while (pieceRoot[k] != k) k = pieceRoot[k] = pieceRoot[pieceRoot[k]]; return k; }
            var sharedDrivers = new Dictionary<string, List<string>>();
            foreach (var (from, to) in original)
            {
                string fromKey = Lua.KeyOf(from), toKey = Lua.KeyOf(to);
                if (!pieceRoot.ContainsKey(fromKey)) continue;
                if (pieceRoot.ContainsKey(toKey)) pieceRoot[PieceRoot(fromKey)] = PieceRoot(toKey);
                else { if (!sharedDrivers.TryGetValue(toKey, out var same)) sharedDrivers[toKey] = same = new List<string>(); same.Add(fromKey); }
            }
            foreach (var same in sharedDrivers.Values) for (int k = 1; k < same.Count; k++) pieceRoot[PieceRoot(same[k])] = PieceRoot(same[0]);
            foreach (var k in pieceRoot.Keys.ToList()) t.Piece[k] = PieceRoot(k);
            List<ICommand> Fed(ICommand block) => original.Where(x => x.from == block && logicSet.Contains(x.to)).Select(x => x.to).ToList();
            var record = new StringBuilder();
            record.AppendLine($"computer\t{Lua.KeyOf(computer)}\t{computer.ProgramKind}\t{(computer.Program == null ? "-" : B64(computer.Program))}\t{(computer.PortMap == null ? "-" : B64(computer.PortMap))}");
            foreach (var (from, to) in original) record.AppendLine($"link\t{Lua.KeyOf(from)}\t{Lua.KeyOf(to)}");
            foreach (var gate in t.Blocks.Values.OfType<CommandEventGate>())
            {
                t.Events[gate] = LogicConverter.gateSave(gate).eventSelected;
                record.AppendLine($"event\t{Lua.KeyOf(gate)}\t{t.Events[gate]}");
            }
            File.WriteAllText(UndoPath(computer), record.ToString());

            // The old logic drives nothing from here on: cut its links to the blocks it drove.
            var drivenKeys = new HashSet<string>(t.Plan.Where(w => w[0] == "out").Select(w => w[2]));
            foreach (var (from, to) in original) if (logicSet.Contains(from) && drivenKeys.Contains(Lua.KeyOf(to))) Unlink(from, to);
            computer.SetPorts(null);
            computer.SetProgram("graph", r.Graph);

            // Inputs: linked into the computer too. A block that allows only one link out can't feed both: it moves to
            // the computer and the outputs it reaches can't be tested.
            foreach (var w in t.Plan.Where(w => w[0] == "in"))
            {
                if (!t.Blocks.TryGetValue(w[2], out var b)) { t.Notes.Add($"input {w[1]}: its block is gone"); Blame(t, null, $"input {w[1]}: its block is gone"); continue; }
                // An event gate's block: the port reads its readout. The test can't set a piston's extension, and
                // setting such a block's state would move it, so it is linked in and left alone.
                if (w.Length > 3 && w[3] != "")
                {
                    if (!Link(b, computer))
                    {
                        t.Notes.Add($"input {w[1]} ({Lua.Describe(b)}): the game wouldn't link it into the computer");
                        Blame(t, Fed(b), $"{Lua.Describe(b)} ({w[1]}): the game wouldn't link it into the computer");
                        continue;
                    }
                    NoteAdded(t, b, computer);
                    Lua.AssignIn(computer, w[1], b, w[3]);
                    if (!t.Watched.Contains(b)) t.Watched.Add(b);
                    continue;
                }
                if (Link(b, computer)) { t.Inputs.Add((b, w[1])); }
                else
                {
                    foreach (var (from, to) in original.Where(x => x.from == b && !(x.to is CommandEventGate))) Unlink(from, to);
                    if (Link(b, computer))
                    {
                        t.Untestable.Add($"input {w[1]} ({Lua.Describe(b)}) can't feed the old logic and the computer at once");
                        Blame(t, Fed(b), $"{Lua.Describe(b)} ({w[1]}) can link to only one thing, so it couldn't feed the old logic and the computer at once: nothing it reaches could be compared");
                    }
                    else
                    {
                        t.Notes.Add($"input {w[1]} ({Lua.Describe(b)}): the game wouldn't link it into the computer");
                        Blame(t, Fed(b), $"{Lua.Describe(b)} ({w[1]}): the game wouldn't link it into the computer");
                        continue;
                    }
                }
                NoteAdded(t, b, computer);
                Lua.AssignIn(computer, w[1], b, "state");
            }

            Guard(t.Events);

            // Outputs: what the graph would send is the wire into its port out node; what the old logic would send is
            // the state of the gate or timer that drove the block. Outputs fed by repeat or toggle timers pulse, so
            // there's no steady value to compare.
            var graph = Graphs.Parse(r.Graph);
            var preds = new Dictionary<ICommand, List<ICommand>>();
            foreach (var (from, to) in original) { if (!preds.TryGetValue(to, out var l)) preds[to] = l = new List<ICommand>(); l.Add(from); }
            bool Pulses(ICommand c, HashSet<ICommand> seen)
            {
                if (!seen.Add(c) || !logicSet.Contains(c)) return false;
                if (c is CommandDelay d && d.CurrentRepeatMode != CommandDelay.RepeatMode.None) return true;
                return preds.TryGetValue(c, out var l) && l.Any(p => Pulses(p, seen));
            }
            foreach (var w in t.Plan.Where(w => w[0] == "out"))
            {
                if (!t.Blocks.TryGetValue(w[2], out var b)) { t.Notes.Add($"output {w[1]}: its block is gone"); Blame(t, null, $"output {w[1]}: its block is gone"); continue; }
                var node = graph.Nodes.Values.FirstOrDefault(n => n.Type.Name == "port out" && n.Settings.TryGetValue("port", out var p) && p == w[1]);
                var wire = node == null ? null : graph.Wires.Where(x => x.toNode == node.Id).Select(x => $"{x.fromNode}.{x.fromPort}").FirstOrDefault();
                var drivers = preds.TryGetValue(b, out var l) ? l.Where(logicSet.Contains).ToList() : new List<ICommand>();
                // A colour (an RGB gate's lights): the old gate's state is on or off, the circuit's value a colour.
                t.DriversOf[w[2]] = drivers;
                if (node != null && Graphs.ColourInto(graph, node, "in"))
                {
                    t.Colours++;
                    foreach (var d in drivers) if (t.Piece.TryGetValue(Lua.KeyOf(d), out var piece)) t.ColourPieces.Add(piece);
                    continue;
                }
                if (wire == null || drivers.Count == 0)
                {
                    t.Untestable.Add($"output {w[1]}: no wire to compare");
                    Blame(t, drivers, $"{Lua.Describe(b)} ({w[1]}): nothing in the circuit to compare it with");
                    continue;
                }
                if (drivers.Any(d => Pulses(d, new HashSet<ICommand>())))
                {
                    t.Untestable.Add($"output {w[1]} ({Lua.Describe(b)}) is driven by a repeating timer (pulses, no steady value)");
                    Blame(t, drivers, $"{Lua.Describe(b)} ({w[1]}) is driven by a repeating timer: it pulses, so there is no steady value to compare");
                    continue;
                }
                t.Outputs.Add((b, w[1], drivers, wire));
            }

            // The cases: every combination for up to 4 inputs, else 12 spread-out ones; the all-off case first.
            var n = t.Inputs.Count;
            if (n <= 4) for (int k = 0; k < (1 << n); k++) t.Cases.Add(Enumerable.Range(0, n).Select(i => (float)((k ^ (k >> 1)) >> i & 1)).ToArray());
            else
            {
                var rng = new Random(n * 7919 + t.Outputs.Count);
                t.Cases.Add(new float[n]);
                for (int k = 0; k < 11; k++) t.Cases.Add(Enumerable.Range(0, n).Select(_ => (float)rng.Next(2)).ToArray());
            }
            foreach (var (b, _) in t.Inputs) t.Real[b] = b.State;
            var longest = t.Logic.OfType<CommandDelay>().Select(d => d.delay).DefaultIfEmpty(0f).Max();
            t.Settle = UnityEngine.Mathf.Clamp(2f * longest + 0.5f, 0.6f, 4f);
            Lua.RescanSoon();
            test = t;
            t.Next = UnityEngine.Time.time + 1.5f;                     // the graph needs a moment to start
            t.GiveUp = UnityEngine.Time.time + 30f + t.Cases.Count * t.Settle;
            if (t.Outputs.Count == 0 || (t.Inputs.Count == 0 && t.Watched.Count == 0)) t.Case = t.Cases.Count;   // nothing to test: finish next frame
            return $"Testing the refit of {ship.EntityName}: {t.Cases.Count} input case(s) x {t.Outputs.Count} output(s), about " +
                   $"{UnityEngine.Mathf.CeilToInt(1.5f + t.Cases.Count * t.Settle)} s. Nothing on the ship moves meanwhile.";
        }

        // Sets an input block's state and passes it to the old gates and timers it feeds, as the game would. Only to
        // those: anything else it's linked to (a door straight from the switch) must not move during the test.
        static void Feed(ICommand block, float value, HashSet<ICommand> logic)
        {
            block.State = value;
            try { ((Command)block).OnStateUpdated(onLoad: false); } catch { }
            if (block is ICommandLinkSource s)
            {
                var targets = new List<ICommand>();
                foreach (var i in s.targets.Items) if (i.Command != null) targets.Add(i.Command);
                foreach (var target in targets) if (logic.Contains(target)) target.Activate(false, Manager.Dependency.PlayerManager, value);
            }
        }

        // Every frame (from Lua.Update): steps the test, then finishes.
        internal static void Update()
        {
            if (guarded != null)
            {
                KeepWatching(guarded);
                if (UnityEngine.Time.time > guardUntil && test == null) guarded = null;
            }
            var t = test;
            if (t == null) return;
            try
            {
                if (t.Computer.brickCoord.entity == null) { test = null; lastResult = "The refit test stopped: the computer is gone."; return; }
                if (UnityEngine.Time.time < t.Next) return;
                if (t.Case >= 0 && t.Case < t.Cases.Count) Compare(t);
                t.Case++;
                if (t.Case < t.Cases.Count && UnityEngine.Time.time < t.GiveUp)
                {
                    var logic = new HashSet<ICommand>(t.Logic);
                    for (int i = 0; i < t.Inputs.Count; i++) Feed(t.Inputs[i].block, t.Cases[t.Case][i], logic);
                    // An old event gate only tells its gates when what it watches changes, and that can't be made to
                    // happen here; a gate behind it may hold a state from before the ship was loaded. So each one
                    // says again what it last sent (to the old logic only), as a change would.
                    foreach (var gate in t.Logic.OfType<CommandEventGate>())
                    {
                        var targets = new List<ICommand>();
                        foreach (var i in gate.targets.Items) if (i.Command != null && logic.Contains(i.Command)) targets.Add(i.Command);
                        foreach (var target in targets) target.Activate(false, Manager.Dependency.PlayerManager, gate.State);
                    }
                    t.Next = UnityEngine.Time.time + t.Settle;
                    return;
                }
                Finish(t);
            }
            catch (Exception e)
            {
                Core.Log.Error("Refit test failed: " + e);
                t.Differences.Add("the test itself failed: " + e.Message);
                Blame(t, null, "the test itself failed: " + e.Message);
                try { Finish(t); } catch { }
            }
        }

        static void Compare(Test t)
        {
            if (!Lua.Runs(t.Computer)) { t.Differences.Add($"case {t.Case + 1}: the circuit wasn't running"); Blame(t, null, "the circuit wasn't running during the test"); return; }
            var inputs = string.Join(", ", t.Inputs.Select((x, i) => $"{x.port}={t.Cases[t.Case][i]:0}").ToArray());
            foreach (var (block, port, drivers, wire) in t.Outputs)
            {
                var graph = Lua.GraphValue(t.Computer, wire) ?? double.NaN;
                // Several drivers: the block takes whichever reached it last, so any one of them counts.
                var match = drivers.Any(d => Math.Abs(d.State - graph) < 0.01);
                t.Checked++;
                if (match) { if (drivers.Count > 0 && t.Piece.TryGetValue(Lua.KeyOf(drivers[0]), out var piece)) t.Compared.Add(piece); }
                else Blame(t, drivers, $"{Lua.Describe(block)} ({port}) got a different value from the circuit than from the old logic");
                if (!match && t.Differences.Count < 12)
                    t.Differences.Add($"{port} ({Lua.Describe(block)}) with {inputs}: old logic {string.Join("/", drivers.Select(d => d.State.ToString("0.##")).ToArray())}, circuit {graph:0.##}");
            }
        }

        static void Finish(Test t)
        {
            test = null;
            var c = t.Computer;
            // The input blocks as they really are again.
            var logicSet = new HashSet<ICommand>(t.Logic);
            foreach (var kv in t.Real) Feed(kv.Key, kv.Value, logicSet);

            // The old logic hears nothing more; the computer drives the outputs.
            // Not the links into old event gates: relinking one (an Undo) makes the game pick its watched value
            // again, and a gate watching event 0 (a piston's extension) comes back watching something else
            // (CommandEventGate.SetFirstValidId). Left listening they do no harm: what they drove is cut.
            foreach (var (b, _) in t.Inputs)
                if (b is ICommandLinkSource s)
                {
                    var into = new List<ICommand>();
                    foreach (var i in s.targets.Items) if (i.Command != null && logicSet.Contains(i.Command) && !(i.Command is CommandEventGate)) into.Add(i.Command);
                    foreach (var target in into) Unlink(b, target);
                }
            // A block the logic both reads and drives (a switch a timer sets and a gate reads; CX-036 Hyperion,
            // 2026-11-14): the game allows no loop, so its link into the computer, there for the test, comes off
            // and its input port reads it back down the computer's link out (Ports.cs, TargetOf). The same for a
            // block linked in from before this refit (Fenrir M2-Elkhound's Rotator #87, left linked in by a
            // refit that crashed): a link in and a link out can't both stand.
            int outs = 0;
            foreach (var w in t.Plan.Where(w => w[0] == "out"))
            {
                if (!t.Blocks.TryGetValue(w[2], out var b)) continue;
                var both = Linked(b, c);
                if (both) Unlink(b, c);
                if (Link(c, b)) { NoteAdded(t, c, b); Lua.JoinOut(c, w[1], b); outs++; }
                else
                {
                    if (both) Link(b, c);
                    var why = c.predecessors.Contains(b) ? "it also feeds the computer, and the game allows no loops" : "it may take only one input";
                    t.Notes.Add($"output {w[1]} ({Lua.Describe(b)}): the game wouldn't link the computer to it ({why})");
                    Blame(t, t.DriversOf.TryGetValue(w[2], out var drivers) ? drivers : null, $"{Lua.Describe(b)} ({w[1]}): the game wouldn't link the computer to it ({why})");
                }
            }
            Guard(t.Events);
            Lua.RescanSoon();

            var report = new StringBuilder();
            report.Append($"Refitted {t.Ship.EntityName}{(t.Result.Left > 0 ? $" ({t.Result.Here} of its {t.Result.Pieces} pieces of logic; {t.Result.Left} left for other computers)" : "")}: {t.Result.Gates} gate(s), {t.Result.Delays} timer(s), {t.Result.Events} event gate(s) and {t.Result.Sequencers} sequencer(s) now run as a circuit on this computer; " +
                          $"{outs} of {t.Result.Outputs} block(s) linked through {t.Result.OutLinks} link(s) out. ");
            if (t.Colours > 0) report.Append($"{t.Colours} light(s) on colour links were not compared. ");
            // Piece by piece: a piece is clean when something it drives was compared and nothing was held against it.
            var pieces = t.Piece.Values.Distinct().ToList();
            foreach (var p in pieces)
                if (!t.Compared.Contains(p) && !t.Issues.ContainsKey(p))
                    t.Issues[p] = new List<string> { t.ColourPieces.Contains(p) ? "its links out carry a colour, which can't be compared with the old logic's on or off" : "none of its links out could be compared with the old logic" };
            var clean = t.Global.Count > 0 ? new List<string>() : pieces.Where(p => !t.Issues.ContainsKey(p)).ToList();
            var log = WriteLog(t, pieces, clean);
            if (clean.Count > 0 && clean.Count < pieces.Count)
            {
                Partial(t, pieces, clean, report, log);
                return;
            }
            var same = pieces.Count > 0 && clean.Count == pieces.Count;
            if (same)
            {
                // Every output matched: the old gates and timers go, and with them the way back.
                var builder = Manager.Dependency.PlayerManager.NetworkedBuilder;
                foreach (var b in t.Logic)
                    builder.LocalVoxelAction(new VoxelActionData { type = VoxelActionType.delete, brickData = b.brickCoord.brickData, entityID = b.brickCoord.entity.ID });
                var path = UndoPath(c);
                var dir = Path.Combine(Lua.ScriptsDir, "deleted");
                Directory.CreateDirectory(dir);
                File.Move(path, Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(path)} {DateTime.Now:yyyy-MM-dd HHmmss}.undo"));
                report.Append($"The test matched on all {t.Checked} check(s) ({t.Cases.Count} input case(s)), so the old {t.Logic.Count} gate(s), timer(s) and event gate(s) were removed. This can't be undone.");
            }
            else
            {
                report.Append($"The old gates and timers stay on the ship, unlinked; Undo puts everything back. ");
                if (t.Checked == 0 && t.Differences.Count == 0) report.Append("Nothing could be tested. ");
                foreach (var x in t.Differences) report.Append("Differs: " + x + ". ");
                foreach (var x in t.Untestable) report.Append("Not tested: " + x + ". ");
                foreach (var x in t.Notes) report.Append(x + ". ");
                report.Append($"Why, piece by piece: scripts\\{log}.");
            }
            lastResult = report.ToString();
            Core.Log.Msg("Refit: " + lastResult);
            Graphs.Canvas.Say(lastResult);
        }

        // What happened to each piece and why, in scripts\<program> refit log.txt. Returns the file's name.
        static string WriteLog(Test t, List<string> pieces, List<string> clean)
        {
            var name = new string((t.Result.Name ?? "refit").Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray()).Trim() + " refit log.txt";
            try
            {
                string Blocks(string piece) => string.Join(", ", t.Logic.Where(b => t.Piece.TryGetValue(Lua.KeyOf(b), out var p) && p == piece)
                    .Select(b => $"{Lua.Describe(b)} {Lua.KeyOf(b)}").ToArray());
                var sb = new StringBuilder();
                sb.AppendLine($"Refit of {t.Ship.EntityName} onto computer {Lua.KeyOf(t.Computer)}, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                sb.AppendLine($"{pieces.Count} piece(s) of logic were tried: {clean.Count} came through the test clean, {pieces.Count - clean.Count} did not.");
                sb.AppendLine(clean.Count == pieces.Count ? "All of the old blocks were removed." :
                              clean.Count > 0 ? "The clean pieces now run on the computer and their old blocks were removed. The others were put back as the ship's own logic, working as before." :
                              "Nothing was removed: the old blocks stay on the ship, unlinked, and Undo puts everything back.");
                if (t.Global.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("Held against every piece:");
                    foreach (var why in t.Global) sb.AppendLine("  - " + why);
                }
                foreach (var p in pieces.Where(p => !clean.Contains(p)))
                {
                    sb.AppendLine();
                    sb.AppendLine("Kept: " + Blocks(p));
                    foreach (var why in t.Issues.TryGetValue(p, out var list) ? list : new List<string> { "held back with the rest (see above)" }) sb.AppendLine("  - " + why);
                }
                foreach (var p in clean)
                {
                    sb.AppendLine();
                    sb.AppendLine("Clean: " + Blocks(p));
                }
                File.WriteAllText(Path.Combine(Lua.ScriptsDir, name), sb.ToString());
            }
            catch (Exception e) { Core.Log.Warning("Refit: couldn't write the log: " + e.Message); }
            return name;
        }

        // Some pieces came through clean and some didn't. The computer's program is made again from the clean ones
        // only (their old blocks are all still there to convert from), and those blocks are removed. The other pieces
        // get every link they had back, so they are the ship's own logic again, working as before. Nothing is left to undo.
        static void Partial(Test t, List<string> pieces, List<string> clean, StringBuilder report, string log)
        {
            var c = t.Computer;
            var cleanSet = new HashSet<string>(clean);
            var going = new HashSet<string>(t.Piece.Where(p => cleanSet.Contains(p.Value)).Select(p => p.Key));
            bool Going(ICommand b) => going.Contains(Lua.KeyOf(b));
            // The ship as it was: everything the refit linked comes off and every link it cut goes back, so the
            // converter (which reads the links as they are) sees the clean pieces whole.
            foreach (var (from, to) in t.AddedLinks) Unlink(from, to);
            var back = new List<(ICommand from, ICommand to)>();
            foreach (var (from, to) in t.Original) if (Link(from, to) && !Going(from) && !Going(to)) back.Add((from, to));
            Guard(t.Events);
            var r = LogicConverter.Convert(t.Ship, c, going);
            // The clean pieces leave the ship's logic for good: their links are cut, then the smaller program goes on
            // the computer with links of its own.
            foreach (var (from, to) in t.Original) if (Going(from) || Going(to)) Unlink(from, to);
            c.SetPorts(null);
            c.SetProgram("graph", r.Graph);
            var blocks = Blocks(t.Ship);
            int ins = 0, outs = 0;
            var plan = r.Refit.Split('\n').Select(l => l.TrimEnd('\r').Split('\t')).Where(w => w.Length >= 3).ToList();
            // A block that is read and driven gets only the link out; its input port reads it back down that.
            var drivenToo = new HashSet<string>(plan.Where(w => w[0] == "out").Select(w => w[2]));
            foreach (var w in plan)
            {
                if (!blocks.TryGetValue(w[2], out var b)) continue;
                if (w[0] == "in" && (drivenToo.Contains(w[2]) || Link(b, c))) { Lua.AssignIn(c, w[1], b, w.Length > 3 && w[3] != "" ? w[3] : "state"); ins++; }
                else if (w[0] == "out" && Link(c, b)) { Lua.JoinOut(c, w[1], b); outs++; }
            }
            Guard(t.Events);
            // A reconnected gate only recomputes when a signal reaches it: send each restored link its source's state once.
            foreach (var (from, to) in back)
                try { Fresh(to).Activate(false, Manager.Dependency.PlayerManager, Fresh(from).State); } catch { }
            var builder = Manager.Dependency.PlayerManager.NetworkedBuilder;
            var removed = 0;
            foreach (var b in t.Logic.Where(b => going.Contains(Lua.KeyOf(b))))
            {
                builder.LocalVoxelAction(new VoxelActionData { type = VoxelActionType.delete, brickData = b.brickCoord.brickData, entityID = b.brickCoord.entity.ID });
                removed++;
            }
            var path = UndoPath(c);
            var dir = Path.Combine(Lua.ScriptsDir, "deleted");
            Directory.CreateDirectory(dir);
            if (File.Exists(path)) File.Move(path, Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(path)} {DateTime.Now:yyyy-MM-dd HHmmss}.undo"));
            Lua.RescanSoon();
            lastResult = $"Refitted {clean.Count} of {pieces.Count} piece(s) of {t.Ship.EntityName}'s logic onto this computer: they tested clean, so their {removed} old block(s) were removed ({ins} link(s) in, {outs} block(s) out). " +
                         $"This can't be undone. The other {pieces.Count - clean.Count} piece(s) were put back as the ship's own logic, working as before. Why each was kept: scripts\\{log}.";
            Core.Log.Msg("Refit: " + lastResult);
            Graphs.Canvas.Say(lastResult);
        }

        public static string Undo(LuaComputer computer)
        {
            var ship = computer?.brickCoord.entity?.Parent;
            if (ship == null) return "no computer";
            if (test != null && test.Ship == ship) return "wait for the refit test to finish";
            if (!CanUndo(computer)) return "nothing to undo";
            var blocks = Blocks(ship);
            var lines = File.ReadAllLines(UndoPath(computer)).Select(l => l.Split('\t')).ToList();
            var head = lines.FirstOrDefault(w => w[0] == "computer");
            int removed = 0, restored = 0, missing = 0;
            foreach (var w in lines.Where(w => w[0] == "added"))
                if (blocks.TryGetValue(w[1], out var from) && blocks.TryGetValue(w[2], out var to) && Linked(from, to)) { Unlink(from, to); removed++; }
            var back = new List<(ICommand from, ICommand to)>();
            foreach (var w in lines.Where(w => w[0] == "link"))
            {
                if (blocks.TryGetValue(w[1], out var from) && blocks.TryGetValue(w[2], out var to) && Link(from, to)) { restored++; back.Add((from, to)); }
                else missing++;
            }
            var events = new Dictionary<CommandEventGate, int>();
            foreach (var w in lines.Where(w => w[0] == "event" && w.Length > 2))
                if (blocks.TryGetValue(w[1], out var gate) && gate is CommandEventGate eventGate && int.TryParse(w[2], out var id)) events[eventGate] = id;
            Guard(events);
            // The game only recomputes a block when a signal reaches it, so the reconnected gates and timers still hold
            // whatever they had before the refit: send each restored link its source's state once to settle them.
            foreach (var (from, to) in back) to.Activate(false, Manager.Dependency.PlayerManager, from.State);
            if (computer != null)
            {
                var kind = head[2];
                if (head[3] == "-") computer.Program = null;
                else computer.SetProgram(kind, FromB64(head[3]));
                computer.SetPorts(head[4] == "-" ? null : FromB64(head[4]));
            }
            var path = UndoPath(computer);
            var dir = Path.Combine(Lua.ScriptsDir, "deleted");
            Directory.CreateDirectory(dir);
            File.Move(path, Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(path)} {DateTime.Now:yyyy-MM-dd HHmmss}.undo"));
            Lua.RescanSoon();
            return $"Undid the refit of {ship.EntityName}: {restored} original link(s) back, {removed} computer link(s) removed" +
                   (missing > 0 ? $", {missing} couldn't be restored (blocks gone?)" : "") +
                   (computer != null ? ", the computer's program and ports as they were." : "; the computer is gone.");
        }

        // ---- For DevBridge ----

        static LuaComputer ComputerOn(string shipName, string label) => CommandManager.commands.Datas.OfType<LuaComputer>()
            .FirstOrDefault(c => c.brickCoord.entity?.Parent?.EntityName == shipName && (label == null || label == "-" || c.ScriptName == label));

        public static string RefitShip(string shipName, string label)
        {
            var c = ComputerOn(shipName, label);
            return c == null ? $"no Lua Computer on {shipName}" : Refit(c);
        }

        // For DevBridge, to try a refit on a ship that has no Lua Computer: puts one on it, two metres above its
        // highest logic block (on that block's own part of the ship). A test helper: it doesn't look for a free spot.
        public static string PlaceComputer(string shipName)
        {
            var blocks = CommandManager.commands.Datas.OfType<ICommand>()
                .Where(c => c is Command && c.brickCoord.entity?.Parent != null && c.brickCoord.entity.Parent.EntityName == shipName).ToList();
            if (blocks.Count == 0) return "no ship named " + shipName + " with logic";
            if (ComputerOn(shipName, "-") != null) return "it already has a Lua Computer";
            var top = blocks.OrderByDescending(c => c.brickCoord.brickData.gridPosition.y).First();
            var at = top.brickCoord.brickData.gridPosition;
            var brick = Brick.BRICK_INDEX[LuaComputerBlock.BrickId];
            var b = new BrickInstanceData
            {
                brickId = (ushort)brick.ItemID,
                gridPosition = new Vector3i(at.x, at.y + 64, at.z),
                color = brick.defaultPaint,
                rotation = UnityEngine.Quaternion.identity.ToByte(),
                healthScore = byte.MaxValue,
                scale = top.brickCoord.brickData.scale,
            };
            Manager.Dependency.PlayerManager.NetworkedBuilder.LocalVoxelAction(new VoxelActionData { type = VoxelActionType.build, brickData = b, entityID = top.brickCoord.entity.Parent.ID });
            return $"asked for a Lua Computer on {shipName}, above its {Lua.Describe(top)}; check in a few seconds";
        }

        // For DevBridge: what the link tool would offer on a ship's computer, and the blocks in each of its links out.
        public static string Sockets(string shipName)
        {
            var c = ComputerOn(shipName, "-");
            if (c == null) return $"no Lua Computer on {shipName}";
            var outs = Lua.DeclaredOf(c)?.Outputs ?? new List<string>();
            return "sockets: " + LinkSockets.DemoSockets(c) + " || " +
                   string.Join("; ", outs.Select(p => $"{p}: {string.Join(", ", Lua.GroupOf(c, p).Select(b => Lua.Describe(b) + " " + Lua.KeyOf(b) + " at " + b.State.ToString("0.##")).ToArray())}").ToArray());
        }

        // For DevBridge: sends a value to a block of a ship, by its key, as a link would (flip a switch).
        public static string Poke(string shipName, string key, float value)
        {
            var b = CommandManager.commands.Datas.OfType<ICommand>().FirstOrDefault(c => c is Command && c.brickCoord.entity?.Parent?.EntityName == shipName && Lua.KeyOf(c) == key);
            if (b == null) return "no such block";
            var was = b.State;
            b.Activate(false, Manager.Dependency.PlayerManager, value);
            return $"{Lua.Describe(b)}: {was:0.##} -> {b.State:0.##}";
        }

        // For DevBridge: the link tool between a ship's computer and one of its blocks (by key): the pairings a drag
        // from the computer would offer, or (pick from 1) one of them applied.
        public static string Tool(string shipName, string key, int pick)
        {
            var c = ComputerOn(shipName, "-");
            if (c == null) return $"no Lua Computer on {shipName}";
            var b = CommandManager.commands.Datas.OfType<ICommand>().FirstOrDefault(x => x is Command && x.brickCoord.entity?.Parent?.EntityName == shipName && Lua.KeyOf(x) == key);
            return b == null ? "no such block" : LinkSockets.Demo(c, b, pick);
        }

        // For DevBridge: puts a circuit from the scripts folder on a ship's computer.
        public static string Program(string shipName, string file)
        {
            var c = ComputerOn(shipName, "-");
            var path = Path.Combine(Lua.ScriptsDir, file);
            if (c == null || !File.Exists(path)) return "no such computer or file";
            c.SetProgram("graph", File.ReadAllText(path).Replace("\r\n", "\n"));
            Lua.RescanSoon();
            return "put " + file + " on " + shipName;
        }

        // For DevBridge: the value on a wire ("node.port") of the circuit a ship's computer runs.
        public static string Wire(string shipName, string wire)
        {
            var c = ComputerOn(shipName, "-");
            if (c == null) return $"no Lua Computer on {shipName}";
            return !Lua.Runs(c) ? "the circuit isn't running: " + Lua.ComputerStatus(c) : (Lua.GraphValue(c, wire)?.ToString("0.###") ?? "no such wire");
        }

        // For DevBridge: a ship's computer's numbered links out, each with the blocks it drives and their states.
        public static string Numbered(string shipName)
        {
            var c = ComputerOn(shipName, "-");
            if (c == null) return $"no Lua Computer on {shipName}";
            string Show(ICommand b) => $"{Lua.Describe(b)} {Lua.KeyOf(b)} at {b.State:0.##}, sent {(Lua.SentTo(c, b)?.ToString("0.##") ?? "nothing")}";
            return "sockets: " + LinkSockets.DemoSockets(c) + " || " + string.Join("; ", Lua.Numbered(c).Select((b, i) =>
                $"out {i + 1}: {string.Join(", ", new[] { b }.Concat(Lua.RidersOf(c, b)).Select(Show).ToArray())}").ToArray());
        }

        // For DevBridge: the links into a ship's computer that no port reads (a refit that never finished leaves
        // them). With remove = 1 they are taken off. A program reading its inputs by number uses such links: not for those.
        public static string LooseInputs(string shipName, int remove)
        {
            var c = ComputerOn(shipName, "-");
            if (c == null) return $"no Lua Computer on {shipName}";
            var used = new HashSet<string>(Lua.LinksOf(c).Where(l => l.Kind == "in" || l.Kind == "ch").Select(l => l.Key));
            var loose = c.Inputs.Where(b => !used.Contains(Lua.KeyOf(b)) && !(b is ComputerBaseVehicle)).ToList();
            if (remove == 1) foreach (var b in loose) Unlink(b, c);
            return $"{loose.Count} link(s) into {shipName}'s computer that no port reads{(remove == 1 ? ", removed" : "")}; program: {(c.HasProgram ? c.ProgramKind : "none")}; " +
                   string.Join(", ", loose.Select(b => $"{Lua.Describe(b)} {Lua.KeyOf(b)}").ToArray());
        }

        public static string UndoShip(string shipName)
        {
            var c = CommandManager.commands.Datas.OfType<LuaComputer>().FirstOrDefault(x => x.brickCoord.entity?.Parent?.EntityName == shipName && CanUndo(x));
            return c == null ? "no refit to undo on " + shipName : Undo(c);
        }

        // Every link on a ship, as sorted text (to compare before and after).
        public static string Links(string shipName)
        {
            var lines = new List<string>();
            foreach (var c in CommandManager.commands.Datas.OfType<ICommand>().Where(c => c is ICommandLinkSource && c.brickCoord.entity?.Parent?.EntityName == shipName))
                foreach (var i in ((ICommandLinkSource)c).targets.Items)
                    if (i.Command != null) lines.Add($"{Lua.Describe(c)} {Lua.KeyOf(c)} -> {Lua.Describe(i.Command)} {Lua.KeyOf(i.Command)}");
            lines.Sort(StringComparer.Ordinal);
            return string.Join("\n", lines.ToArray());
        }
    }
}
