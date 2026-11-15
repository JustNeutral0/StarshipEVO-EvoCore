using System;
using System.Collections.Generic;
using System.Linq;
using Common.Settings;
using HarmonyLib;
using Manager;
using UnityEngine;
using VoxelEngine;

namespace EvoCore
{
    // Typed links on the link tool (the "Typed links" note in the vault): every linkable block has sockets, ins and
    // outs with a type, and a link carries socket-to-socket pairings.
    //  - Hovering a block with the link tool lists its sockets by the crosshair; the scroll wheel picks one ("any"
    //    until you scroll).
    //  - Dragging to another block lists every pairing that fits between the two (only the ones using your socket,
    //    once picked); the wheel picks, releasing records it.
    //  - Either order: starting on an input (a monitor's video in) and dragging to the output's block still makes the
    //    game link from the output to the input.
    //  - One game link carries several pairings (the game allows one link between two blocks): releasing on a pairing
    //    that's there removes it, and the link goes with its last pairing. A link with no named port at either end
    //    toggles as in the game.
    // Pairings are the computer's port assignments (Ports.cs); nothing new is saved.
    internal static class LinkSockets
    {
        internal class Socket
        {
            public string Label, Type;   // onoff, number, signal (a computer's port: either), video, message
            public string Port;          // a computer's port name, when the socket is one
            public string Value;         // the readout a number socket gives
            public bool Out, In;
            public int Index;            // a circuit's numbered connector (IN 2, OUT 1): which one
        }

        class Pairing
        {
            public Socket Out, In;
            public bool Reverse;         // the drag began on the input's block
            public Socket Mine => Reverse ? In : Out;
            public string Label => Reverse ? $"{In.Label}  <-  {Out.Label}" : $"{Out.Label}  ->  {In.Label}";
        }

        static ICommand hovered, start, pairedWith;
        static List<Socket> hoverSockets = new List<Socket>(), startSockets = new List<Socket>();
        static List<Pairing> pairings = new List<Pairing>();
        static int hoverIndex = -1, pairIndex;   // hoverIndex -1: any socket
        static Socket chosen;
        static int toolFrame = -10;
        static bool handling, own;
        static string toast;
        static float toastUntil;
        static GUIStyle line;
        static readonly AccessTools.FieldRef<VoxelAction, bool> isLocal = AccessTools.FieldRefAccess<VoxelAction, bool>("isLocalPlayer");

        // ---- What sockets a block has ----

        internal static List<Socket> For(ICommand c)
        {
            var list = new List<Socket>();
            if (c == null) return list;
            if (c is LuaComputer computer)
            {
                var d = Lua.DeclaredOf(computer);
                // A computer running a circuit offers what its board has, and nothing else: the connectors on its
                // edge are its sockets. (A Lua script, or no program yet: the named ports it declares, else one of each.)
                var board = Board(computer);
                if (d != null && d.Displays.Count > 0) foreach (var p in d.Displays) list.Add(new Socket { Label = "video out: " + p, Type = "video", Port = p, Out = true });
                else if (board == null) list.Add(new Socket { Label = "video out", Type = "video", Out = true });
                if (d != null && d.Outputs.Count > 0)
                    foreach (var p in d.Outputs)
                    {
                        var held = Lua.GroupOf(computer, p).Count;
                        list.Add(new Socket { Label = "out: " + p + (held > 0 ? $"  ({held} linked)" : ""), Type = "signal", Port = p, Out = true });
                    }
                else if (board == null) list.Add(new Socket { Label = "signal out", Type = "signal", Out = true });
                if (d != null && d.Inputs.Count > 0) foreach (var p in d.Inputs) list.Add(new Socket { Label = "in: " + p, Type = "signal", Port = p, In = true });
                else if (board == null) list.Add(new Socket { Label = "signal in", Type = "signal", In = true });
                if (d != null) foreach (var p in d.Channels) list.Add(new Socket { Label = "channel: " + p, Type = "message", Port = p, In = true, Out = true });
                if (board != null) list.AddRange(board);
                return list;
            }
            if (Monitors.IsDisplay(c)) list.Add(new Socket { Label = "video in", Type = "video", In = true });
            // A ship computer, a yoke or a joystick has the helm to give: it goes to a board's helm connector.
            if (c is ComputerBaseVehicle || c is CommandYoke) list.Add(new Socket { Label = "helm", Type = "helm", Out = true });
            if (c is ICommandLinkSource)
            {
                list.Add(new Socket { Label = "on/off out", Type = "onoff", Out = true });
                foreach (var name in Lua.Names(c)) list.Add(new Socket { Label = name + " out", Type = "number", Value = name, Out = true });
            }
            if (c.CanBeLinkTarget) list.Add(new Socket { Label = "on/off in", Type = "onoff", In = true });
            return list;
        }

