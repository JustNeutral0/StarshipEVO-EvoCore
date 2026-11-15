using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace EvoCore
{
    // The Help tab of the Computer screen: every graph node (what each input means, what each output gives, each
    // setting), every Lua global a script sees, and every function in the lib\*.lua files.
    //  - Nodes describe themselves: NodeType.Help is the one-line summary, NodeType.Docs a line per input, output and
    //    setting. A node file sets them with help = "..." and docs = { x = "...", out = "..." }; a C# mod fills
    //    Docs on the NodeType Graphs.Register returns.
    //  - Lua globals are described by whoever adds them: Help.Global(name, summary, "member", "what it does", ...).
    //  - Lib functions are read from the files: the -- comment lines straight above each `function name(...)`.
    public static class Help
    {
        public class Topic
        {
            public string Name, Summary, From;
            public readonly List<(string Member, string Doc)> Members = new List<(string, string)>();
        }

        static readonly Dictionary<string, Topic> globals = new Dictionary<string, Topic>(StringComparer.OrdinalIgnoreCase);

        // Describes a Lua global (or adds to its description): pairs of member and what it does.
        public static void Global(string name, string summary, params string[] memberThenDoc)
        {
            if (!globals.TryGetValue(name, out var t)) globals[name] = t = new Topic { Name = name, Summary = summary ?? "" };
            else if (!string.IsNullOrEmpty(summary)) t.Summary = summary;
            for (int i = 0; i + 1 < memberThenDoc.Length; i += 2) t.Members.Add((memberThenDoc[i], memberThenDoc[i + 1]));
        }

        // ---- Lib files: functions and the comments above them ----

        static List<Topic> libs = new List<Topic>();
        static float nextLibScan;
        static readonly Regex function = new Regex(@"^\s*(?:local\s+)?function\s+([\w\.:]+)\s*\(([^)]*)\)");

        static void ScanLibs()
        {
            if (Time.unscaledTime < nextLibScan) return;
            nextLibScan = Time.unscaledTime + 2f;
            var found = new List<Topic>();
            try
            {
                foreach (var path in Directory.Exists(Lua.LibDir) ? Directory.GetFiles(Lua.LibDir, "*.lua").OrderBy(p => p, StringComparer.OrdinalIgnoreCase) : Enumerable.Empty<string>())
                {
                    var t = new Topic { Name = Path.GetFileNameWithoutExtension(path), From = "lib\\" + Path.GetFileName(path) };
                    var comment = new List<string>();
                    var header = true;
                    foreach (var raw in File.ReadAllLines(path))
                    {
                        var line = raw.Trim();
                        if (line.StartsWith("--"))
                        {
                            comment.Add(line.TrimStart('-').Trim());
                            continue;
                        }
                        // The file's first comment block is its summary.
                        if (header && comment.Count > 0) { t.Summary = string.Join(" ", comment.ToArray()); comment.Clear(); }
                        header = false;
                        var m = function.Match(line);
                        // Only functions others can call (not local helpers).
                        if (m.Success && !line.StartsWith("local")) t.Members.Add(($"{m.Groups[1].Value}({m.Groups[2].Value.Trim()})", string.Join(" ", comment.ToArray())));
                        // A comment belongs to the next function, across helper lines like `local cache = {}`, until a blank line.
                        if (line == "" || m.Success) comment.Clear();
                    }
                    if (t.Summary == null) t.Summary = "";
                    found.Add(t);
                }
            }
            catch (Exception e) { Core.Log.Warning("Help: couldn't read the lib files: " + e.Message); }
            libs = found;
        }

        // ---- The tab ----

        // ---- Guides: a few pages of plain explanation and worked steps, above the reference ----
        // A page is lines: "# " starts a heading, "- " a point, "1. " a step, an empty line a gap.

        static readonly List<(string Name, Func<string[]> Lines)> guides = new List<(string, Func<string[]>)>
        {
            ("Start here", () => new[]
            {
                "A Lua Computer runs one program. There are two ways to make that program:",
                "- A circuit: parts you place and wire together on the Circuit tab. No code.",
                "- A Lua script: text you write on the Script tab.",
                "",
                "# Getting things in and out",
                "Blocks reach the program through links. Link a block to the computer with the game's link tool, as you would link it to a logic gate.",
                "- A link in brings a block's value into the program (a switch, a piston's position, a tank's level).",
                "- A link out sends a value from the program to a block (a light, a door, a thruster).",
                "The Links tab shows what is linked and which port each block sits in.",
                "",
                "# Two limits",
                "What one computer can hold is limited in two ways. Each has its own guide:",
                "- The board: every part takes space on it.",
                "- Memory units: a program packed into one part takes memory instead of space.",
                "",
                "# The tabs",
                "- Circuit: the board and its parts.",
                "- Logic: the inside of a program. Double-click a program's name on the board to open it there.",
                "- Script: Lua programs.",
                "- Nodes: write your own parts in Lua.",
                "- Anim: poses and clips for rotators, hinges, pistons and rails.",
                "- Links: which block is in which port.",
                "- Hardware: the computer's board and the chips in its sockets.",
                "- Help: these guides, then a page for every part, every Lua global and every library.",
            }),
            ("The board: space", () => new[]
            {
                "A circuit is built on the computer's board. The board is a grid of squares.",
                "- Every part takes squares. A part with more pins, or more inside it, takes more.",
                "- Parts can't overlap and can't hang off the board. The editor marks a part that doesn't fit.",
                "- Links in stand down the left edge and links out down the right edge. They take edge room, not squares, so a taller board holds more links.",
                "- A bigger board has more squares. Boards are fitted on the Hardware tab.",
                "",
                "# Working on the board",
                "- Right-click empty board: add a part.",
                "- Drag from a pin on a part's right edge to a pin on another part's left edge: a wire. Blue carries a number, green on or off, amber a level from 0 to 1.",
                "- Drop a wire on empty board: a new part, already wired.",
                "- Click a part to see its settings. Hover over anything for help.",
                "- Ctrl+S saves and runs. Ctrl+Z and Ctrl+Y undo and redo.",
                "",
                "# When the board is full",
                "Pack parts into a program (see Memory units: programs). In a memory unit a program is a small fixed size however much is inside it.",
            }),
            ("Memory units: programs", () => new[]
            {
                "A program is a group of parts packed into one part.",
                "- Pick the parts, give the program a name, and press Make program. It is then in the add menu under Programs, to use again.",
                "- Double-click a program's name to open its logic. Inside, its pins are the chip in and chip out parts.",
                "",
                "# Where a program lives",
                "A program's unit setting says where it lives:",
                "- board: it takes board squares for what is inside it.",
            }.Concat(Graphs.MemoryUnits.Select(u => $"- {u.name}: a memory unit of {u.w} by {u.h} squares that holds up to {u.words:N0} words.")).Concat(new[]
            {
                "In a memory unit the part is the unit's size whatever is inside, but the program has to fit the unit's memory. The part's face shows what it uses and the limit.",
                "",
                "# What memory counts",
                $"Memory is counted in words: about {Graphs.NodeWords} for each part and {Graphs.WireWords} for each wire, plus the code of any part written in Lua. Space is the board's limit; memory is only a program's.",
                "",
                "# Firmware and apps",
                "One memory unit can run several programs.",
                "- The program on the part is the firmware. Its pins are the unit's pins.",
                "- The part's apps setting is a tick list of your other programs. The ticked ones run on top of the firmware, every tick, in the order ticked.",
                "- An app has no pins on the board. Everything it does goes through the firmware.",
                "- The firmware and all its apps share the unit's memory.",
                "",
                "# How firmware and apps talk",
                "By name, with two parts that are only offered inside a program:",
                "- share: gives the value wired into it a name.",
                "- shared: gives the value that goes by a name (0 until something shares it).",
                "Any program in the unit can share or read any name. What an app shares reaches the firmware on the next tick.",
                "",
                "These apps are not the Ship OS apps (the tabs installed with apps.install); those are a separate thing.",
            }).ToArray()),
            ("Tutorial: a switch and a light", () => new[]
            {
                "A first circuit: a light that follows a switch two seconds late.",
                "",
                "1. Place a Lua Computer, a switch and a light. With the game's link tool, link the switch to the computer, then the computer to the light.",
                "2. Use the computer. On the Circuit tab, right-click the board and add a link in. Add a link out the same way. Each starts on link 1: the switch, and the light.",
                "3. Right-click again and add a delay. Click it and set seconds to 2.",
                "4. Drag from the link in's pin to the delay's in pin, and from the delay's out pin to the link out.",
                "5. Press Ctrl+S. Flip the switch: the light follows two seconds later.",
                "",
                "From here, the page of each part (in the list on the left) says what its pins and settings do.",
            }),
            ("Tutorial: firmware and an app", () => new[]
            {
                "This carries on from the switch and the light. The delay becomes a program in a memory unit, and a second program runs on top of it as an app that turns the light on while the switch is off.",
                "",
                "# The firmware",
                "1. Click the delay to pick it. In the inspector, name it slowlight and press Make program. The delay is now one part, the program slowlight.",
                "2. Click the slowlight part and set unit to small. Its face now shows its memory against the unit's limit.",
                "3. Double-click slowlight's name: its logic opens on the Logic tab. Add a share part, name it enable, and wire the chip in pin into it.",
                "4. Delete the delay. Add a shared part, name it lamp, and wire it into the chip out pin. Press Ctrl+S.",
                "The firmware now hands the switch to its apps as enable, and lights the light with whatever an app shares as lamp.",
                "",
                "# The app",
                "5. Go back to the Circuit tab. Add a gate, name it inverter and press Make program.",
                "6. Double-click the inverter's name to open its logic. It has no pins, since nothing was wired to the gate. Set the gate's op to NOR and its inputs to 1.",
                "7. Add a shared part named enable and wire it into the gate. Add a share part named lamp and wire the gate into it. Press Ctrl+S.",
                "8. Back on the Circuit tab, delete the inverter part. The program itself stays in the add menu.",
                "",
                "# Together",
                "9. Click the slowlight part, open its apps list and tick inverter. Press Ctrl+S.",
                "The light is now on while the switch is off, and slowlight's face shows the memory of both programs.",
            }),
            ("Ship logic into a circuit", () => new[]
            {
                "A ship's own logic gates, timers, event gates and sequencers can be turned into a circuit and moved onto a Lua Computer. This is still being worked on.",
                "",
                "- On the Circuit tab, open Ship logic (WIP) under This computer in the file list.",
                "- Convert ship's logic makes a circuit from the ship's logic and opens it. The ship is not changed.",
                "- Refit onto this computer moves as much of the logic as the board's edges have room for onto the computer. It tests the circuit against the old logic first.",
                "- A piece of logic whose test matches is removed from the ship and runs on the computer from then on. That can't be undone.",
                "- A piece whose test doesn't match stays on the ship. The reasons are in a refit log file in the scripts folder, and Undo refit puts everything back.",
            }),
        };

        static void GuidePage(string name)
        {
            var guide = guides.FirstOrDefault(g => g.Name == name);
            if (guide.Lines == null) { GUILayout.Label("Pick something on the left.", muted); return; }
            GUILayout.Label(Esc(guide.Name), title);
            GUILayout.Label("Guide", muted);
            GUILayout.Space(6);
            foreach (var line in guide.Lines())
            {
                if (line == "") GUILayout.Space(8);
                else if (line.StartsWith("# ")) { GUILayout.Space(4); GUILayout.Label(line.Substring(2).ToUpperInvariant(), head); }
                else if (line.StartsWith("- ")) GUILayout.Label("   •  " + Esc(line.Substring(2)), body);
                else GUILayout.Label(Esc(line), body);
            }
        }

        // What a part is called on the board: its title where it has one (link in, link out), else its name.
        static string Shown(Graphs.NodeType t) => string.IsNullOrEmpty(t.Title) ? t.Name : t.Title;

        // For DevBridge: the open Computer screen on the Help tab at one page ("guide:Start here", "node:delay",
        // "lua:ship"), scrolled so many pixels down.
        public static string Show(string page, float scroll)
        {
            if (page.IndexOf(':') < 0) return "say which page, as guide:Start here, node:delay or lua:ship";
            picked = page;
            pageScroll = new Vector2(0, scroll);
            Graphs.Canvas.ShowHelp();
            return "showing " + page;
        }

        // For DevBridge: the parts with a pin or setting that has no description, and the Lua globals with no page.
        public static string Missing()
        {
            var parts = Nodes().Select(t => (t, missing: t.Ins.Concat(t.Outs).Concat(t.Settings.Keys).Where(p => !p.StartsWith("$") && !(t.Docs.TryGetValue(p, out var d) && d != "")).ToArray()))
                .Where(x => x.missing.Length > 0).Select(x => $"{x.t.Name}: {string.Join(", ", x.missing)}").ToArray();
            return $"{parts.Length} part(s) with something undescribed:\n" + string.Join("\n", parts) + "\nglobals described: " + string.Join(", ", globals.Keys.OrderBy(k => k).ToArray());
        }

        static string search = "", picked = "guide:Start here";
        static Vector2 listScroll, pageScroll;
        static GUIStyle head, sub, item, body, port, muted, title;

        static void Styles()
        {
            if (head != null) return;
            head = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold };
            head.normal.textColor = new Color(0.95f, 0.75f, 0.35f);
            sub = new GUIStyle(GUI.skin.label) { fontSize = 11 };
            sub.normal.textColor = new Color(0.55f, 0.58f, 0.62f);
            item = new GUIStyle(GUI.skin.label) { fontSize = 13, padding = new RectOffset(10, 2, 1, 1) };
            body = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true, richText = true };
            port = new GUIStyle(GUI.skin.label) { fontSize = 14, richText = true };
            port.normal.textColor = new Color(0.55f, 0.85f, 1f);
            try
            {
                var mono = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Lucida Console", "Courier New" }, 14);
                if (mono != null) port.font = mono;
            }
            catch { }
            muted = new GUIStyle(body);
            muted.normal.textColor = new Color(0.6f, 0.63f, 0.67f);
            title = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold, richText = true };
        }

        // Every part the add menu can offer (not the ones kept only so old circuits load).
        static IEnumerable<Graphs.NodeType> Nodes() =>
            Graphs.Types.Values.Distinct().Where(t => t.Code != null && !t.Hidden).OrderBy(t => t.Category, StringComparer.OrdinalIgnoreCase).ThenBy(Shown, StringComparer.OrdinalIgnoreCase);

        static bool Matches(params string[] texts) =>
            search == "" || texts.Any(s => s != null && s.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0);

        static bool Matches(Graphs.NodeType t) => Matches(new[] { t.Name, t.Title, t.Help, t.Category }.Concat(t.Ins).Concat(t.Outs).Concat(t.Docs.Values).ToArray());
        static bool Matches(Topic t) => Matches(new[] { t.Name, t.Summary }.Concat(t.Members.Select(m => m.Member)).Concat(t.Members.Select(m => m.Doc)).ToArray());

        internal static void Draw(float height)
        {
            Styles();
            ScanLibs();
            GUILayout.BeginHorizontal();

            GUILayout.BeginVertical(GUILayout.Width(240));
            GUILayout.BeginHorizontal();
            GUILayout.Label("Find", GUILayout.Width(36));
            search = GUILayout.TextField(search);
            GUILayout.EndHorizontal();
            listScroll = GUILayout.BeginScrollView(listScroll, GUILayout.Height(height));
            var shownGuides = guides.Where(g => search == "" || Matches(g.Name) || g.Lines().Any(l => Matches(l))).ToList();
            if (shownGuides.Count > 0)
            {
                GUILayout.Label("GUIDES", head);
                foreach (var g in shownGuides) Pick("guide:" + g.Name, g.Name);
                GUILayout.Space(8);
            }
            GUILayout.Label("CIRCUIT PARTS", head);
            foreach (var group in Nodes().Where(Matches).GroupBy(t => t.Category))
            {
                GUILayout.Label(group.Key == "" ? "Other" : group.Key, sub);
                foreach (var t in group) Pick("node:" + t.Name, Shown(t));
            }
            GUILayout.Space(8);
            GUILayout.Label("LUA", head);
            foreach (var t in globals.Values.Where(Matches).OrderBy(t => t.Name == "script" ? "" : t.Name, StringComparer.OrdinalIgnoreCase))
                Pick("lua:" + t.Name, t.Name);
            GUILayout.Space(8);
            GUILayout.Label("LUA LIBRARIES", head);
            foreach (var t in libs.Where(Matches)) Pick("lib:" + t.Name, t.Name);
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            GUILayout.Space(16);
            GUILayout.BeginVertical();
            pageScroll = GUILayout.BeginScrollView(pageScroll, GUILayout.Height(height + 28));
            var colon = picked.IndexOf(':');
            var kind = picked.Substring(0, colon);
            var name = picked.Substring(colon + 1);
            if (kind == "guide") GuidePage(name);
            else if (kind == "node" && Graphs.Types.TryGetValue(name, out var node)) NodePage(node);
            else if (kind == "lua" && globals.TryGetValue(name, out var g)) TopicPage(g, "Lua global");
            else if (kind == "lib" && libs.FirstOrDefault(l => l.Name == name) is Topic lib) TopicPage(lib, "Lua library, " + lib.From);
            else GUILayout.Label("Pick something on the left.", muted);
            GUILayout.EndScrollView();
            GUILayout.EndVertical();

            GUILayout.EndHorizontal();
        }

        static void Pick(string key, string label)
        {
            if (GUILayout.Button((picked == key ? "> " : "") + label, item)) { picked = key; pageScroll = Vector2.zero; }
        }

        // Unity only reads its own tags (<b>, <color=...>), so text with < and > in it shows as written.
        static string Esc(string s) => s ?? "";
        static string Code(string s) => (s ?? "").Replace("`", "");

        static void NodePage(Graphs.NodeType t)
        {
            GUILayout.Label(Esc(Shown(t)) + "  <size=13><color=#8a9099>" + Esc(t.Category) + "</color></size>", title);
            var from = t.File != null && Graphs.IsChipFile(t.File) ? "a program, nodes\\" + Path.GetFileName(t.File)
                     : t.File != null ? "a part written in Lua, nodes\\" + Path.GetFileName(t.File) : t.Source == null && !Builtin(t) ? "added by a mod" : "built in";
            if (Shown(t) != t.Name) from += $"  ·  \"{t.Name}\" in circuit files";
            GUILayout.Label(from, muted);
            GUILayout.Space(4);
            GUILayout.Label(Esc(Code(t.Help)) + ".", body);
            GUILayout.Space(10);

            Section("Inputs", t.Ins, p =>
            {
                var unwired = t.InDefaults.TryGetValue(p, out var d) ? d : 0;
                return Doc(t, p) + $"  <color=#8a9099>(unwired: {unwired:0.###})</color>";
            });
            Section("Outputs", t.Outs, p => Doc(t, p));
            Section("Settings", t.Settings.Keys.ToArray(), p =>
            {
                var d = t.Settings[p];
                return Doc(t, p) + "  <color=#8a9099>(" + (d == "" ? "required" : "default " + Esc(d)) + ")</color>";
            });

            GUILayout.Space(14);
            GUILayout.Label("Values: a wire carries a number. On/off counts as on above 0.5, and on/off outputs give 1 or 0.", muted);
            if (t.File != null && t.Docs.Count == 0)
                GUILayout.Label("This part's file has no docs yet. Add a line per input, output and setting to describe them:\n" +
                                "  docs = { x = \"the value to watch\", out = \"1 while on\", low = \"turns off below this\" },", muted);
        }

        static readonly HashSet<string> builtinNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal static void NoteBuiltins() { foreach (var t in Graphs.Types.Values) builtinNames.Add(t.Name); }
        static bool Builtin(Graphs.NodeType t) => builtinNames.Contains(t.Name);

        static string Doc(Graphs.NodeType t, string p) =>
            t.Docs.TryGetValue(p, out var d) && !string.IsNullOrEmpty(d) ? Esc(Code(d)) : "<color=#8a9099>no description</color>";

        static void Section(string name, string[] ports, Func<string, string> line)
        {
            if (ports.Length == 0) return;
            GUILayout.Label(name.ToUpperInvariant(), head);
            foreach (var p in ports)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(Esc(p), port, GUILayout.Width(110));
                GUILayout.Label(line(p), body);
                GUILayout.EndHorizontal();
            }
            GUILayout.Space(8);
        }

        static void TopicPage(Topic t, string what)
        {
            GUILayout.Label(Esc(t.Name), title);
            GUILayout.Label(what, muted);
            GUILayout.Space(4);
            if (!string.IsNullOrEmpty(t.Summary)) GUILayout.Label(Esc(Code(t.Summary)), body);
            GUILayout.Space(10);
            foreach (var (member, doc) in t.Members)
            {
                if (!Matches(member, doc) && !Matches(t.Name, t.Summary)) continue;
                GUILayout.Label(Esc(member), port);
                if (!string.IsNullOrEmpty(doc)) GUILayout.Label("    " + Esc(Code(doc)), body);
                GUILayout.Space(4);
            }
        }

        // ---- EvoCore's own globals ----

        internal static void Init()
        {
            Global("script", "How a script runs. Its body runs once when it starts; tick(dt) then runs every `rate` seconds. " +
                             "Each call may only run so many Lua steps; a script that goes over is stopped with an error. " +
                             "Errors and print() show in the Scripts tab. Files in lib load first.",
                "function tick(dt)", "runs every `rate` seconds; dt is the seconds since the last tick",
                "rate", "how often tick runs, in seconds (0.1 unless the script sets it)",
                "function on_input(i, value)", "runs when an input changes: i is the port's name once input ports are declared, else the link's number",
                "function on_message(port, msg)", "runs for each message another computer sends on a two-way channel (see ports)",
                "function on_key(key, down)", "runs when a key goes down or up (see keys)",
                "function on_button(stick, button, down)", "runs when a joystick button goes down or up (see joystick)",
                "function on_touch(x, y, screen, down, button)", "runs when you aim at one of its monitors and press the use key (F here): where on the canvas, which display, key down or up, and the display.button there (or nil)",
                "print(...)", "shows a line in the Scripts tab",
                "time()", "seconds since the game started");
            Global("ship", "The script's own ship, read only. Levels are 0 to 1.",
                "name", "the ship's name",
                "speed", "metres per second",
                "velocity()", "speed along the ship's right, up and forward axes: local r, u, f = ship.velocity()",
                "mass", "the ship's mass",
                "fuel / fuel_stored / fuel_capacity", "fuel level, and the raw amounts",
                "power / power_stored / power_capacity", "stored charge level, and the raw amounts",
                "power_in / power_use", "power coming in, and being used",
                "stalled", "true when the ship has run out of power",
                "heat", "heat level",
                "hull / hull_points / hull_max", "hull integrity (0 = lost), and the raw points",
                "shield / shield_on", "shield level, and whether it's up",
                "warping / cruising", "in warp, or in light cruise",
                "planet / altitude", "the nearest planet, moon or star, and the height above its sea level in metres",
                "x / y / z", "where the ship is in its star system, in metres",
                "rot_x / rot_y / rot_z", "how the ship is turned about each of the system's axes, in degrees 0 to 360",
                "sun_bearing / sun_elevation / sun_direction", "where the system's star is, against the ship: bearing in degrees (0 the nose, clockwise from above), elevation in degrees up from the deck, and the two as one direction for outputs.aim",
                "heading / pitch / roll", "the ship's attitude in degrees: heading 0 is north, clockwise; pitch + is nose up; roll + is right wing down. Near a planet or moon they're against its surface, farther out against the system",
                "target", "the selected target (.name, .distance in metres, .speed, .closing in m/s, and .direction() giving right, up, fwd from the ship), or nil",
                "block(label)", "the first logic block with that Tag label, or nil (see block)",
                "blocks([label])", "every block with that label, or every labelled block");
            Global("block", "A logic block found with ship.block(label), inputs.block(i) or outputs.block(i).",
                "name / kind / type", "its Tag label, the kind of block, its game type",
                "state", "its value, 0 to 1",
                "on", "read or set: is it on",
                "set(value)", "sets it (a number from 0 to 1, or true/false)",
                "toggle()", "flips it",
                "read(name)", "one of its readouts (a thruster's thrust, a tank's level...)",
                "values()", "every readout it has, as a table");
            Global("inputs", "A Lua Computer's inputs. i is a port name (see ports), or a number: the declared input ports in " +
                             "order once there are any, else the links in the order they were made.",
                "count", "how many",
                "get(i)", "the value: the block's state, or the readout its port reads",
                "on(i)", "is it on (above 0.5)",
                "name(i)", "the linked block's kind",
                "block(i)", "the linked block (see block)");
            Global("outputs", "A Lua Computer's outputs. i is a port name or a number, as for inputs.",
                "count / get(i) / on(i) / name(i) / block(i)", "as for inputs",
                "set(i, value)", "sends a value (a number from 0 to 1, or true/false) to that block",
                "angle(i, degrees)", "turns the rotors and hinges there to that angle of their own",
                "aim(i, direction)", "turns the rotors and hinges there to face a direction (ship.sun_direction, or one from the aim part)",
                "all(value)", "sends it down every link");
            Global("keys", "The keyboard and mouse buttons. While a menu is open (the game's or this screen) " +
                           "every key reads as up and no events fire, so typing doesn't fly the ship.",
                "down(key)", "is it held now",
                "pressed(key) / released(key)", "did it go down / come up since this script last asked (a tap between ticks still counts)",
                "key names", "letters, digits (top row; keypad5 for the number pad), space, enter, esc, tab, backspace, up, down, " +
                             "left, right, f1-f15, shift, ctrl, alt (either side), leftshift..., mouse0-mouse6, or a Unity KeyCode name");
            Global("player", "You, as this script's ship sees you (single-player: always this machine's camera). " +
                             "The ship's axes are its pilot seat's when it has one, else the ship's own.",
                "seated", "sitting in a seat of this ship",
                "aboard", "seated in it or standing on it",
                "third_person", "the camera is in third person (it orbits the ship, so look() gives the orbit, not your head)",
                "look()", "yaw, pitch: degrees from the ship's forward; yaw + right, pitch + up",
                "aim()", "the look direction along the ship's right, up and forward (three numbers, -1 to 1)");
            Global("joystick", "Joysticks, HOTAS and gamepads, as the game sees them: up to 4 devices, 28 axes and 20 buttons each.",
                "count", "how many are connected",
                "name(n)", "device n's name",
                "axis(n, a)", "axis a (1-28) of device n, -1 to 1",
                "button(n, b)", "is button b (1-20) of device n held",
                "moving(n)", "every axis away from rest and every held button, as text: handy for finding which number is which");
            Global("ports", "Named link slots, so a program never depends on link order. Declare them, then put linked blocks in them " +
                            "with the link tool (it asks which port) or the Links tab. Saved in the computer. Channels are two-way " +
                            "between two linked Lua Computers and carry whole messages.",
                "declare{ inputs = {...}, outputs = {...}, displays = {...}, channels = {...} }", "the ports this program has, by name (adds to any declared before)",
                "send(port, msg)", "a message (number, text, true/false, or a table of them) to the computer at the other end of a channel; false if it isn't connected",
                "last(port)", "the last message that came in on a channel, or nil",
                "linked(port)", "the name of what's in a port, or nil",
                "list()", "every declared port: { name, kind, linked }");
            Global("screen", "On a text screen's script only.",
                "text", "what the screen shows; setting it changes the picture, not the saved text");
            Global("pilot", "Flight input added to yours while you fly the ship from its seat (never under the autopilot).",
                "move(right, up, forward)", "held until changed; each -1 to 1",
                "turn(pitch, yaw, roll)", "the same for turning",
                "mode", "standard, boost, cruise, warp or dropoff; set boost, cruise or standard",
                "release()", "let go of everything",
                "flying / autopilot", "whether you're flying it, and whether the autopilot has it");
            Global("helm", "The ship computer linked into this Lua Computer (link a Spaceship Computer to it). Without that link everything here reads 0.",
                "linked", "a ship computer is linked into this computer",
                "pilot", "someone is flying from it",
                "move()", "the pilot's own right, up, forward, each -1 to 1",
                "turn()", "the pilot's own pitch, yaw, roll",
                "key(name)", "a key, only while someone is flying from this helm",
                "mode", "standard, boost, cruise, warp or dropoff",
                "yoke", "a Flight Yoke is linked with this computer: only whoever flies from that yoke is the pilot",
                "button(name)", "the linked yoke's fire, fire2, gear, hotkey1 to hotkey4, while someone flies from it");
            Global("matter", "The digital matter network this computer runs. Its stores are the Storage Units, crates and tanks linked into the computer; nothing is moved, their contents count as the network's stock.",
                "stores", "how many stores are on the network",
                "stock()", "everything held, as a table: kind = amount",
                "count(kind)", "how much of one kind",
                "claim(link)", "that link in is an intake or outlet, not a store (say it every tick)",
                "send(kind, n, link)", "up to n of a kind out of the stores into the block in that link in; returns how much went",
                "take(link, n)", "up to n of whatever that block holds into the stores; returns how much came");
            Global("machines", "A machine linked into this computer, beyond reading it. link is which link in (1 is the first block linked). Only assemblers so far.",
                "status(link)", "idle, building, waiting for parts, stalled or off; nil when that link isn't an assembler",
                "queued(link)", "true while its build queue has anything in it",
                "build(link, what, n)", "adds n of a schematic, by the name its window shows, to the queue",
                "clear(link)", "empties the queue");
            Global("display", "The computer's first display: its first declared display port (see ports), else its first linked monitor or display surface. Coordinates are canvas units from the top left, " +
                              "240 tall. Colours: names (green, amber, red, blue, cyan, white, grey, dim, black), \"#rrggbb\", or 0xrrggbb. " +
                              "Drawing stays until clear(): clear first in tick to animate.",
                "present / surface", "is it there, and is it a see-through display surface",
                "width / height", "the canvas size",
                "crt / glow", "the CRT look (scanlines, bent edges; off unless set), and the glass brightness (about 1 plain, higher glows)",
                "tint / backdrop", "the monitor's paint as \"#rrggbb\", and how solid its background is (0 see-through to 1 solid)",
                "clear([color])", "wipes it: with no colour, back to the monitor's tinted see-through background (see-through on a surface)",
                "rect(x, y, w, h, color)", "a filled box",
                "box(x, y, w, h, color, thickness)", "an outline",
                "line(x1, y1, x2, y2, color, thickness)", "a line",
                "arc(x, y, r, from, to, color, thickness)", "part of a ring; degrees clockwise from straight up",
                "ring(x, y, r, color, thickness)", "a whole ring",
                "circle(x, y, r, color)", "a filled circle",
                "tri(x1, y1, x2, y2, x3, y3, color)", "a filled triangle",
                "bar(x, y, w, h, fill, color, back)", "a level bar, fill 0 to 1",
                "text(x, y, s, color, size, align, font)", "text with its top at y; align left, center or right; font code, display or text",
                "measure(s, size, font)", "how wide a text would be",
                "button(name, x, y, w, h, label, color)", "a touch button: lit while aimed at; touching it passes its name to on_touch",
                "hover()", "x, y where the player aims on this monitor, or nil (only while the script has on_touch)");
            Global("displays", "The computer's displays: by display port name, or by number (the declared display ports once there are any, else link order).",
                "count", "how many",
                "get(i)", "a display port's name, or a number (see display)");
            Global("anim", "Poses and clips for the ship's rotators, hinges, pistons and rails, saved in the computer. " +
                           "A joint's value is 0 to 1 across its range.",
                "joints()", "the list: id, name, kind, value (and angle for rotators)",
                "get(joint) / set(joint, v)", "a joint's value by its Tag label, its default name or its id",
                "capture(name [, joints])", "saves where the joints are now as a pose",
                "poses() / clips()", "the names",
                "forget(name)", "deletes a pose or clip",
                "clip(name, keys [, loop])", "keys: { {0, 'rest'}, {0.5, 'up', 'smooth'} } (time, pose, ease)",
                "play(name [, opts])", "opts: loop, speed, layer, fade (seconds), restart",
                "stop([name [, fade]])", "fades a clip out (all with no name, and the gait)",
                "pose(name [, seconds [, ease]])", "moves to a pose from wherever the joints are",
                "playing(name) / speed(name, s) / time(name [, t])", "is it playing, its speed, its time",
                "gait{ walk=, stride=, idle=, run=, run_stride=, run_at=, turn=, turn_step=, fall=, land=, land_speed=, land_time=, reach=, weight=, layer= }",
                "walks the clips from the ship's own movement, so the feet keep pace with the ground",
                "gait() / gait(false)", "the gait's state (state, speed, forward, side, turn, grounded, clearance, phase, impact, land), or stop it",
                "eases", "smooth (default), linear, in, out, step");
            Global("apps", "The Ship OS apps installed on this computer (the tabs lib\\shipos.lua runs). On computers only. " +
                           "Not the apps ticked onto a memory unit's firmware: see the guide Memory units: programs.",
                "slots / used / fresh", "how many it holds, how many are in, and whether it never had any",
                "list()", "the installed apps: { id, size } each, in install order",
                "available()", "the apps folder: { id, about, size, installed } each",
                "install(id)", "true, or false and why; installing again updates the app and keeps its data",
                "remove(id)", "true if it was installed (its data goes with it)",
                "load(id)", "the app compiled into its own environment, not run; nil and the error when it doesn't compile");
            Global("bus", "Ship buses: named sets of values any computer on the ship can publish to and read, with no links. " +
                          "The ship's mainframe hosts them: without one running and powered they are quiet (reads give nothing, writes are dropped).",
                "ok / why", "whether this ship's buses work, and why not",
                "set(name, field, value)", "one value on a bus (nil removes it)",
                "publish(name, table)", "several at once: every key of the table",
                "get(name, field)", "one value, or nil",
                "read(name)", "a copy of the whole bus as a table (empty when quiet)",
                "list()", "the names of this ship's buses");
            Global("board", "This computer's own circuit as a small picture, for a monitor in the world (the terminal part draws it).",
                "view()", "the picture: { kind, cols, rows, parts = { { x, y, w, h, color, edge } }, wires = { { x1, y1, x2, y2 } }, lines } in board squares",
                "open()", "opens the editor on this computer, as using the computer block does");
            Global("mainframe", "On a mainframe's own program only: what the mainframe measures.",
                "racks", "how many racks it has",
                "capacity / steps / load", "the Lua steps a second it can run, how many it runs now, and the two as a share (1 is full)",
                "draw", "the power it draws",
                "unpowered", "true when the ship has run out of power",
                "terminals", "how many terminals are on it");
            Global("upgrades", "What upgrade chips on the computer's board let a program do. On computers only.",
                "overcharge(port, throttle, boost)", "runs the thrusters in that link out past full power; true, or false and why (it needs an Overcharge chip)");
            NoteBuiltins();
        }
    }
}