        // ---- A circuit's board: its numbered connectors and its helm, read from the program ----

        static readonly Dictionary<LuaComputer, (string text, Graphs.Graph graph)> boards = new Dictionary<LuaComputer, (string, Graphs.Graph)>();

        // Null: the computer isn't running a circuit.
        static List<Socket> Board(LuaComputer c)
        {
            if (!c.HasProgram || c.ProgramKind != "graph") return null;
            if (!boards.TryGetValue(c, out var kept) || kept.text != c.Program)
            {
                Graphs.Graph parsed = null;
                try { parsed = Graphs.Parse(c.Program); } catch { }
                boards[c] = kept = (c.Program, parsed);
            }
            var g = kept.graph;
            if (g == null) return null;
            var list = new List<Socket>();
            var numbered = Lua.Numbered(c);
            int shows = Monitors.LinkedList(c).Count, outs = numbered.Count, ins = c.Inputs.Count;
            var seen = new HashSet<string>();
            foreach (var n in g.Nodes.Values.OrderBy(x => x.Id))
            {
                var kind = n.Type.Name;
                if (kind == "helm" && seen.Add("helm")) list.Add(new Socket { Label = "helm", Type = "helm", In = true });
                if (kind == "matter" && seen.Add("matter"))
                {
                    var held = Machines.StoresOf(c).Count;
                    list.Add(new Socket { Label = "matter store" + (held > 0 ? $"  ({held} linked)" : ""), Type = "signal", In = true });
                    continue;
                }
                if (kind == "device" || kind == "intake" || kind == "outlet")
                {
                    var which = n.Settings.TryGetValue("link", out var lv) ? lv : "1";
                    if (int.TryParse(which, out var di) && di >= 1 && seen.Add("input" + di))
                        list.Add(new Socket { Label = $"{kind} {di}" + (di <= ins ? "  (linked)" : ""), Type = "signal", In = true, Index = di });
                    continue;
                }
                if (kind != "input" && kind != "output") continue;
                var listed = n.Settings.TryGetValue("index", out var v) ? v : n.Type.Settings.TryGetValue("index", out var first) ? first : "";
                foreach (var entry in listed.Split(','))
                {
                    if (!int.TryParse(entry.Trim(), out var i) || i < 1 || !seen.Add(kind + i)) continue;   // a name: one of the declared ports
                    if (kind == "input")
                        list.Add(new Socket { Label = $"in {i}" + (i <= ins ? "  (linked)" : ""), Type = "signal", In = true, Index = i });
                    else
                    {
                        var video = g.Wires.Any(w => w.toNode == n.Id && w.toPort == "link" + i && g.Nodes.TryGetValue(w.fromNode, out var from) && Graphs.PortKind(from, w.fromPort) == "video");
                        var held = video || i > outs ? 0 : 1 + Lua.RidersOf(c, numbered[i - 1]).Count;
                        list.Add(new Socket { Label = (video ? $"video out {i}" : $"out {i}") + (held > 1 ? $"  ({held} linked)" : i <= (video ? shows : outs) ? "  (linked)" : ""), Type = video ? "video" : "signal", Out = true, Index = i });
                    }
                }
            }
            return list.OrderBy(x => x.Type == "helm" ? 0 : x.Type == "video" ? 1 : x.Out ? 2 : 3).ThenBy(x => x.Index).ToList();
        }

        // Numbered connectors fill in order (1 is the first block linked), so a new link can only take the next
        // free one, and a block that's linked already answers to the one it has.
        static bool Slot(ICommand block, Socket s, ICommand other)
        {
            if (s.Index <= 0 || !(block is LuaComputer c)) return true;
            // A signal out takes a group: a new block may join any connector that has a block, or take the next
            // free one; a block that rides with another answers to that one's connector.
            if (s.Out && s.Type != "video")
            {
                var numbered = Lua.Numbered(c);
                var own = numbered.IndexOf(other) + 1;
                if (own == 0 && Lua.LeaderOf(c, other) is ICommand leader) own = numbered.IndexOf(leader) + 1;
                return own > 0 ? s.Index == own : s.Index <= numbered.Count + 1;
            }
            var linked = s.In ? c.Inputs : s.Type == "video" ? Monitors.LinkedList(c).Cast<ICommand>().ToList() : c.Outputs;
            var at = linked.IndexOf(other) + 1;
            return at > 0 ? s.Index == at : s.Index == linked.Count + 1;
        }

        static bool Fits(Socket from, Socket to)
        {
            if (from.Type == "helm" || to.Type == "helm") return from.Type == to.Type;
            if (from.Type == "video" || to.Type == "video" || from.Type == "message" || to.Type == "message") return from.Type == to.Type;
            return from.Type == to.Type || from.Type == "signal" || to.Type == "signal";
        }

        // Every pairing between the block the drag began on and the one it's over, the likeliest first: video, then
        // channels, then signals; begun-on-the-output before begun-on-the-input.
        static List<Pairing> Between(ICommand from, List<Socket> mine, ICommand over)
        {
            var list = new List<Pairing>();
            if (from == null || over == null || from == over) return list;
            var theirs = For(over);
            var a = from as ICommandLinkSource;
            var b = over as ICommandLinkSource;
            // A link one way rules the other way out (the game allows no loops), and asking would only raise its notice.
            var linked = a != null && a.targets.Contains(over);
            var linkedBack = b != null && b.targets.Contains(from);
            var forward = a != null && !linkedBack && CommandCommon.CanLinkToCommand(a, over);
            var back = b != null && !linked && CommandCommon.CanLinkToCommand(b, from);
            if (forward)
                foreach (var o in mine.Where(s => s.Out))
                    foreach (var i in theirs.Where(s => s.In))
                        if (Fits(o, i) && Slot(from, o, over) && Slot(over, i, from) && Records(from, o, over, i) != null) list.Add(new Pairing { Out = o, In = i });
            if (back)
                foreach (var i in mine.Where(s => s.In))
                    foreach (var o in theirs.Where(s => s.Out))
                        if (Fits(o, i) && Slot(over, o, from) && Slot(from, i, over) && !(forward && o.Type == "message") && Records(over, o, from, i) != null) list.Add(new Pairing { Out = o, In = i, Reverse = true });
            if (chosen != null) list = list.Where(p => p.Mine == chosen).ToList();
            int Rank(Pairing p) => p.Out.Type == "helm" || p.Out.Type == "video" ? 0 : p.Out.Type == "message" ? 1 : 2;
            return list.OrderBy(Rank).ToList();
        }

        // ---- A pairing as port assignments ----

        class Record
        {
            public LuaComputer Computer;
            public string Kind, Port, Extra;
            public ICommand Other;
        }

        // What a pairing writes down: nothing for a plain link. Null: this pairing can't be kept (a readout into
        // something that isn't a computer's input port, a channel that isn't between two computers' channel ports).
        static List<Record> Records(ICommand source, Socket from, ICommand target, Socket to)
        {
            var list = new List<Record>();
            var s = source as LuaComputer;
            var t = target as LuaComputer;
            if (from.Type == "message")
            {
                if (s == null || t == null) return null;
                list.Add(new Record { Computer = s, Kind = "ch", Port = from.Port, Other = t, Extra = to.Port });
                list.Add(new Record { Computer = t, Kind = "ch", Port = to.Port, Other = s, Extra = from.Port });
                return list;
            }
            if (from.Type == "video")
            {
                if (s != null && from.Port != null) list.Add(new Record { Computer = s, Kind = "disp", Port = from.Port, Other = target });
                return list;
            }
            if (from.Value != null && (t == null || to.Port == null)) return null;
            if (s != null && from.Port != null) list.Add(new Record { Computer = s, Kind = "out", Port = from.Port, Other = target });
            // A numbered link out that has its block already: this one rides with it.
            if (s != null && from.Port == null && from.Index > 0)
            {
                var numbered = Lua.Numbered(s);
                var leader = from.Index <= numbered.Count ? numbered[from.Index - 1] : null;
                if (leader != null && leader != target) list.Add(new Record { Computer = s, Kind = "grp", Port = "-", Other = target, Extra = Lua.KeyOf(leader) });
            }
            if (t != null && to.Port != null) list.Add(new Record { Computer = t, Kind = "in", Port = to.Port, Other = source, Extra = from.Value ?? "state" });
            return list;
        }

        static bool Kept(Record r) => Lua.LinksOf(r.Computer).Any(l => l.Kind == r.Kind && l.Port == r.Port && l.Key == Lua.KeyOf(r.Other) && (r.Kind == "disp" || r.Kind == "out" || l.Extra == r.Extra));

        static void Keep(List<Record> records)
        {
            foreach (var r in records)
                switch (r.Kind)
                {
                    case "in": Lua.AssignIn(r.Computer, r.Port, r.Other, r.Extra); break;
                    case "out": Lua.JoinOut(r.Computer, r.Port, r.Other); break;   // one link out drives every block put in it
                    case "disp": Lua.AssignDisplay(r.Computer, r.Port, r.Other); break;
                    case "grp": Lua.JoinGroup(r.Computer, r.Extra, r.Other); break;
                    case "ch": Lua.Pair(r.Computer, r.Port, (LuaComputer)r.Other, r.Extra); return;   // one call does both ends
                }
        }

        // Whether any pairing is still written down between two linked blocks.
        static bool AnyKept(ICommand source, ICommand target)
        {
            var from = Lua.KeyOf(source);
            var to = Lua.KeyOf(target);
            return source is LuaComputer s && Lua.LinksOf(s).Any(l => l.Key == to && (l.Kind == "out" || l.Kind == "disp" || l.Kind == "ch"))
                || target is LuaComputer t && Lua.LinksOf(t).Any(l => l.Key == from && (l.Kind == "in" || l.Kind == "ch"));
        }

        // Releasing on a pairing: makes the link and writes the pairing down, adds it to a link that's there, or takes
        // it off again (and the link with the last one).
        static string Apply(ICommand from, ICommand over, Pairing p)
        {
            var source = (p.Reverse ? over : from) as ICommandLinkSource;
            var target = p.Reverse ? from : over;
            var records = Records(source, p.Out, target, p.In);
            if (source == null || records == null) return null;
            var linked = source.targets.Contains(target);
            if (!linked)
            {
                Link(source, target);
                if (!source.targets.Contains(target)) return null;
                if (source is LuaComputer fresh) Lua.LeaveGroup(fresh, target);   // a new link starts as a link out of its own
                Keep(records);
                return "linked  " + p.Label;
            }
            if (records.Count == 0)
            {
                Link(source, target);
                return "unlinked";
            }
            if (!records.All(Kept))
            {
                Keep(records);
                return "added  " + p.Label;
            }
            foreach (var r in records)
                if (r.Kind == "out") Lua.Clear(r.Computer, r.Kind, r.Port, r.Other);
                else if (r.Kind == "grp") Lua.LeaveGroup(r.Computer, r.Other);
                else Lua.Clear(r.Computer, r.Kind, r.Port);
            if (AnyKept(source, target)) return "removed  " + p.Label;
            Link(source, target);
            return "unlinked";
        }

        static void Link(ICommandLinkSource source, ICommand target)
        {
            own = true;
            try { CommandCommon.LinkToCommand(source, target, onLoad: false, onInit: false); }
            finally { own = false; }
        }

        // For DevBridge: the pairings a drag from one block to another would offer, and one applied by number.
        internal static string Demo(ICommand from, ICommand over, int pick = 0)
        {
            chosen = null;
            var list = Between(from, For(from), over);
            if (list.Count == 0) return "no pairing fits";
            if (pick < 1) return string.Join(" | ", list.Select((p, i) => $"{i + 1}: {p.Label}").ToArray());
            return pick > list.Count ? "no such pairing" : Apply(from, over, list[pick - 1]) ?? "the game refused the link";
        }

        internal static string DemoSockets(ICommand c) => string.Join(" | ", For(c).Select(s => s.Label).ToArray());

        // ---- The tool ----

        static bool Dragging => ActionLink.IsLinking.Value && start != null;

        // The wheel is ours while it has something to pick; the hotbar gets it otherwise.
        static bool WantsWheel => Time.frameCount - toolFrame <= 1 && (Dragging ? pairings.Count > 1 : hoverSockets.Count > 1);

        static int Wheel()
        {
            var axis = Input.GetAxis("Mouse ScrollWheel");
            return axis > 0f ? -1 : axis < 0f ? 1 : 0;
        }

        static ICommand Aimed()
        {
            var actions = Dependency.PlayerAction;
            if (actions == null) return null;
            var command = actions.hit.isHitBrick ? actions.hit.brickCoord.Command : null;
            // The tool's own aim passes through decals (DisplayDecal.cs).
            if (command == null && actions.hitDecal.isHitBrick && actions.hitDecal.brickCoord.Command is DisplayDecal decal) command = decal;
            return command;
        }

        [HarmonyPatch(typeof(ActionLink), nameof(ActionLink.OnIsSelected))]
        [HarmonyPriority(Priority.Last)]
        static class Aim
        {
            static void Postfix(ActionLink __instance)
            {
                try
                {
                    if (!isLocal(__instance)) return;
                    toolFrame = Time.frameCount;
                    var step = PlayerState.InMenu ? 0 : Wheel();
                    if (Dragging)
                    {
                        var over = ActionLink.CommandOver.Value;
                        if (over != pairedWith)
                        {
                            pairedWith = over;
                            pairings = Between(start, startSockets, over);
                            pairIndex = 0;
                        }
                        if (step != 0 && pairings.Count > 1) pairIndex = (pairIndex + step + pairings.Count) % pairings.Count;
                        return;
                    }
                    var aimed = Aimed();
                    if (aimed != hovered)
                    {
                        hovered = aimed;
                        hoverSockets = For(aimed);
                        hoverIndex = -1;
                    }
                    // From "any", the wheel goes to the first socket one way and back round to the last the other.
                    if (step != 0 && hoverSockets.Count > 1)
                        hoverIndex = hoverIndex < 0 ? (step > 0 ? 0 : hoverSockets.Count - 1) : hoverIndex + step;
                    if (hoverIndex >= hoverSockets.Count || hoverIndex < -1) hoverIndex = -1;
                    // A Display Decal's picture turns a quarter with the rotate key (with Shift, the other way).
                    if (aimed is DisplayDecal decal && !PlayerState.InMenu && ControlKey.RotateRight.GetKeyDown)
                    {
                        decal.SetTurn(decal.Turn + (ControlKey.IsShift() ? -1 : 1));
                        Say($"picture turned to {decal.Turn * 90} degrees");
                    }
                }
                catch (Exception e) { Core.Log.Warning("Link sockets: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(ActionLink), nameof(ActionLink.LeftClickDown))]
        static class Press
        {
            static void Postfix(ActionLink __instance)
            {
                try
                {
                    if (!isLocal(__instance) || ControlKey.IsShift() || ActionLink.LockSelectedCommand) return;
                    // A Display Decal can begin a drag too, though the tool's aim doesn't see it.
                    if (ActionLink.CommandSelected.Value == null && Aimed() is DisplayDecal decal) ActionLink.CommandSelected.Value = decal;
                    start = ActionLink.CommandSelected.Value;
                    startSockets = start == hovered ? hoverSockets : For(start);
                    chosen = start == hovered && hoverIndex >= 0 && hoverIndex < startSockets.Count ? startSockets[hoverIndex] : null;
                    pairedWith = null;
                    pairings = new List<Pairing>();
                    // A block that's only ever an input can begin a drag as well.
                    if (start != null && startSockets.Count > 0 && !ActionLink.IsLinking.Value) ActionLink.IsLinking.Value = true;
                }
                catch (Exception e) { Core.Log.Warning("Link sockets: " + e.Message); }
            }
        }

        // While held, the game marks the aim valid by its own one-way rule; ours is whether a pairing fits.
        [HarmonyPatch(typeof(ActionLink), nameof(ActionLink.LeftClick))]
        static class Hold
        {
            static void Postfix(ActionLink __instance)
            {
                if (!isLocal(__instance) || !Dragging) return;
                var over = ActionLink.CommandOver.Value;
                ActionLink.IsValid.Value = over != null && over == pairedWith && pairings.Count > 0;
                ActionLink.CommandTarget.Value = over;
            }
        }

        [HarmonyPatch(typeof(ActionLink), nameof(ActionLink.LeftClickUp))]
        static class Release
        {
            static void Prefix(ActionLink __instance)
            {
                try
                {
                    if (!isLocal(__instance) || !Dragging) return;
                    handling = true;   // the game's own link on this release is ours to make
                    var over = ActionLink.CommandOver.Value;
                    if (over == null) return;
                    if (over != pairedWith) { pairedWith = over; pairings = Between(start, startSockets, over); pairIndex = 0; }
                    if (pairings.Count == 0) { Say(chosen != null ? $"nothing there fits {chosen.Label}" : "no link possible"); return; }
                    var said = Apply(start, over, pairings[Mathf.Clamp(pairIndex, 0, pairings.Count - 1)]);
                    if (said == null) return;
                    Say(said);
                    FMODManager.PlayOneShot(AssetRepoMultiTool.Event_onCommandLinked, Vector3.zero, __instance.commandManager.SkyTransform.id);
                }
                catch (Exception e) { Core.Log.Warning("Link sockets: " + e.Message); }
            }

            static void Finalizer()
            {
                handling = false;
                pairedWith = null;   // the pairings are read again: what's linked has changed
            }
        }

        [HarmonyPatch(typeof(CommandCommon), nameof(CommandCommon.LinkToCommand))]
        static class GameLink
        {
            static bool Prefix(ICommandLinkSource command, ref ICommandLinkSource __result)
            {
                if (!handling || own) return true;
                __result = command;
                return false;
            }
        }

        [HarmonyPatch(typeof(ItemBarInGameInput), nameof(ItemBarInGameInput.CheckPlayerInput))]
        static class Hotbar
        {
            static bool Prefix() => !(WantsWheel && Input.GetAxis("Mouse ScrollWheel") != 0f);
        }

        static void Say(string text)
        {
            toast = text;
            toastUntil = Time.unscaledTime + 2.5f;
        }

        // ---- The list by the crosshair ----

        internal static void OnGui()
        {
            if (Event.current.type != EventType.Repaint || PlayerState.InMenu || Time.frameCount - toolFrame > 2) return;
            if (line == null) line = new GUIStyle(GUI.skin.label) { fontSize = 14, richText = false, wordWrap = false, alignment = TextAnchor.MiddleLeft };
            var rows = new List<(string text, bool on)>();
            if (Dragging && pairedWith != null)
            {
                if (pairings.Count == 0) rows.Add((chosen != null ? $"nothing here fits {chosen.Label}" : "no link possible", false));
                else Window(pairings.Select(p => p.Label).ToList(), pairIndex, rows);
            }
            else if (Dragging)
            {
                if (chosen != null) rows.Add((chosen.Label, true));
            }
            else if (hovered is LuaComputer && hoverSockets.Count == 0) rows.Add(("this board has no links in or out: add them in its circuit", false));
            else if (hoverSockets.Count == 1) rows.Add((hoverSockets[0].Label, true));
            else if (hoverSockets.Count > 1)
            {
                rows.Add(("any", hoverIndex < 0));
                Window(hoverSockets.Select(s => s.Label).ToList(), hoverIndex, rows);
            }
            if (!Dragging && hovered is DisplayDecal) rows.Add(($"[{ControlKey.RotateRight.KeybindLabel}] turn the picture", false));
            if (toast != null && Time.unscaledTime < toastUntil) rows.Add((toast, false));
            if (rows.Count == 0) return;
            var wheel = rows.Count(r => r.text != toast) > 1;
            const float rowHeight = 20f;
            var width = rows.Max(r => line.CalcSize(new GUIContent(r.text)).x) + 28f;
            var area = new Rect(Screen.width / 2f + 48f, Screen.height / 2f - rowHeight * rows.Count / 2f, Mathf.Max(width, wheel ? 130f : 0f), rowHeight * rows.Count + (wheel ? rowHeight : 0f) + 8f);
            var tint = GUI.color;
            GUI.color = new Color(0.05f, 0.07f, 0.09f, 0.82f);
            GUI.DrawTexture(area, Texture2D.whiteTexture);
            var y = area.y + 4f;
            foreach (var (text, on) in rows)
            {
                GUI.color = on ? new Color(0.35f, 1f, 0.6f) : text == toast ? new Color(1f, 0.85f, 0.4f) : new Color(0.75f, 0.8f, 0.85f);
                GUI.Label(new Rect(area.x + 8f, y, area.width - 12f, rowHeight), (on ? "> " : "   ") + text, line);
                y += rowHeight;
            }
            if (wheel)
            {
                GUI.color = new Color(0.5f, 0.55f, 0.6f);
                GUI.Label(new Rect(area.x + 8f, y, area.width - 12f, rowHeight), "   scroll to pick", line);
            }
            GUI.color = tint;
        }

        // Up to seven rows of a list, kept around the picked one.
        static void Window(List<string> labels, int picked, List<(string, bool)> rows)
        {
            const int most = 7;
            var first = Mathf.Clamp(picked - most / 2, 0, Mathf.Max(0, labels.Count - most));
            for (int i = first; i < labels.Count && i < first + most; i++) rows.Add((labels[i], i == picked));
        }
    }
}
