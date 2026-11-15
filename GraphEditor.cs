using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace EvoCore
{
    // The circuit editor: a screen of its own, filling the game's window. It opens from using a Lua Computer, from
    // the Circuits list in the Scripts tab (Mod Settings, F11), or `get EvoCore.Graphs.OpenCanvas("name")`;
    // Esc closes it. While it's open it holds the game's in-menu flag, as Mod Settings does, so the mouse and keys
    // don't fly the ship. Pick a .circuit on the left; nodes are boxes with inputs on the left edge and outputs on the
    // right. Saving writes the .circuit text (Graphs.Write, with each node's place as at=x,y), and every computer
    // running it reloads within a second, as with any other save. Unsaved edits stay while the editor is closed.
    //
    //   drag from an output (right edge) to an input (left edge)   wire them; an input takes one wire, a new one replaces it
    //   drag a wired input away                           unplug it (drop it on another input to move it)
    //   drag a node by its title                          move it; click a node to select it, Delete removes it
    //   right-click empty space                           the node menu (type to search)
    //   right or middle drag / mouse wheel                pan / zoom
    //   Ctrl+S                                            save
    // With the TileNodes setting on (the default) a node is a fixed tile and the picked node's settings are in a panel
    // beside the canvas; off, unwired inputs and settings are typed into the node itself. Everything is drawn with
    // IMGUI by hand: Unity's own node tools only exist inside the Unity editor.
    public static partial class Graphs
    {
        // Opens the circuit editor on scripts\<name>.circuit.
        public static string OpenCanvas(string name)
        {
            var path = Path.Combine(Lua.ScriptsDir, name + ".circuit");
            if (!File.Exists(path)) return "no such circuit: " + path;
            Canvas.Open(path);
            Canvas.ShowGraph();
            Canvas.Show();
            return "opened " + name + ".circuit";
        }

        // Opens the Computer screen on its Script tab.
        public static void OpenScriptTab()
        {
            Canvas.ShowScript();
            Canvas.Show();
        }


        internal static class Canvas
        {
            // ---- The screen ----

            static bool open, blockingGame;
            static readonly System.Reflection.PropertyInfo inMenu = HarmonyLib.AccessTools.Property(typeof(PlayerState), nameof(PlayerState.InMenu));
            static readonly System.Reflection.MethodInfo closeSettings = HarmonyLib.AccessTools.Method("ModSettings.Mod:Close");
            internal static bool IsOpen => open;

            internal static void Show()
            {
                if (open) return;
                try { closeSettings?.Invoke(null, null); } catch { }   // one window at a time
                open = true;
                // The game's own in-menu flag stops the camera and movement and frees the mouse, as its menus do.
                blockingGame = !PlayerState.InMenu && inMenu?.GetSetMethod(true) != null;
                if (blockingGame) inMenu.SetValue(null, true, null);
            }

            internal static void Hide()
            {
                if (!open) return;
                open = false;
                menuOpen = false;
                askThen = null;
                drag = Drag.None;
                GUIUtility.keyboardControl = 0;
                if (blockingGame && PlayerState.InMenu) inMenu.SetValue(null, false, null);
                blockingGame = false;
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }

            // Escape, after the game's Update (which ignores it while we hold the in-menu flag): closes the node menu
            // if it's open, else the editor (which asks first when the graph has unsaved changes). The game's look is prepared here too: copying its sprites needs the GPU,
            // which OnGUI shouldn't touch.
            internal static void LateTick()
            {
                if (open && !GameLook.Ready) GameLook.Prepare();
                if (!open || !Input.GetKeyDown(KeyCode.Escape)) return;
                if (askThen != null) askThen = null;
                else if (choiceNode != null) choiceNode = null;
                else if (menuOpen) menuOpen = false;
                else Close();
            }

            // ---- Leaving a graph with unsaved changes: ask first ----

            static string askDoing;   // what was about to happen: "close the editor", "open x.graph"
            static bool askKeeps;     // closing keeps the changes in the editor; opening another graph drops them
            static Action askThen;    // what to go on with once answered; null when nothing is being asked
            static GUIStyle askTitle, askText;

            // True when it's fine to go ahead now. With unsaved changes it asks instead, and runs `then` on the answer.
            static bool Leave(string doing, bool keeps, Action then)
            {
                if (!Dirty) return true;
                askDoing = doing;
                askKeeps = keeps;
                askThen = then;
                menuOpen = false;
                choiceNode = null;
                drag = Drag.None;
                GUIUtility.keyboardControl = 0;
                return false;
            }

            static void Close()
            {
                // Nothing unsaved here but something on the other tab: ask about that one.
                if (!Dirty && away != null && away.dirty)
                {
                    Side(!logicSide);
                    if (OnBoardTabs) tab = logicSide ? Tab.Logic : Tab.Graph;
                }
                if (Leave("close the editor", true, Hide)) Hide();
            }

            enum Answer { Save, Dont, Back }

            static void Answered(Answer answer)
            {
                var then = askThen;
                askThen = null;
                if (answer == Answer.Back) return;
                if (answer == Answer.Save) { Save(); if (Dirty) return; }   // couldn't save: the message line says why
                else if (!askKeeps) Load();   // back to the saved file, so nothing is left to ask about
                then();
            }

            static Rect AskRect(out Rect save, out Rect dont, out Rect back)
            {
                const float w = 620, h = 190, bw = 180, bh = 34, gap = 15;
                var r = new Rect(Mathf.Round(screen.center.x - w / 2), Mathf.Round(screen.center.y - h / 2), w, h);
                var x = r.center.x - (3 * bw + 2 * gap) / 2;
                var y = r.yMax - bh - 18;
                save = new Rect(x, y, bw, bh);
                dont = new Rect(x + bw + gap, y, bw, bh);
                back = new Rect(x + 2 * (bw + gap), y, bw, bh);
                return r;
            }

            // The question's clicks and keys, before the screen under it sees them. True when the event was its.
            static bool AskInput()
            {
                if (askThen == null) return false;
                var e = Event.current;
                if (e.type == EventType.Layout || e.type == EventType.Repaint) return false;
                AskRect(out var save, out var dont, out var back);
                if (e.type == EventType.MouseDown && e.button == 0)
                {
                    if (save.Contains(e.mousePosition)) Answered(Answer.Save);
                    else if (dont.Contains(e.mousePosition)) Answered(Answer.Dont);
                    else if (back.Contains(e.mousePosition)) Answered(Answer.Back);
                }
                else if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)) Answered(Answer.Save);
                e.Use();
                return true;
            }

            // Drawn last, over the dimmed screen. Styles draw it directly: no controls, so nothing under it shifts.
            static void AskDraw()
            {
                if (askThen == null || Event.current.type != EventType.Repaint) return;
                if (askTitle == null)
                {
                    askTitle = new GUIStyle(GUI.skin.label) { fontSize = 17, alignment = TextAnchor.UpperCenter, richText = false };
                    askText = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.UpperCenter, wordWrap = true, richText = false };
                }
                var old = GUI.color;
                GUI.color = new Color(0, 0, 0, 0.6f);
                GUI.DrawTexture(screen, Texture2D.whiteTexture);
                GUI.color = old;
                var r = AskRect(out var save, out var dont, out var back);
                Sliced(r, GameLook.Body, GameLook.BodyBorder);
                var mouse = Event.current.mousePosition;
                askTitle.Draw(new Rect(r.x + 20, r.y + 18, r.width - 40, 26), new GUIContent(Name + ".circuit has unsaved changes"), false, false, false, false);
                var body = "Computers keep running the saved version until you save. " +
                    (askKeeps ? "If you close without saving, the changes stay here in the editor, but are lost when you quit the game."
                              : "To " + askDoing + ", save them or throw them away.") +
                    "\nEnter saves, Escape goes back.";
                askText.Draw(new Rect(r.x + 24, r.y + 52, r.width - 48, 70), new GUIContent(body), false, false, false, false);
                var button = GUI.skin.button;
                button.Draw(save, new GUIContent("Save"), save.Contains(mouse), false, false, false);
                button.Draw(dont, new GUIContent(askKeeps ? "Close without saving" : "Throw away changes"), dont.Contains(mouse), false, false, false);
                button.Draw(back, new GUIContent("Go back"), back.Contains(mouse), false, false, false);
            }

            // ---- The Computer screen: the game's window look around its tabs ----

            enum Tab { Graph, Logic, Script, Nodes, Anim, Links, Hardware, Help }
            static Tab tab;
            internal static void ShowScript() => tab = Tab.Script;
            internal static void ShowGraph() => tab = logicSide ? Tab.Logic : Tab.Graph;

            // ---- Two documents (2026-11-15, the user: "a separate circuit and logic tab rather than circuit turning
            // into logic"). The Circuit tab holds the board's circuit and the Logic tab a program's inside, each
            // with its own view, picks and undo. The editor works on one at a time: the fields below (file, graph,
            // saved...) are the showing tab's, and the other tab's wait in `away`. ----
            class Doc
            {
                public string file, saved = "", current, rateText = "";
                public Graph graph;
                public DateTime fileTime;
                public Vector2 pan = new Vector2(20, 20);
                public float zoom = HomeZoom;
                public int selected = -1, seenVersion;
                public bool dirty;
                public readonly List<int> picked = new List<int>();
                public readonly List<string> undo = new List<string>(), redo = new List<string>();
            }
            static Doc away;         // the other tab's document; null: nothing opened there yet
            static bool logicSide;   // the fields hold a program's logic (the Logic tab's document)

            // Makes the board's circuit (false) or the program's logic (true) the document being worked on.
            static void Side(bool logic)
            {
                if (logicSide == logic) return;
                var here = new Doc { file = file, graph = graph, saved = saved, current = current, rateText = rateText, fileTime = fileTime, pan = pan, zoom = zoom, selected = selected, seenVersion = seenVersion, dirty = Dirty };
                here.picked.AddRange(picked); here.undo.AddRange(undo); here.redo.AddRange(redo);
                var to = away ?? new Doc();
                file = to.file; graph = to.graph; saved = to.saved; current = to.current; rateText = to.rateText; fileTime = to.fileTime;
                pan = to.pan; zoom = to.zoom; selected = to.selected; seenVersion = to.seenVersion;
                picked.Clear(); foreach (var id in to.picked) picked.Add(id);
                undo.Clear(); undo.AddRange(to.undo);
                redo.Clear(); redo.AddRange(to.redo);
                away = here;
                logicSide = logic;
                menuOpen = false;
                choiceNode = null;
                drag = Drag.None;
                pickedComment = editingComment = null;
                message = "";
                GUIUtility.keyboardControl = 0;
            }
            static bool OnBoardTabs => tab == Tab.Graph || tab == Tab.Logic;
            internal static void ShowAnim() => tab = Tab.Anim;
            internal static void ShowHardware() => tab = Tab.Hardware;
            internal static void ShowHelp() => tab = Tab.Help;
            // For DevBridge: picks one part of the open circuit, as a click on it would (0: the first part).
            public static string PickNode(int id)
            {
                if (graph == null || graph.Nodes.Count == 0) return "no circuit open";
                if (id == 0) id = graph.Nodes.Keys.Min();
                if (!graph.Nodes.ContainsKey(id)) return "no such part; it has " + string.Join(", ", graph.Nodes.Keys.Select(k => k.ToString()).ToArray());
                tab = logicSide ? Tab.Logic : Tab.Graph;
                selected = id;
                picked.Clear();
                picked.Add(id);
                return "picked U" + id + " " + graph.Nodes[id].Type.Name;
            }
            internal static void Say(string text) => message = text;   // a line under the canvas

            static Rect screen;
            const float TitleH = 46;
            static GUIStyle titleText, titleTag, readout;

            internal static void OnGui()
            {
                if (!open || !GameLook.Ready) return;
                var old = GUI.skin;
                GUI.skin = GameLook.Skin();
                try { DrawScreen(); }
                finally { GUI.skin = old; }
            }

            static void DrawScreen()
            {
                var w = Mathf.Min(Screen.width - 60, 1800f);
                var h = Screen.height - 60f;
                screen = new Rect((Screen.width - w) / 2, (Screen.height - h) / 2, w, h);
                var e = Event.current;
                MakeFrameStyles();
                if (AskInput()) return;
                if (e.type == EventType.Repaint)
                {
                    Sliced(new Rect(screen.x, screen.y + TitleH - 6, screen.width, screen.height - TitleH + 6), GameLook.Body, GameLook.BodyBorder);
                    Sliced(new Rect(screen.x, screen.y, screen.width, TitleH), GameLook.TitleBar, GameLook.TitleBorder);
                }

                // The title in the game's font, then the computer's own tag in its hologram font.
                var title = new GUIContent("Lua Computer");
                var titleW = titleText.CalcSize(title).x;
                GUI.Label(new Rect(screen.x + 18, screen.y, titleW + 4, TitleH), title, titleText);
                var what = OnBoardTabs ? (file != null ? Name + ".circuit" : tab == Tab.Logic ? "logic" : "circuits") : tab == Tab.Script ? "scripts" : tab == Tab.Anim ? "animation" : tab == Tab.Help ? "help" : tab == Tab.Links ? "links" : tab == Tab.Hardware ? "hardware" : "nodes";
                GUI.Label(new Rect(screen.x + 30 + titleW, screen.y + 1, 700, TitleH), "// " + what.ToUpperInvariant(), titleTag);

                // The close cross, drawn like the game's.
                var x = new Rect(screen.xMax - TitleH - 4, screen.y, TitleH, TitleH);
                if (e.type == EventType.Repaint)
                {
                    var c = x.center;
                    const float k = 9f;
                    var colour = x.Contains(e.mousePosition) ? new Color(0.72f, 0.18f, 0.12f) : new Color(0.16f, 0.16f, 0.17f);
                    Line(c + new Vector2(-k, -k), c + new Vector2(k, k), 5, colour);
                    Line(c + new Vector2(-k, k), c + new Vector2(k, -k), 5, colour);
                }
                if (GUI.Button(x, GUIContent.none, GUIStyle.none)) { Close(); return; }

                GUILayout.BeginArea(new Rect(screen.x + 18, screen.y + TitleH + 12, screen.width - 36, screen.height - TitleH - 26));
                GUILayout.BeginHorizontal();
                foreach (Tab t in Enum.GetValues(typeof(Tab)))
                    if (GUILayout.Toggle(tab == t, TabName(t), GameLook.TabStyle(), GUILayout.Width(120)) && tab != t)
                    {
                        tab = t;
                        menuOpen = false;
                        GUIUtility.keyboardControl = 0;
                    }
                GUILayout.FlexibleSpace();
                var state = Readout(out var lit);
                readout.normal.textColor = lit;
                GUILayout.Label(state, readout, GUILayout.Height(34));
                GUILayout.EndHorizontal();
                GUILayout.Space(10);
                switch (tab)
                {
                    case Tab.Graph: case Tab.Logic: Draw(); break;
                    case Tab.Script: Lua.DrawScriptEditor(screen.height - 420); break;
                    case Tab.Nodes: NodeEditor.Draw(screen.height - 400); break;
                    case Tab.Anim: AnimEditor.Draw(screen.height - 330); break;
                    case Tab.Help: Help.Draw(screen.height - 230); break;
                    case Tab.Links: LinksEditor.Draw(screen.height - 260); break;
                    case Tab.Hardware: HardwareEditor.Draw(screen.height - 260); break;
                }
                GUILayout.EndArea();
                AskDraw();
            }

            // The status readout, in the hologram font: is the open graph running, failing, or waiting for a computer.
            // A tab's name; the two document tabs get a star while they hold unsaved changes.
            static string TabName(Tab t)
            {
                if (t != Tab.Graph && t != Tab.Logic) return t.ToString();
                var showing = (t == Tab.Logic) == logicSide;
                return (t == Tab.Graph ? "Circuit" : "Logic") + ((showing ? Dirty : away != null && away.dirty) ? " *" : "");
            }

            static string Readout(out Color colour)
            {
                if (OnBoardTabs && file != null)
                {
                    if (compileStatus.Contains("Won't run")) { colour = new Color(1f, 0.42f, 0.35f); return "FAULT"; }
                    if (Lua.StatusOf(file).Count > 0) { colour = new Color(0.45f, 1f, 0.55f); return "ONLINE"; }
                    colour = new Color(0.7f, 0.72f, 0.75f);
                    return "STANDBY";
                }
                colour = new Color(0.7f, 0.72f, 0.75f);
                return "READY";
            }

            static void MakeFrameStyles()
            {
                MakeTextures();
                if (titleText != null) return;
                titleText = new GUIStyle(GUI.skin.label) { font = GameLook.TitleFont, fontSize = 21, alignment = TextAnchor.MiddleLeft };
                titleText.normal.textColor = new Color(0.17f, 0.17f, 0.18f);
                titleTag = new GUIStyle(GUI.skin.label) { font = GameLook.DisplayFont, fontSize = 13, alignment = TextAnchor.MiddleLeft };
                titleTag.normal.textColor = new Color(0.3f, 0.3f, 0.32f);
                readout = new GUIStyle(GUI.skin.label) { font = GameLook.DisplayFont, fontSize = 15, alignment = TextAnchor.MiddleRight, padding = new RectOffset(0, 8, 0, 0) };
            }

            // A texture drawn 9-slice: its border keeps its size, the middle stretches.
            static readonly Dictionary<Texture2D, GUIStyle> sliced = new Dictionary<Texture2D, GUIStyle>();
            static void Sliced(Rect r, Texture2D t, RectOffset border)
            {
                if (t == null) return;
                if (!sliced.TryGetValue(t, out var style))
                {
                    style = new GUIStyle { border = border ?? new RectOffset(0, 0, 0, 0) };
                    style.normal.background = t;
                    sliced[t] = style;
                }
                style.Draw(r, false, false, false, false);
            }

            // The Scripts tab's Graphs mode: the list, opening the editor on a pick.
            internal static void DrawLauncher()
            {
                GUILayout.Label("Circuits open in the circuit editor, a screen of its own. Using a Lua Computer that runs a circuit opens it too.");
                GUILayout.BeginHorizontal();
                DrawList(true);
                GUILayout.BeginVertical();
                GUI.enabled = file != null;
                if (GUILayout.Button(file != null ? $"Open the editor on {Name}.circuit" : "Pick a circuit", GUILayout.Width(260))) Show();
                GUI.enabled = true;
                if (message != "") GUILayout.Label(message);
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();
            }

            static int seenVersion;
            static string file;                 // full path of the open graph, or null
            static Graph graph;
            static string saved = "", message = "", newName = "", rateText = "";
            static DateTime fileTime;
            static Vector2 listScroll, luaScroll;
            static bool showLua;

            // The view: screen = canvas * zoom + pan, in the canvas area's own pixels.
            static Vector2 pan = new Vector2(20, 20);
            const float HomeZoom = 1.15f;   // the view a graph opens at: text big enough to read
            const float SquareZoom = 1.7f;  // square parts are small: they open closer
            static float zoom = HomeZoom;

            enum Drag { None, Node, Wire, Pan, Box, Comment, Resize, Place, Panel }
            static Drag drag;
            static Vector2 dragStart;
            static bool dragMoved;
            static int dragNode, wireNode;
            static string wirePort;

            static bool menuOpen;
            static (int node, string port)? pendingWire;   // a wire dropped on empty space, waiting for the node it opens the menu for
            static Vector2 menuAt;
            static string menuSearch = "";
            static Vector2 menuScroll;
            // The canvas's last real size. Every IMGUI event comes after a Layout pass in which a GUILayout rect is a 1x1
            // placeholder, so anything worked out then (the menu's place, once) is wrong for the click that follows.
            static Rect canvasView;
            static bool menuBarDrag;
            static float menuBarGrab;

            static int selected = -1, pendingDelete = -1;     // selected: the node whose help shows below the canvas
            static readonly HashSet<int> picked = new HashSet<int>();   // the selected nodes
            static Dictionary<int, Vector2> dragFrom = new Dictionary<int, Vector2>();   // moving nodes' places at the drag's start
            static Vector2 boxStart, lastMouse, commentFrom, commentSizeFrom;
            static Comment dragComment, pickedComment, editingComment, pendingDeleteComment;
            static bool deletePicked;
            const string CommentField = "EvoCoreGraphCommentTitle";
            // A menu entry that makes a comment box rather than a node.
            static readonly NodeType CommentEntry = new NodeType { Name = "comment box", Category = "Layout", Help = "a labelled box behind parts, to group and explain them; drag its title to move it with what's inside, its corner to resize, double-click the title to rename" };
            static string compiledFrom, compileStatus = "", compiledLua = "";

            const float NodeW = 200, Head = 24, Row = 22, Port = 11;
            const string MenuSearch = "EvoCoreGraphMenuSearch";
            static readonly Regex validName = new Regex(@"^[\w\-. ]+$");

            static GUIStyle label, labelRight, head, field, code;
            static float stylesFor = -1;

            static string Name => Path.GetFileNameWithoutExtension(file);
            static bool Dirty => graph != null && Write(graph, Name) != saved;

            static void Draw()
            {
                Side(tab == Tab.Logic);
                HandleKeys();
                GUILayout.BeginHorizontal();
                DrawList(false);
                GUILayout.BeginVertical();
                if (file == null) GUILayout.Label(logicSide ? "No program is open. Double-click a program's name on the board (Circuit tab) to open its logic here, or pick one under Programs on the left."
                                                            : "Pick a circuit on the left, or make a new one. A Lua Computer labelled `name` runs name.circuit (before name.lua).");
                else if (graph == null) GUILayout.Label(message);
                else DrawEditor();
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();
                Snapshot();
                AutoRun();
            }

            // ---- Auto-run: saves, so computers reload, a moment after the last change. Off unless switched on,
            // because a reload starts the graph again: its timers, counters and latches go back to the start. ----

            const float AutoRunDelay = 1f;
            const string AutoRunDoc = "Auto-run: saves a moment after each change, as long as the circuit compiles, so computers run it straight away. Each save starts the circuit again: timers, counters and latches go back to the start.";
            static string autoTried;   // the text a save failed on: not tried again until it changes
            static bool overAutoRun;

            static bool AutoRunHeld => compileStatus.Contains("Won't") || graph.Nodes.Count == 0;

            static void AutoRun()
            {
                if (!Core.GraphAutoRun || graph == null || askThen != null || drag != Drag.None || Event.current.type != EventType.Repaint) return;
                if (Time.realtimeSinceStartup - lastStep < AutoRunDelay) return;
                var text = Write(graph, Name);
                if (text == saved || text != compiledFrom || text == autoTried || AutoRunHeld) return;
                Save();
                if (Dirty) autoTried = text;
                else message = "Auto-run s" + message.Substring(1);
            }

            // ---- The file list ----

            // The graphs in the scripts folder; from the Scripts tab (launch) a pick also opens the editor.
            // In folding groups with a count each, and a Find box across all of them (2026-11-15, the user: "everything
            // is just one massive list and is hard to read"). What the ship logic converter made and each computer's
            // own circuit have groups of their own, shut until wanted, so the circuits you made yourself stand apart.
            static string listFind = "";
            static readonly HashSet<string> listOpen = new HashSet<string> { "Circuits", "Programs", "Scripts", "Your parts", "Named joints" };
            internal const float SideListW = 220;
            static GUIStyle listRow, listGroup;
            const float ListW = 220;

            static string ListKind(string name) =>
                System.Text.RegularExpressions.Regex.IsMatch(name, @"^computer [0-9a-f]{6}$") ? "Computers" :
                System.Text.RegularExpressions.Regex.IsMatch(name, @" logic( -?\d+-\d+)?$") ? "Ship logic" : "";

            // A short explanation under a control: wrapped, a little smaller than a label, still easy to read.
            static GUIStyle smallNote;
            internal static GUIStyle SmallNote()
            {
                if (smallNote != null) return smallNote;
                smallNote = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = true };
                smallNote.normal.textColor = new Color(0.72f, 0.75f, 0.8f);
                return smallNote;
            }

            internal static void ListStyles()
            {
                if (listRow != null) return;
                listRow = new GUIStyle(GUI.skin.label) { fontSize = 12, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, wordWrap = false, padding = new RectOffset(0, 0, 0, 0) };
                listGroup = new GUIStyle(listRow) { fontSize = 10, fontStyle = FontStyle.Bold, padding = new RectOffset(8, 0, 0, 0) };
                listGroup.normal.textColor = new Color(0.62f, 0.65f, 0.7f);
            }

            // The Find row over a list; gives back what is typed.
            internal static string ListFindRow(string find)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Find", GUILayout.Width(34));
                find = GUILayout.TextField(find);
                GUILayout.EndHorizontal();
                return find;
            }

            static bool ListGroup(string name, int count) => ListGroup(name, count, listFind);

            // A group's bar: open or shut by a click, always open while something is typed in Find.
            internal static bool ListGroup(string name, int count, string find)
            {
                ListStyles();
                var listFind = find;
                var open = listFind != "" || listOpen.Contains(name);
                GUILayout.Space(4);
                var r = GUILayoutUtility.GetRect(10, 20, GUILayout.ExpandWidth(true));
                if (Event.current.type == EventType.Repaint) Fill(r, new Color(1, 1, 1, r.Contains(Event.current.mousePosition) ? 0.11f : 0.06f));
                if (GUI.Button(r, $"{(open ? "v" : ">")}  {name.ToUpperInvariant()}   {count}", listGroup) && listFind == "")
                {
                    if (!listOpen.Remove(name)) listOpen.Add(name);
                }
                return open;
            }

            // One file: lit while it's the open one, a green dot while it runs on a computer.
            internal static bool ListRow(string name, bool current, int runs, string tip, bool broken = false)
            {
                ListStyles();
                var r = GUILayoutUtility.GetRect(10, 19, GUILayout.ExpandWidth(true));
                var over = r.Contains(Event.current.mousePosition);
                if (Event.current.type == EventType.Repaint)
                {
                    if (current) Fill(r, new Color(1f, 0.78f, 0.3f, 0.2f));
                    else if (over) Fill(r, new Color(1, 1, 1, 0.07f));
                    if (broken) Tinted(new Rect(r.x + 6, r.y + 6, 7, 7), circle, new Color(1f, 0.45f, 0.35f));
                    else if (runs > 0) Tinted(new Rect(r.x + 6, r.y + 6, 7, 7), circle, new Color(0.45f, 1f, 0.6f));
                }
                if (over) hoverDoc = tip + (runs > 0 ? $"  Running on {runs} computer{(runs == 1 ? "" : "s")}." : "");
                return GUI.Button(new Rect(r.x + 18, r.y, r.width - 18, r.height), name, listRow);
            }

            static void DrawList(bool launch)
            {
                ListStyles();
                GUILayout.BeginVertical(GUILayout.Width(ListW));
                var made = Lua.NewRow("graph");
                if (made != null)
                {
                    Create(made);
                    if (launch && graph != null) Show();
                }
                DrawTemplatePicker();
                listFind = ListFindRow(listFind);
                bool Found(string name) => listFind == "" || name.IndexOf(listFind, StringComparison.OrdinalIgnoreCase) >= 0;
                void Pick(string path) { Open(path); if (launch && Same(path, file)) Show(); }
                void Group(string title, List<string> paths, Func<string, string> tip)
                {
                    paths = paths.Where(p => Found(Path.GetFileNameWithoutExtension(p))).ToList();
                    if (paths.Count == 0 || !ListGroup(title, paths.Count)) return;
                    foreach (var path in paths)
                        if (ListRow(Path.GetFileNameWithoutExtension(path), Same(path, file), Lua.StatusOf(path).Count, tip(path))) Pick(path);
                }

                listScroll = GUILayout.BeginScrollView(listScroll, GUILayout.Height(launch ? 260 : Mathf.Max(360, screen.height - 330)));
                Lua.ComputerListEntry(file, true);
                var circuits = Files().ToList();
                string Kind(string p) => ListKind(Path.GetFileNameWithoutExtension(p));
                Group("Circuits", circuits.Where(p => Kind(p) == "").ToList(), p => Path.GetFileName(p) + ", in the scripts folder.");
                Group("Ship logic", circuits.Where(p => Kind(p) == "Ship logic").ToList(), p => Path.GetFileName(p) + ": made from a ship's own logic by Convert ship's logic.");
                Group("Computers", circuits.Where(p => Kind(p) == "Computers").ToList(), p => Path.GetFileName(p) + ": a computer's own circuit, kept in the scripts folder as a copy.");
                var chips = ChipFiles();
                Group("Programs", chips.Where(p => Kind(p) == "").ToList(), p => Path.GetFileName(p) + ": a program or sub-logic, in the nodes folder.");
                Group("Ship logic programs", chips.Where(p => Kind(p) != "").ToList(), p => Path.GetFileName(p) + ": a ship's logic packed as a program by the converter.");
                // Lua scripts too, so a computer can be given one from here: a pick opens it on the Scripts tab, where
                // "Put on computer" is.
                if (!launch)
                {
                    var scripts = Lua.LuaFiles().Where(p => Found(Path.GetFileNameWithoutExtension(p))).ToList();
                    if (scripts.Count > 0 && ListGroup("Lua scripts", scripts.Count))
                        foreach (var path in scripts)
                            if (ListRow(Path.GetFileNameWithoutExtension(path), false, Lua.StatusOf(path).Count, Path.GetFileName(path) + ": opens on the Script tab."))
                                Lua.OpenPath(path);
                }
                GUILayout.EndScrollView();
                GUILayout.EndVertical();
            }

            static List<string> ChipFiles()
            {
                try { return Directory.GetFiles(NodesDir, "*.circuit").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(); }
                catch { return new List<string>(); }
            }

            static IEnumerable<string> Files()
            {
                try { return Directory.GetFiles(Lua.ScriptsDir, "*.circuit").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(); }
                catch { return Enumerable.Empty<string>(); }
            }

            internal static void Open(string path)
            {
                var logic = IsChipFile(path);
                Side(logic);
                if (OnBoardTabs) tab = logic ? Tab.Logic : Tab.Graph;
                if (Same(path, file)) return;
                if (!Leave("open " + Path.GetFileName(path), false, () => Open(path))) return;
                file = path;
                Load();
                pan = new Vector2(20, 20);
                zoom = Squares ? SquareZoom : HomeZoom;
            }

            static void Load()
            {
                selected = -1;
                menuOpen = false;
                drag = Drag.None;
                try
                {
                    fileTime = File.GetLastWriteTimeUtc(file);
                    graph = Parse(File.ReadAllText(file));
                    PlaceUnplaced();
                    saved = Write(graph, Name);
                    current = saved;
                    undo.Clear();
                    redo.Clear();
                    picked.Clear();
                    pickedComment = editingComment = null;
                    rateText = graph.Rate.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    message = "";
                }
                catch (GraphException e) { graph = null; message = $"{Path.GetFileName(file)} can't open in the canvas: {e.Message}. Fix it in a text editor and pick it again."; }
                catch (Exception e) { graph = null; message = "Couldn't open it: " + e.Message; }
            }

            static void Create(string name)
            {
                if (name.EndsWith(".circuit", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 8);
                if (name == "" || !validName.IsMatch(name)) { message = "Use letters, numbers, spaces, - _ or . in the name."; return; }
                Side(false);   // a new circuit is a board's
                if (tab == Tab.Logic) tab = Tab.Graph;
                var path = Path.Combine(Lua.ScriptsDir, name + ".circuit");
                if (!Leave((File.Exists(path) ? "open " : "make ") + name + ".circuit", false, () => Create(name))) return;
                var existed = File.Exists(path);
                if (!existed)
                {
                    try
                    {
                        var start = template != null && File.Exists(template) ? File.ReadAllText(template).Replace("{name}", name)
                            : $"# {name}.circuit\nrate 0.1\n";
                        File.WriteAllText(path, start);
                    }
                    catch (Exception e) { message = "Couldn't create it: " + e.Message; return; }
                }
                newName = "";
                file = null;
                Open(path);
                if (!existed && TemplateName(template) == "blank") showGuide = true;   // a blank start: walk them through it
                message = existed ? $"{name}.circuit already exists: opened it." :
                    $"Made {name}.circuit from \"{TemplateName(template)}\". " + (Lua.AttachedComputer != null ? "Put it on the computer with the button above the canvas." : "Open a Lua Computer to put it on one.");
            }

            // ---- Chips: the picked nodes packed into one node, saved in the nodes folder for any graph ----

            static string chipName = "";
            static int unpack = -1;

            // A chip back into its nodes on this board, wired as the chip was: what fed an input pin feeds what the pin
            // fed, what an output pin fed is fed from inside, and each chip setting becomes a constant with this
            // chip's value. The chip file stays, for other boards.
            static void Unpack(int id)
            {
                if (!graph.Nodes.TryGetValue(id, out var chipNode) || chipNode.Type.File == null) return;
                Graph inside;
                try { inside = Parse(File.ReadAllText(chipNode.Type.File)); }
                catch (Exception e) { message = "Couldn't read the chip: " + e.Message; return; }
                // A hand-written chip has no places yet: lay it out on its own board first.
                var board = graph;
                graph = inside;
                PlaceUnplaced();
                graph = board;
                var next = graph.Nodes.Keys.Max() + 1;
                var ids = new Dictionary<int, int>();
                var corner = inside.Nodes.Values.Where(n => !n.Type.Name.StartsWith("chip ")).DefaultIfEmpty().Aggregate(
                    new Vector2(float.MaxValue, float.MaxValue), (m, n) => n == null ? m : Vector2.Min(m, new Vector2(n.X, n.Y)));
                if (corner.x == float.MaxValue) corner = Vector2.zero;
                picked.Clear();
                foreach (var n in inside.Nodes.Values)
                {
                    if (n.Type.Name == "chip in" || n.Type.Name == "chip out") continue;
                    Node copy;
                    if (n.Type.Name == "chip setting")
                    {
                        // This chip's own value for the setting, as a constant.
                        copy = new Node { Id = next, Type = Types["constant"], X = Snap(n.X - corner.x + chipNode.X), Y = Snap(n.Y - corner.y + chipNode.Y), Placed = true };
                        copy.Settings["value"] = SettingOf(chipNode, n.Outs[0]);
                    }
                    else
                    {
                        copy = new Node { Id = next, Type = n.Type, X = Snap(n.X - corner.x + chipNode.X), Y = Snap(n.Y - corner.y + chipNode.Y), Placed = true, Script = n.Script };
                        foreach (var setting in n.Settings) copy.Settings[setting.Key] = setting.Value;
                    }
                    graph.Nodes[next] = copy;
                    ids[n.Id] = next;
                    picked.Add(next);
                    next++;
                }
                string Out(Node n, string port) => n.Type.Name == "chip setting" ? "out" : port;
                foreach (var w in inside.Wires)
                {
                    if (!inside.Nodes.TryGetValue(w.fromNode, out var from) || !inside.Nodes.TryGetValue(w.toNode, out var to)) continue;
                    if (from.Type.Name == "chip in")
                    {
                        // What fed this pin on the board now feeds the node inside directly.
                        foreach (var outer in graph.Wires.Where(x => x.toNode == id && x.toPort == from.Outs[0]).ToList())
                            if (ids.ContainsKey(w.toNode)) graph.Wires.Add((outer.fromNode, outer.fromPort, ids[w.toNode], w.toPort, 0));
                    }
                    else if (to.Type.Name == "chip out")
                    {
                        foreach (var outer in graph.Wires.Where(x => x.fromNode == id && x.fromPort == to.Ins[0]).ToList())
                            if (ids.ContainsKey(w.fromNode)) graph.Wires.Add((ids[w.fromNode], Out(from, w.fromPort), outer.toNode, outer.toPort, 0));
                    }
                    else if (ids.ContainsKey(w.fromNode) && ids.ContainsKey(w.toNode))
                        graph.Wires.Add((ids[w.fromNode], Out(from, w.fromPort), ids[w.toNode], w.toPort, 0));
                }
                graph.Wires.RemoveAll(x => x.fromNode == id || x.toNode == id);
                graph.Nodes.Remove(id);
                selected = -1;
                message = $"Unpacked {chipNode.Type.Name} into {ids.Count} part{(ids.Count == 1 ? "" : "s")} (picked). The {PackWord} itself is still in the add menu.";
            }

            // The two views (Computer rules, 2026-11-14). A circuit is what sits on a computer's board; a program's
            // inside is its logic, where the same node editor is free of the board. Some nodes only belong on a
            // board (links, connectors, displays: they are the computer's own sockets and screens), and a group of
            // nodes packed into one is a program on the board and a sub-logic inside logic.
            internal static bool InLogic => IsChipFile(file);
            static string PackWord => InLogic ? "sub-logic" : "program";
            static readonly HashSet<string> boardOnlyGroups = new HashSet<string> { "Display", "Bus", "Upgrades", "Ship OS" };
            static readonly HashSet<string> boardOnlyNodes = new HashSet<string>
            {
                "input", "output", "port in", "port out", "video out", "device", "device out", "intake", "matter", "outlet", "helm", "flight",
            };
            static bool BoardOnly(NodeType t) => boardOnlyGroups.Contains(t.Category) || boardOnlyNodes.Contains(t.Name);

            static void DrawMakeChip()
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(picked.Count == 1 ? $"Pack this part into a {PackWord}, named" : $"Pack these {picked.Count} parts into a {PackWord}, named", GUILayout.ExpandWidth(false));
                chipName = GUILayout.TextField(chipName, GUILayout.Width(180));
                if (GUILayout.Button("Make " + PackWord, GUILayout.Width(130))) MakeChip();
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }

            // The picked nodes go into nodes\<name>.graph with a chip in pin for each thing wired into them from
            // outside and a chip out pin for each output wired out; here they become one node of that chip, wired the
            // same way.
            static void MakeChip()
            {
                var name = chipName.Trim();
                if (name == "" || !validName.IsMatch(name) || name.Contains(".")) { message = $"Give the {PackWord} a name: letters, numbers, spaces, - or _."; return; }
                if (Types.TryGetValue(name, out var existing)) { message = $"There's already a part, program or sub-logic called \"{name}\"."; return; }
                var path = Path.Combine(NodesDir, name + ".circuit");
                if (File.Exists(path)) { message = $"There's already a file called {name}.circuit in the nodes folder."; return; }
                var sel = picked.Where(graph.Nodes.ContainsKey).ToList();
                if (sel.Count == 0) return;
                if (sel.Any(id => graph.Nodes[id].Type.Name == "lua")) { message = $"A {PackWord} can't hold a lua part yet."; return; }
                if (sel.Any(id => graph.Nodes[id].Type.Category == "Chip")) { message = "The program's own pins can't go into a sub-logic: pick the parts between them."; return; }
                var inSel = new HashSet<int>(sel);
                var chip = new Graph { Rate = graph.Rate };
                foreach (var id in sel) chip.Nodes[id] = graph.Nodes[id];
                foreach (var w in graph.Wires) if (inSel.Contains(w.fromNode) && inSel.Contains(w.toNode)) chip.Wires.Add(w);
                var next = sel.Max() + 1;
                float minX = sel.Min(id => graph.Nodes[id].X), maxX = sel.Max(id => graph.Nodes[id].X) + NodeW, minY = sel.Min(id => graph.Nodes[id].Y);
                var taken = new HashSet<string>();
                string Unique(string n) { var u = n; for (int k = 2; !taken.Add(u); k++) u = n + k; return u; }

                // An input pin per outside output feeding the picked nodes (one pin may feed several of them).
                var outerIn = graph.Wires.Where(w => !inSel.Contains(w.fromNode) && inSel.Contains(w.toNode)).ToList();
                var inPins = new Dictionary<(int, string), (int id, string pin)>();
                var row = 0;
                foreach (var w in outerIn)
                {
                    var key = (w.fromNode, w.fromPort);
                    if (!inPins.TryGetValue(key, out var pin))
                    {
                        pin = (next++, Unique(PortName(w.fromPort)));
                        var node = new Node { Id = pin.id, Type = Types["chip in"], X = Snap(minX - NodeW - 90), Y = Snap(minY + row++ * 80), Placed = true };
                        node.Settings["name"] = pin.pin;
                        node.Settings["kind"] = PortKind(graph.Nodes[w.fromNode], w.fromPort);
                        chip.Nodes[pin.id] = node;
                        inPins[key] = pin;
                    }
                    chip.Wires.Add((pin.id, pin.pin, w.toNode, w.toPort, 0));
                }
                // An output pin per picked output wired out (one pin may feed several outside nodes).
                var outerOut = graph.Wires.Where(w => inSel.Contains(w.fromNode) && !inSel.Contains(w.toNode)).ToList();
                var outPins = new Dictionary<(int, string), string>();
                row = 0;
                foreach (var w in outerOut)
                {
                    var key = (w.fromNode, w.fromPort);
                    if (outPins.ContainsKey(key)) continue;
                    var pinName = Unique(PortName(w.fromPort));
                    var node = new Node { Id = next++, Type = Types["chip out"], X = Snap(maxX + 90), Y = Snap(minY + row++ * 80), Placed = true };
                    node.Settings["name"] = pinName;
                    node.Settings["kind"] = PortKind(graph.Nodes[w.fromNode], w.fromPort);
                    chip.Nodes[node.Id] = node;
                    chip.Wires.Add((w.fromNode, w.fromPort, node.Id, pinName, 0));
                    outPins[key] = pinName;
                }

                try
                {
                    Directory.CreateDirectory(NodesDir);
                    var text = $"# help: made from {sel.Count} part{(sel.Count == 1 ? "" : "s")} of {Name}.circuit (change this line to say what it does)\n" + Write(chip, name);
                    File.WriteAllText(path, text.Replace("\n", Environment.NewLine));
                }
                catch (Exception e) { message = "Couldn't save the chip: " + e.Message; return; }
                var type = LoadChip(path, out var error);
                if (type == null) { message = $"Saved {name}.circuit but it won't load as a chip: {error}"; return; }
                Types[name] = type;
                ScanNodesSoon();

                // On this board: the chip where the nodes were, wired as they were.
                var chipNode = new Node { Id = graph.Nodes.Keys.Max() + 1, Type = type, X = Snap(minX), Y = Snap(minY), Placed = true };
                graph.Wires.RemoveAll(w => inSel.Contains(w.fromNode) || inSel.Contains(w.toNode));
                foreach (var id in sel) graph.Nodes.Remove(id);
                graph.Nodes[chipNode.Id] = chipNode;
                foreach (var pin in inPins) graph.Wires.Add((pin.Key.Item1, pin.Key.Item2, chipNode.Id, pin.Value.pin, 0));
                foreach (var w in outerOut) graph.Wires.Add((chipNode.Id, outPins[(w.fromNode, w.fromPort)], w.toNode, w.toPort, 0));
                picked.Clear();
                picked.Add(chipNode.Id);
                selected = chipNode.Id;
                chipName = "";
                message = $"Made the {PackWord} {name}: {inPins.Count} in, {outPins.Count} out. It's in the add menu under {(InLogic ? "Sub-logic" : "Programs")}; double-click it to open it.";
            }

            // ---- Templates: what a new graph starts as ----

            static string template;          // the chosen template's path; null: the first one
            static bool showTemplates;

            static List<string> Templates()
            {
                try { return Directory.GetFiles(TemplatesDir, "*.circuit").OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(); }
                catch { return new List<string>(); }
            }

            // "2 fuel screen.graph" -> "fuel screen": the number only sets the order.
            static string TemplateName(string path) =>
                path == null ? "empty" : Regex.Replace(Path.GetFileNameWithoutExtension(path), @"^\d+\s*", "");

            static void DrawTemplatePicker()
            {
                var all = Templates();
                if (all.Count == 0) { template = null; return; }
                if (template == null || !all.Any(p => Same(p, template))) template = all[0];
                if (GUILayout.Button("new from: " + TemplateName(template) + (showTemplates ? "  ▴" : "  ▾"), GUI.skin.label)) showTemplates = !showTemplates;
                if (!showTemplates) return;
                foreach (var path in all)
                    if (GUILayout.Button((Same(path, template) ? "  > " : "     ") + TemplateName(path), GUI.skin.label))
                    {
                        template = path;
                        showTemplates = false;
                    }
                GUILayout.Space(6);
            }

            static void Save()
            {
                try
                {
                    var text = Write(graph, Name);
                    File.WriteAllText(file, text.Replace("\n", Environment.NewLine));
                    saved = text;
                    fileTime = File.GetLastWriteTimeUtc(file);
                    message = "Saved " + DateTime.Now.ToString("HH:mm:ss") + (IsChipFile(file) ? ". Everything using this logic updates in a second." : ". Computers running it reload in a second.");
                    Lua.RescanSoon();
                    if (IsChipFile(file)) ScanNodesSoon();
                }
                catch (Exception e) { message = "Couldn't save: " + e.Message; }
            }

            // Another editor saved the file: take its version unless there are edits here.
            static void CheckDisk()
            {
                try
                {
                    if (!File.Exists(file)) { message = "The file is gone from disk; Save writes it again."; return; }
                    // A node file changed: reload, so nodes show their new ports (unless there are edits here).
                    if (seenVersion != Version && !Dirty) { seenVersion = Version; var said = message; Load(); if (message == "") message = said; return; }
                    var time = File.GetLastWriteTimeUtc(file);
                    if (time == fileTime) return;
                    if (Dirty) { fileTime = time; message = "Changed on disk too: Save keeps your version, Revert takes the disk's."; return; }
                    Load();
                    message = "Reloaded: changed on disk.";
                }
                catch { }
            }

            // Nodes from a hand-written file have no place yet: columns by how far they are from the graph's start.
            static void PlaceUnplaced()
            {
                var unplaced = graph.Nodes.Values.Where(n => !n.Placed).ToList();
                if (unplaced.Count == 0) return;
                var depth = graph.Nodes.Keys.ToDictionary(id => id, id => 0);
                for (int pass = 0; pass < graph.Nodes.Count; pass++)
                    foreach (var w in graph.Wires)
                        if (w.fromNode != w.toNode && depth.ContainsKey(w.fromNode) && depth.ContainsKey(w.toNode) && depth[w.toNode] < depth[w.fromNode] + 1 && depth[w.fromNode] < graph.Nodes.Count)
                            depth[w.toNode] = depth[w.fromNode] + 1;
                var rows = new Dictionary<int, float>();
                foreach (var node in unplaced)
                {
                    var column = depth[node.Id];
                    rows.TryGetValue(column, out var y);
                    node.X = column * (NodeW + 70);
                    node.Y = y;
                    node.Placed = true;
                    rows[column] = y + Height(node) + 20;
                }
            }

            // ---- The editor ----

            static void DrawEditor()
            {
                CheckDisk();
                WorkOutNotes();
                // The toolbar (2026-11-15): the file and what is done to it on the left; then three groups under a
                // word each: View (acts on the board), Show (panels on or off, saying which), Run.
                if (barWord == null)
                {
                    barWord = new GUIStyle(GUI.skin.label) { fontSize = 10, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight, padding = new RectOffset(0, 4, 0, 0) };
                    barWord.normal.textColor = new Color(0.62f, 0.65f, 0.7f);
                }
                void Word(string word) { GUILayout.Space(10); GUILayout.Label(word.ToUpperInvariant(), barWord, GUILayout.Width(38), GUILayout.Height(24)); }
                bool Switch(bool on, string name, float width) => GUILayout.Toggle(on, name + (on ? ": on" : ": off"), GUI.skin.button, GUILayout.Width(width));
                GUILayout.BeginHorizontal();
                GUILayout.Label(Name + ".circuit" + (Dirty ? "  (unsaved)" : ""), GUILayout.ExpandWidth(false));
                GUILayout.Space(8);
                GUI.enabled = Dirty;
                if (GUILayout.Button("Save", GUILayout.Width(64))) Save();
                if (GUILayout.Button("Revert", GUILayout.Width(70))) { Load(); message = "Reverted."; }
                GUI.enabled = true;
                Lua.ComputerButtons(file, runner != null);   // run by nothing: the orange bar under this has the button
                var gone = Lua.DeleteButton(file);
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                // A row of its own (2026-11-15): on one row with the file's buttons it ran off a narrower window,
                // which pushed the inspector off the screen's right edge.
                GUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();
                Word("View");
                if (GUILayout.Button(new GUIContent("Reset", "Back to the whole board at its starting size."), GUILayout.Width(64))) { pan = new Vector2(20, 20); zoom = Squares ? SquareZoom : HomeZoom; railsFor = null; }
                if (GUILayout.Button(new GUIContent("Tidy", "Moves parts that sit on top of each other apart (down their column)."), GUILayout.Width(56))) Tidy();
                if (AreaMode && GUILayout.Button(new GUIContent("Lay out", "Lays every part out on the board's grid, column by column. What doesn't fit goes to the board's right."), GUILayout.Width(72))) Pack();
                Word("Show");
                showPreview = Switch(showPreview, "Preview", 104);
                showLua = Switch(showLua, "Lua", 76);
                showGuide = Switch(showGuide, "Guide", 90);
                Word("Run");
                GUILayout.Label("every", GUILayout.Width(38));
                var rate = GUILayout.TextField(rateText, GUILayout.Width(45));
                if (rate != rateText)
                {
                    rateText = rate;
                    if (double.TryParse(rate, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r) && r > 0) graph.Rate = r;
                }
                GUILayout.Label("s", GUILayout.Width(12));
                var auto = Switch(Core.GraphAutoRun, "Auto-run", 112);
                if (auto != Core.GraphAutoRun) { Core.GraphAutoRun = auto; message = auto ? AutoRunDoc : "Auto-run off: Ctrl+S runs your changes."; }
                if (Event.current.type == EventType.Repaint) overAutoRun = GUILayoutUtility.GetLastRect().Contains(Event.current.mousePosition);
                GUILayout.EndHorizontal();
                if (gone != null)
                {
                    message = $"Deleted {Path.GetFileName(file)}: moved to {Path.GetFileName(Path.GetDirectoryName(gone))}\\{Path.GetFileName(gone)}.";
                    file = null;
                    graph = null;
                    return;
                }
                DrawNotOnComputer();

                // A selected lua node's code opens under the canvas.
                Node coding = null;
                if (picked.Count <= 1 && selected >= 0 && graph.Nodes.TryGetValue(selected, out var maybe) && maybe.Type.Name == "lua" && maybe.Type.Source == null) coding = maybe;
                DropDeadWires();

                // As wide as the screen allows, and as tall as leaves room for the lines under it.
                var notOnComputer = runner == null && !Lua.IsMirror(file);
                var height = Mathf.Max(260, screen.height - 320 - (showLua ? 230 : 0) - (coding != null ? CodeH + 26 : 0) - (showGuide ? 225 : 0) - (notOnComputer ? 44 : 0));
                var area = GUILayoutUtility.GetRect(300, 10000, height, height, GUILayout.ExpandWidth(true));
                DrawCanvas(area);
                if (coding != null)
                {
                    GUILayout.Label($"U{coding.Id}'s Lua: inputs.get(1) is in1, outputs.set(1, v) sets out1; tick(dt) and on_input(i, value) run each circuit tick. Its ports: inputs= and outputs= on the part.", Wrapped());
                    var code = Lua.CodeView.Draw(coding.Script ?? "", ref codeScroll, CodeH, "EvoCoreGraphLua", codeError, out _);
                    if (code != (coding.Script ?? "")) coding.Script = code;
                }

                UpdateCompile();
                GUILayout.Label(StatusLine(), Rich());
                if (showGuide) DrawGuide();
                if (hoverDoc != null)
                    GUILayout.Label("<color=#9fd8ff>" + hoverDoc + "</color>", Rich());
                else if (Tiles && picked.Count > 0) { }   // the inspector says it
                else if (picked.Count > 1)
                    GUILayout.Label($"{picked.Count} parts picked.  Drag one: move them.  Ctrl+C copy, Ctrl+D duplicate, Ctrl+G comment box around them, Delete remove.", Wrapped());
                else if (selected >= 0 && graph.Nodes.TryGetValue(selected, out var chipSel) && chipSel.Type.File != null && IsChipFile(chipSel.Type.File))
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label($"{PackWord} {chipSel.Type.Name}: {chipSel.Type.Help}.  Double-click its name to open its logic.");
                    if (GUILayout.Button("Unpack", GUILayout.Width(100))) unpack = chipSel.Id;
                    GUILayout.EndHorizontal();
                }
                else if (selected >= 0 && graph.Nodes.TryGetValue(selected, out var sel))
                    GUILayout.Label($"U{sel.Id}, {sel.Type.Shown}: {sel.Type.Help}.", Wrapped());
                else if (pickedComment != null)
                    GUILayout.Label("Comment box: drag its title to move it with what's inside, its corner to resize; double-click the title to rename; Delete removes it.", Wrapped());
                else
                    GUILayout.Label("Right-click: add.  Drag a right-edge pin to a left-edge pin: wire (blue number, green on/off, amber 0-1).  Drop a wire on empty space: new part.  Hover for help.  Ctrl+Z/Y, Ctrl+S.", Wrapped());
                if (picked.Count > 0 && !Tiles) DrawMakeChip();   // on the board it is in the inspector
                if (unpack >= 0) { Unpack(unpack); unpack = -1; }
                if (message != "") GUILayout.Label(message, Wrapped());
                var runs = Lua.StatusOf(file);
                foreach (var line in runs) GUILayout.Label(line);
                if (showLua)
                {
                    luaScroll = GUILayout.BeginScrollView(luaScroll, GUILayout.Height(220));
                    GUILayout.Label(compiledLua, Code());
                    GUILayout.EndScrollView();
                }
            }

            static GUIStyle barWord;
            const float CodeH = 230;
            static Vector2 codeScroll;
            static int codeError;

            // A graph in the scripts folder runs on nothing until it's put on a computer (or a computer is labelled
            // with its name): say so where it can't be missed, with the button to fix it.
            static void DrawNotOnComputer()
            {
                if (runner != null || Lua.IsMirror(file) || IsChipFile(file)) return;
                var c = Lua.AttachedComputer;
                GUILayout.BeginHorizontal(GUI.skin.box);
                GUILayout.Label("<color=#ffb84d><b>This circuit only exists as a file: no computer runs it yet.</b></color>  " +
                    (c != null ? "Put it on the computer you opened to run it there." : $"Aim at a Lua Computer and press use to open it, then put this circuit on it (or label a computer \"{Name}\")."), Rich());
                if (c != null && GUILayout.Button("Put on this computer", GUILayout.Width(190), GUILayout.Height(30)))
                {
                    if (Dirty) Save();
                    message = Lua.PutOnComputer(file);
                }
                GUILayout.EndHorizontal();
            }

            // ---- The guide: a first screen, step by step, each ticked off by looking at the graph itself ----

            static bool showGuide;

            static void DrawGuide()
            {
                bool Has(string type, Func<Node, bool> ok = null) => graph.Nodes.Values.Any(n => n.Type.Name == type && (ok == null || ok(n)));
                bool Wired(string fromType, string toType, string toPort) => graph.Wires.Any(w =>
                    graph.Nodes.TryGetValue(w.fromNode, out var a) && a.Type.Name == fromType &&
                    graph.Nodes.TryGetValue(w.toNode, out var b) && b.Type.Name == toType && w.toPort == toPort);
                var meter = Wired("ship", "meter", "value");
                var steps = new (string text, bool done)[]
                {
                    ("Open a Lua Computer: aim at it and press use.", Lua.AttachedComputer != null || runner != null),
                    ("Put this circuit on it: \"Put on this computer\" in the orange bar above the canvas.", runner != null),
                    ("Link a monitor to the computer with the link tool: hold on the computer, let go on the monitor.", runner != null && Monitors.Count(runner) > 0),
                    ("Right-click empty canvas, add a ship part, and pick fuel from its value list.", Has("ship", n => SettingOf(n, "value") == "fuel")),
                    ("Add a meter (Display group). Drag from the pin on the ship's right edge to the meter's value pin, on its left.", meter),
                    ("Press Ctrl+S. The fuel bar shows on the monitor, and in the preview at the top right.", meter && !Dirty && runner != null),
                    ("Add a readout: text FUEL {v}, percent on, and wire the ship into it. Then drag it under the bar on the preview.", Wired("ship", "readout", "value")),
                    ("Add a button (mode: toggle) and a lamp, wire the button into the lamp, save, and press use on the monitor's button.", Wired("button", "lamp", "value") && !Dirty),
                };
                var next = Array.FindIndex(steps, s => !s.done);
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label("<b>Guide: your first screen</b>  " + (next < 0 ? "<color=#80ff80>all done. Try the other templates under \"new from\" next.</color>" : $"<color=#9fd8ff>step {next + 1} of {steps.Length}</color>"), Rich());
                for (int i = 0; i < steps.Length; i++)
                {
                    var s = steps[i];
                    var line = s.done ? $"<color=#80ff80>✓ {s.text}</color>" : i == next ? $"<color=#ffd27a><b>> {s.text}</b></color>" : $"<color=#8a9099>   {s.text}</color>";
                    GUILayout.Label(line, Rich());
                }
                GUILayout.EndVertical();
            }

            // One line saying where the graph runs and what's wrong, in plain words.
            static string StatusLine()
            {
                var parts = new List<string>();
                if (IsChipFile(file))
                {
                    parts.Add(compileStatus);
                    parts.Add($"<color=#9fd8ff>a program: chip in parts are its input pins, chip out parts its output pins. Save it and every circuit using it updates.</color>");
                    // the memory bar: what it comes to, against the memory units it could live in
                    var size = Used();
                    var fits = MemoryUnits.FirstOrDefault(u => size <= u.words);
                    parts.Add(fits.name != null ? $"memory {size:N0} words: fits a {fits.name} unit ({fits.words:N0})"
                                                : $"<color=#ffb84d>memory {size:N0} words: too big for any memory unit ({MemoryUnits.Last().words:N0})</color>");
                    if (Dirty) parts.Add("<color=#ffb84d>unsaved: Ctrl+S</color>");
                    return string.Join("  ·  ", parts.ToArray());
                }
                if (compileStatus.Contains("Won't run")) parts.Add(compileStatus);
                if (runner != null)
                {
                    parts.Add($"<color=#80ff80>Running on {Lua.Describe(runner)}</color>");
                    var screens = Monitors.Count(runner);
                    var drawsSomething = graph.Nodes.Values.Any(n => n.Type.Category == "Display");
                    if (screens == 0 && drawsSomething) parts.Add("<color=#ffb84d>no monitor linked to it, so the Display parts have nowhere to draw: link one with the link tool</color>");
                    else parts.Add(screens == 1 ? "1 monitor" : $"{screens} monitors");
                }
                else if (Lua.IsMirror(file)) parts.Add("<color=#ffb84d>this computer's program, but the computer isn't running it (is it still there?)</color>");
                else parts.Add("<color=#ffb84d>not running anywhere</color>");
                if (Dirty) parts.Add("<color=#ffb84d>unsaved: " + (!Core.GraphAutoRun ? "Ctrl+S to run your changes" : AutoRunHeld ? "auto-run is waiting for it to compile" : "auto-run saves it in a moment") + "</color>");
                else if (runner != null) parts.Add("saved");
                var warnings = notes.Values.Count(x => x.warn);
                if (warnings > 0)
                {
                    var which = notes.Where(x => x.Value.warn).Select(x => "U" + x.Key.Id).Take(6).ToArray();
                    parts.Add($"<color=#ffb84d>{string.Join(", ", which)}{(warnings > which.Length ? " and more" : "")} need{(warnings == 1 ? "s" : "")} something: " +
                              (Tiles ? "pick one to see what, in the inspector" : "see the orange line on each") + "</color>");
                }
                if (!compileStatus.Contains("Won't run") && warnings == 0 && runner != null && !Dirty) parts.Add("<color=#80ff80>all good</color>");
                return string.Join("  ·  ", parts.ToArray());
            }

            // Wires into or out of ports a lua node no longer has (its inputs= or outputs= went down) are dropped.
            static void DropDeadWires()
            {
                RenameOldOutputs(graph);   // a ship node switched from fuel to speed keeps its wires
                graph.Wires.RemoveAll(w =>
                    graph.Nodes.TryGetValue(w.fromNode, out var from) && from.Type.OutsOf != null && !from.Outs.Contains(w.fromPort) ||
                    graph.Nodes.TryGetValue(w.toNode, out var to) && to.Type.InsOf != null && !to.Ins.Contains(w.toPort));
            }

            static void UpdateCompile()
            {
                var text = Write(graph, Name);
                if (text == compiledFrom) return;
                compiledFrom = text;
                if (graph.Nodes.Count == 0)
                {
                    compiledLua = "";
                    compileStatus = "Empty: right-click the canvas to add a part.";
                    return;
                }
                if (IsChipFile(file))
                {
                    try
                    {
                        compiledLua = ChipModule(Parse(text), Name);
                        var ins = graph.Nodes.Values.Count(n => n.Type.Name == "chip in");
                        var outs = graph.Nodes.Values.Count(n => n.Type.Name == "chip out");
                        compileStatus = $"<color=#80ff80>The logic compiles: {ins} input pin{(ins == 1 ? "" : "s")}, {outs} output pin{(outs == 1 ? "" : "s")}.</color>";
                    }
                    catch (GraphException e) { compiledLua = e.Message; compileStatus = "<color=#ff8080>This logic won't work: " + e.Message + "</color>"; }
                    return;
                }
                try
                {
                    compiledLua = Compile(text, Name);
                    compileStatus = $"<color=#80ff80>Compiles: {graph.Nodes.Count} parts, {graph.Wires.Count} wires.</color>";
                    codeError = 0;
                }
                catch (GraphException e)
                {
                    // A lua node's syntax error marks its line in the code panel.
                    codeError = e.Message.StartsWith("node ") ? Lua.CodeView.ErrorLine(e.Message) : 0;
                    compiledLua = e.Message;
                    compileStatus = "<color=#ff8080>Won't run: " + e.Message + "</color>";
                }
            }

            static void HandleKeys()
            {
                var e = Event.current;
                if (e.type != EventType.KeyDown || graph == null) return;
                var ctrl = e.control || e.command;
                if (e.keyCode == KeyCode.S && ctrl) { if (Dirty) Save(); e.Use(); return; }
                if (GUIUtility.keyboardControl != 0) return;   // typing in a field: the keys are the field's
                if (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace)
                {
                    if (picked.Count > 0) deletePicked = true;
                    else if (pickedComment != null) pendingDeleteComment = pickedComment;
                    e.Use();
                }
                else if (ctrl && e.keyCode == KeyCode.Z) { if (e.shift) Redo(); else Undo(); e.Use(); }
                else if (ctrl && e.keyCode == KeyCode.Y) { Redo(); e.Use(); }
                else if (ctrl && e.keyCode == KeyCode.A) { picked.Clear(); foreach (var id in graph.Nodes.Keys) picked.Add(id); e.Use(); }
                else if (ctrl && e.keyCode == KeyCode.C)
                {
                    if (picked.Count > 0) { GUIUtility.systemCopyBuffer = Fragment(); message = $"Copied {picked.Count} node(s) as .circuit text."; }
                    e.Use();
                }
                else if (ctrl && e.keyCode == KeyCode.V) { Paste(GUIUtility.systemCopyBuffer, (lastMouse - pan) / zoom); e.Use(); }
                else if (ctrl && e.keyCode == KeyCode.D)
                {
                    if (picked.Count > 0) Paste(Fragment(), TopLeft(picked) + new Vector2(40, 40));
                    e.Use();
                }
                else if (ctrl && e.keyCode == KeyCode.G) { if (picked.Count > 0) WrapInComment(); e.Use(); }
            }

            // ---- Copy, paste, comments around a selection, undo ----

            static Vector2 TopLeft(IEnumerable<int> ids) => ids.Where(graph.Nodes.ContainsKey).Select(id => graph.Nodes[id])
                .Aggregate(new Vector2(float.MaxValue, float.MaxValue), (m, n) => Vector2.Min(m, new Vector2(n.X, n.Y)));

            // The picked nodes and the wires between them, as .graph text (for the system clipboard, so a piece of a
            // graph can be pasted into another graph, or into a note or message).
            static string Fragment()
            {
                var g = new Graph { Rate = graph.Rate };
                foreach (var id in picked) if (graph.Nodes.TryGetValue(id, out var n)) g.Nodes[id] = n;
                foreach (var w in graph.Wires) if (picked.Contains(w.fromNode) && picked.Contains(w.toNode)) g.Wires.Add(w);
                return Write(g, "copied nodes");
            }

            // Adds a piece of .graph text with new node numbers, its top-left corner at `at`; the pasted nodes end up picked.
            static void Paste(string text, Vector2 at)
            {
                Graph g;
                try { g = Parse(text ?? ""); }
                catch (GraphException) { message = "The clipboard doesn't hold circuit parts."; return; }
                if (g.Nodes.Count == 0) { message = "The clipboard doesn't hold circuit parts."; return; }
                if (OverBoard()) { message = BoardOver; return; }
                var min = g.Nodes.Values.Aggregate(new Vector2(float.MaxValue, float.MaxValue), (m, n) => Vector2.Min(m, new Vector2(n.X, n.Y)));
                var next = graph.Nodes.Count > 0 ? graph.Nodes.Keys.Max() + 1 : 1;
                var ids = new Dictionary<int, int>();
                picked.Clear();
                foreach (var n in g.Nodes.Values)
                {
                    var copy = new Node { Id = next, Type = n.Type, X = Snap(n.X - min.x + at.x), Y = Snap(n.Y - min.y + at.y), Placed = true };
                    foreach (var setting in n.Settings) copy.Settings[setting.Key] = setting.Value;
                    copy.Script = n.Script;
                    graph.Nodes[next] = copy;
                    ids[n.Id] = next;
                    picked.Add(next);
                    selected = next;
                    next++;
                }
                foreach (var w in g.Wires)
                    if (ids.ContainsKey(w.fromNode) && ids.ContainsKey(w.toNode)) graph.Wires.Add((ids[w.fromNode], w.fromPort, ids[w.toNode], w.toPort, 0));
                if (!Settle(picked.ToList(), null) || OverBoard(true)) { Discard(picked.ToList()); message = BoardFull; return; }
                message = $"Pasted {g.Nodes.Count} part(s).";
            }

            // What Ctrl+C and Ctrl+V do, callable from DevBridge (which can't press keys): get EvoCore.Graphs.Canvas.CopyPicked()
            internal static string CopyPicked() { GUIUtility.systemCopyBuffer = Fragment(); return GUIUtility.systemCopyBuffer; }
            internal static string PasteClipboard(float x, float y) { Paste(GUIUtility.systemCopyBuffer, new Vector2(x, y)); return message; }

            // A comment box around the picked nodes, its title ready to type.
            static void WrapInComment()
            {
                var boxes = picked.Where(graph.Nodes.ContainsKey).Select(id => graph.Nodes[id]).Select(n => new Rect(n.X, n.Y, NodeW, Height(n))).ToList();
                if (boxes.Count == 0) return;
                float x0 = boxes.Min(r => r.xMin) - 20, y0 = boxes.Min(r => r.yMin) - 46, x1 = boxes.Max(r => r.xMax) + 20, y1 = boxes.Max(r => r.yMax) + 20;
                var c = new Comment { X = Snap(x0), Y = Snap(y0), W = Snap(x1 - x0), H = Snap(y1 - y0) };
                graph.Comments.Add(c);
                pickedComment = editingComment = c;
                picked.Clear();
            }

            // Undo keeps whole-graph snapshots (graphs are small). After each event, any change since the last snapshot
            // is a step, except typing in a field within a second of the last step, which joins it. Nothing is taken
            // mid-drag, so a drag is one step.
            static readonly List<string> undo = new List<string>(), redo = new List<string>();
            static string current;
            static float lastStep;

            static void Snapshot()
            {
                if (graph == null || drag != Drag.None) return;
                var now = Write(graph, Name);
                if (current == null) { current = now; return; }
                if (now == current) return;
                var typing = GUIUtility.keyboardControl != 0;
                if (!(typing && Time.realtimeSinceStartup - lastStep < 1f && undo.Count > 0))
                {
                    undo.Add(current);
                    if (undo.Count > 200) undo.RemoveAt(0);
                }
                redo.Clear();
                current = now;
                lastStep = Time.realtimeSinceStartup;
            }

            static void Undo()
            {
                if (undo.Count == 0) { message = "Nothing to undo."; return; }
                var back = undo[undo.Count - 1];
                undo.RemoveAt(undo.Count - 1);
                redo.Add(current);
                Restore(back);
            }

            static void Redo()
            {
                if (redo.Count == 0) { message = "Nothing to redo."; return; }
                var forward = redo[redo.Count - 1];
                redo.RemoveAt(redo.Count - 1);
                undo.Add(current);
                Restore(forward);
            }

            static void Restore(string text)
            {
                try { graph = Parse(text); }
                catch (GraphException e) { message = "Couldn't undo: " + e.Message; return; }
                current = text;
                picked.Clear();
                selected = -1;
                pickedComment = editingComment = null;
                rateText = graph.Rate.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            // ---- The canvas ----

            // ---- Live values: the running graph's wires, read once a frame ----

            static Dictionary<string, double> live;
            static string liveFrom;
            static int liveFrame = -1;

            static void ReadLive()
            {
                if (liveFrame == Time.frameCount) return;
                liveFrame = Time.frameCount;
                // With unsaved edits the node numbers may not match what runs, so the view pauses.
                live = file != null && !Dirty ? Lua.GraphValues(file, out liveFrom) : null;
            }

            static bool Live(int node, string port, out double value)
            {
                value = 0;
                return live != null && live.TryGetValue(node + "." + port, out value);
            }

            static string PortDoc(Node n, string port, bool output)
            {
                // A renamed single output (ship.fuel) keeps the doc written for "out".
                var doc = n.Type.Docs.TryGetValue(port, out var d) ? d : output && n.Outs.Length == 1 && n.Type.Docs.TryGetValue("out", out d) ? d : output ? "an output" : "an input";
                var value = Live(n.Id, port, out var v) ? $"  (now {Show(v)})" : "";
                return $"{n.Type.Name} {(output ? "output" : "input")} {port}, {KindWords(PortKind(n, port))}: {doc}{value}";
            }

            // ---- Port kinds on the canvas: a short coloured tag beside each port, wires in their kind's colour ----

            static string KindTag(string kind) => kind == "onoff" ? "on/off" : kind == "level" ? "0-1" : kind == "number" ? "num" : kind;

            // What a wire shows of its value: a colour as hex, an angle in degrees, a direction as its two angles.
            static string WireText(string kind, double v)
            {
                switch (kind)
                {
                    case "colour": return v < 0 ? "none" : "#" + ((int)v).ToString("X6");
                    case "angle": return v.ToString("0.#") + "\u00b0";
                    case "direction": return v < 0 ? "none" : $"{System.Math.Floor(v / 100000.0) / 100.0:0.#}\u00b0 / {v % 100000.0 / 100.0 - 90.0:0.#}\u00b0";
                    default: return Show(v);
                }
            }

            static Color KindColour(string kind)
            {
                switch (kind)
                {
                    case "onoff": return new Color(0.45f, 0.95f, 0.55f);
                    case "level": return new Color(1f, 0.76f, 0.32f);
                    case "number": return new Color(0.55f, 0.76f, 1f);
                    case "bundle": return new Color(0.93f, 0.93f, 0.88f);
                    case "colour": return new Color(1f, 0.45f, 0.75f);
                    case "angle": return new Color(0.4f, 0.9f, 0.85f);
                    case "direction": return new Color(0.75f, 0.9f, 0.35f);
                    default: return new Color(0.9f, 0.6f, 1f);
                }
            }

            static string Show(double v)
            {
                if (Math.Abs(v - Math.Round(v)) < 1e-6 && Math.Abs(v) < 1e9) return Math.Round(v).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return v.ToString(Math.Abs(v) < 1000 ? "0.###" : "0.#", System.Globalization.CultureInfo.InvariantCulture);
            }

            static void DrawCanvas(Rect area)
            {
                MakeStyles();
                ReadLive();
                if (Event.current.type == EventType.Repaint)
                {
                    Fill(area, new Color(0.03f, 0.1f, 0.065f, 1f));   // a circuit board
                    Border(area, new Color(1, 1, 1, 0.08f));
                }
                GUI.BeginGroup(area);
                var panelW = Tiles ? Mathf.Min(PanelW, area.width * 0.5f) : 0;
                var view = new Rect(0, 0, area.width - panelW, area.height);
                if (Event.current.type != EventType.Layout) canvasView = view;
                if (view.Contains(Event.current.mousePosition)) lastMouse = Event.current.mousePosition;   // where Ctrl+V pastes
                if (Event.current.type == EventType.Repaint) { DrawGrid(view); DrawBoard(view); }

                hoverDoc = overAutoRun ? AutoRunDoc : null;
                // An open choice list takes its clicks before anything under it (drawn on top later, at Repaint).
                if (Event.current.type != EventType.Repaint) DrawChoices();
                // The canvas proper: nothing on it draws, or takes a click, under the settings panel.
                GUI.BeginGroup(view);
                var rects = graph.Nodes.Values.ToDictionary(n => n.Id, NodeRect);
                HandleMouse(view, rects);
                rects = graph.Nodes.Values.ToDictionary(n => n.Id, NodeRect);
                // A port under the mouse: what it means, and its value while running.
                var mouse = Event.current.mousePosition;
                if (drag == Drag.None && view.Contains(mouse))
                {
                    if (HitIn(mouse, rects, out var hn, out var hp)) hoverDoc = PortDoc(graph.Nodes[hn], hp, false);
                    else if (HitOut(mouse, rects, out hn, out hp)) hoverDoc = PortDoc(graph.Nodes[hn], hp, true);
                }
                foreach (var c in graph.Comments.ToList()) DrawComment(c);

                if (Event.current.type == EventType.Repaint)
                {
                    foreach (var w in graph.Wires)
                        if (rects.ContainsKey(w.fromNode) && rects.ContainsKey(w.toNode))
                        {
                            // Live: on wires bright and thick, off wires dimmed.
                            var colour = Color.Lerp(KindColour(PortKind(graph.Nodes[w.fromNode], w.fromPort)), new Color(0.6f, 0.62f, 0.68f), 0.25f);
                            var width = 1f;
                            if (Live(w.fromNode, w.fromPort, out var v))
                            {
                                if (v > 0.5) { colour = Color.Lerp(colour, Color.white, 0.45f); width = 1.5f; }
                                else colour = new Color(colour.r, colour.g, colour.b, 0.45f);
                            }
                            Curve(OutPort(w.fromNode, w.fromPort, rects), InPort(w.toNode, w.toPort, rects), colour, width, PortKind(graph.Nodes[w.fromNode], w.fromPort) == "bundle");
                        }
                    if (drag == Drag.Wire && graph.Nodes.ContainsKey(wireNode))
                        Curve(OutPort(wireNode, wirePort, rects), Event.current.mousePosition, KindColour(PortKind(graph.Nodes[wireNode], wirePort)));
                }
                foreach (var node in DrawOrder()) DrawNode(node, rects[node.Id]);
                if (live != null && Event.current.type == EventType.Repaint)
                    foreach (var w in graph.Wires)
                        if (rects.ContainsKey(w.fromNode) && rects.ContainsKey(w.toNode) && Live(w.fromNode, w.fromPort, out var v) &&
                            PortKind(graph.Nodes[w.fromNode], w.fromPort) != "video" && PortKind(graph.Nodes[w.fromNode], w.fromPort) != "bundle")
                            Pill(CurvePoint(OutPort(w.fromNode, w.fromPort, rects), InPort(w.toNode, w.toPort, rects), 0.5f),
                                 WireText(PortKind(graph.Nodes[w.fromNode], w.fromPort), v), v > 0.5);
                if (drag == Drag.Box && Event.current.type == EventType.Repaint)
                {
                    var box = BoxRect(boxStart, Event.current.mousePosition);
                    Fill(box, new Color(1f, 0.78f, 0.3f, 0.08f));
                    Border(box, new Color(1f, 0.78f, 0.3f, 0.7f));
                }
                DrawPreview(view);
                if (Event.current.type == EventType.Repaint && !choiceInPanel) DrawChoices();
                if (menuOpen) DrawMenu(view);
                GUI.EndGroup();
                if (panelW > 0)
                {
                    DrawPanel(new Rect(view.width, 0, panelW, area.height));
                    if (Event.current.type == EventType.Repaint && choiceInPanel) DrawChoices();
                }
                GUI.EndGroup();

                if (deletePicked)
                {
                    foreach (var id in picked) graph.Nodes.Remove(id);
                    graph.Wires.RemoveAll(w => picked.Contains(w.fromNode) || picked.Contains(w.toNode));
                    picked.Clear();
                    selected = -1;
                    deletePicked = false;
                }
                if (pendingDeleteComment != null)
                {
                    graph.Comments.Remove(pendingDeleteComment);
                    if (pickedComment == pendingDeleteComment) pickedComment = null;
                    if (editingComment == pendingDeleteComment) editingComment = null;
                    pendingDeleteComment = null;
                }

                if (pendingDelete >= 0)
                {
                    graph.Nodes.Remove(pendingDelete);
                    graph.Wires.RemoveAll(w => w.fromNode == pendingDelete || w.toNode == pendingDelete);
                    if (selected == pendingDelete) selected = -1;
                    picked.Remove(pendingDelete);
                    pendingDelete = -1;
                }
            }

            // Fine lines every 20 units, stronger ones every 100.
            static void DrawGrid(Rect view)
            {
                if (Squares)
                {
                    // One faint line per square, the same lattice the parts stand on: nothing finer to fight it.
                    var cell = CellW * zoom;
                    while (cell < 24) cell *= 2;
                    var line = new Color(0.4f, 1f, 0.6f, 0.03f);
                    for (var x = pan.x - Mathf.Floor(pan.x / cell) * cell; x < view.width; x += cell) Fill(new Rect(x, 0, 1, view.height), line);
                    for (var y = pan.y - Mathf.Floor(pan.y / cell) * cell; y < view.height; y += cell) Fill(new Rect(0, y, view.width, 1), line);
                    return;
                }
                var step = 20f * zoom;
                if (step < 6) step *= 5;
                var fine = new Color(0.4f, 1f, 0.6f, 0.025f);
                var strong = new Color(0.4f, 1f, 0.6f, 0.055f);
                var first = Mathf.Floor(-pan.x / step);
                for (var k = first; k * step + pan.x < view.width; k++)
                    Fill(new Rect(k * step + pan.x, 0, 1, view.height), Mathf.RoundToInt(k) % 5 == 0 ? strong : fine);
                first = Mathf.Floor(-pan.y / step);
                for (var k = first; k * step + pan.y < view.height; k++)
                    Fill(new Rect(0, k * step + pan.y, view.width, 1), Mathf.RoundToInt(k) % 5 == 0 ? strong : fine);
            }

            // A node's size in canvas units: a title, a row per input/output pair (inputs left, outputs right), then a
            // row per setting.
            // Under the title, a line saying what the node does; at the bottom, a note when there is one (what a link
            // goes to, or what's missing).
            static int PortRows(Node n) => Math.Max(ShownIns(n).Length, n.Outs.Length);

            // The inputs a node shows. Optional ones (a display's hide, a counter's reset) stay out of the way until
            // they're used: wired, given a value, the node is the one selected, or a wire is being dragged (so it can
            // be dropped on one).
            static string[] ShownIns(Node n) => ShownIns(n, Open(n) || drag == Drag.Wire);
            static string[] ShownIns(Node n, bool all)
            {
                var ins = n.Ins;
                var optional = n.Type.Optional;
                if (all || optional == null) return ins;
                return ins.Where(p => !optional.Contains(p) || n.Settings.ContainsKey(p) || graph.Wires.Any(w => w.toNode == n.Id && w.toPort == p)).ToArray();
            }
            // Compact: a node shows its settings (and the line saying what it does) only while it's the one selected;
            // otherwise one summary line with its main setting.
            static float Height(Node n) => Height(n, Open(n), PortRows(n));
            // Its height closed, with no wire being dragged: what it takes up on the board when left alone.
            static float RestHeight(Node n) => Height(n, false, Math.Max(ShownIns(n, false).Length, n.Outs.Length));
            static float Height(Node n, bool open, int portRows)
            {
                var settingRows = open ? Settings(n.Type).Count() : Face(n).Count;
                return (open ? Body : Head) + Row * (portRows + settingRows) + (open && Settings(n.Type).Any() ? 6 : 0) + 6 + (notes.ContainsKey(n) ? Row : 0);
            }
            static bool expandAll;   // the Nodes tab's preview shows everything
            static bool Open(Node n) => expandAll || inspecting || !Tiles && n.Id == selected && picked.Count <= 1;
            static float BodyOf(Node n) => Open(n) ? Body : Head;

            // The setting that says most about a node, shown on its summary line: its name and value, or null.
            static readonly string[] summaryKeys = { "label", "title", "text", "port", "channel", "bus", "fields", "key", "op", "mode", "value", "index", "seconds" };
            // What a shut node shows under its pins: the settings put on its face from the settings panel
            // (`shown=x,y` on the node), or with none picked, the one that says most about it.
            // A program mounted in a memory unit: the unit's limit in words and its size in squares.
            static bool InUnit(Node n, out int words, out int w, out int h)
            {
                words = w = h = 0;
                if (n.Type.File == null || !IsChipFile(n.Type.File) || !n.Type.Settings.ContainsKey("unit")) return false;
                var which = SettingOf(n, "unit");
                foreach (var u in MemoryUnits)
                    if (u.name == which) { words = u.words; w = u.w; h = u.h; return true; }
                return false;
            }

            static int ProgramWords(NodeType program) => Inside(program.File) is Graph inner ? Memory(inner) : 0;
            // What a memory chip holds: its firmware and every app ticked on it.
            static int ProgramWords(Node n) => ProgramWords(n.Type) + AppsOf(n).Sum(ProgramWords);

            static List<(string key, string value)> Face(Node n)
            {
                var rows = new List<(string, string)>();
                if (InUnit(n, out var limit, out _, out _))
                {
                    var apps = AppsOf(n).Count;
                    rows.Add(("mem", $"{ProgramWords(n)}/{limit}" + (apps > 0 ? $" +{apps}" : "")));   // short: it shares a one-square-high part with the pin names
                    return rows;
                }
                if (n.Settings.TryGetValue("shown", out var list) && list != "")
                {
                    var names = list.Split(',').Select(x => x.Trim()).ToList();
                    foreach (var k in n.Type.Settings.Keys.Where(names.Contains)) rows.Add((k, SettingOf(n, k)));
                    if (rows.Count > 0) return rows;
                }
                if (Summary(n) is (string key, string value)) rows.Add((key, value));
                return rows;
            }

            static void ToggleShown(Node n, string setting)
            {
                var names = Face(n).Select(f => f.key).ToList();
                if (!names.Remove(setting)) names.Add(setting);
                if (names.Count == 0) n.Settings.Remove("shown");
                else n.Settings["shown"] = string.Join(",", n.Type.Settings.Keys.Where(names.Contains).ToArray());
                message = names.Contains(setting) ? $"{setting} shows on the part now." : $"{setting} is off the part's face.";
            }

            static (string key, string value)? Summary(Node n)
            {
                if (n.Type.Name == "ship") return null;   // its output already says which value
                foreach (var k in summaryKeys)
                {
                    if (!n.Type.Settings.ContainsKey(k)) continue;
                    var v = SettingOf(n, k);
                    if (v != "" && v != "none") return (k, v);
                }
                return null;
            }

            // Drawn bottom to top; the selected node last, so its open settings sit over its neighbours.
            static IEnumerable<Node> DrawOrder() => graph.Nodes.Values.Where(n => n.Id != selected).Concat(graph.Nodes.Values.Where(n => n.Id == selected)).ToList();
            static IEnumerable<string> Settings(NodeType t) => t.Settings.Keys;
            const float Desc = 15, Body = Head + Desc;

            // ---- Notes on nodes: what links go to, and what's missing ----

            static readonly Dictionary<Node, (string text, bool warn)> notes = new Dictionary<Node, (string, bool)>();
            static LuaComputer runner;   // the computer running the open graph, worked out once a frame

            static void WorkOutNotes()
            {
                notes.Clear();
                runner = Lua.RunnerOf(file);
                WorkOutBoard(runner);
                if (graph == null) return;
                foreach (var n in graph.Nodes.Values)
                {
                    var note = NoteOf(n);
                    if (note.text != null) notes[n] = note;
                }
            }

            static string SettingOf(Node n, string key) =>
                n.Settings.TryGetValue(key, out var v) && v != "" ? v : n.Type.Settings.TryGetValue(key, out var d) ? d : "";

            static (string text, bool warn) NoteOf(Node n)
            {
                var t = n.Type;
                bool Wired(string port) => graph.Wires.Any(w => w.toNode == n.Id && w.toPort == port);
                switch (t.Name)
                {
                    case "input":
                    case "output":
                    {
                        if (runner == null) return (null, false);
                        var outgoing = t.Name == "output";
                        // Each link and what it goes to; a picture goes to a monitor, counted among the displays.
                        var parts = new List<string>();
                        var missing = false;
                        foreach (var link in LinkList(n))
                        {
                            string name;
                            if (outgoing && VideoInto(graph, n, LinkPin(link)))
                            {
                                var shown = Monitors.Get(runner, double.TryParse(link, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
                                    ? MoonSharp.Interpreter.DynValue.NewNumber(d) : MoonSharp.Interpreter.DynValue.NewString(link));
                                name = shown != null && shown.Block != null ? Lua.Describe(shown.Block) : null;
                            }
                            else name = Lua.LinkName(runner, outgoing, link);
                            if (name == null) missing = true;
                            parts.Add($"{link} = {name ?? "nothing yet"}");
                        }
                        return (string.Join(", ", parts.ToArray()), missing);
                    }
                    case "port in":
                    case "port out":
                    {
                        var port = SettingOf(n, "port");
                        if (port == "") return ("give it a port name", true);
                        if (runner == null) return (null, false);
                        var name = Lua.LinkName(runner, t.Name == "port out", port);
                        return name != null ? ($"{port} = {name}", false) : ("empty: link a block, then pick this port", true);
                    }
                    case "video out":
                    {
                        var port = SettingOf(n, "port");
                        if (port == "") return ("give it a port name", true);
                        if (!Wired("video")) return ("wire a drawing part's video pin in", true);
                        if (runner == null) return (null, false);
                        var shown = Lua.TargetOf(runner, Lua.LinksOf(runner).FirstOrDefault(l => l.Kind == "disp" && l.Port == port));
                        return shown != null ? ($"{port} = {Lua.Describe(shown)}", false) : ("no monitor yet: link one, then pick this port", true);
                    }
                    case "screen":
                        if (!graph.Nodes.Values.Any(x => x != n && x.Type.Category == "Display"))
                            return ("draws nothing alone: add a meter, readout...", true);
                        return (null, false);
                }
                if (Unshown(graph, n)) return ("not shown: wire video to a link out", true);
                if (t.Category == "Display")
                {
                    var feeds = n.Ins.Where(p => n.Type.Optional?.Contains(p) != true && !n.Type.Settings.ContainsKey(p)).ToList();   // a setting made a pin has its typed value
                    if (feeds.Count > 0 && !feeds.Any(Wired)) return ($"wire something into {feeds[0]}", true);
                }
                return (null, false);
            }

            // The node's help cut to its first part, for the line under the title.
            static string ShortHelp(NodeType t)
            {
                var h = t.Help ?? "";
                var cut = h.IndexOfAny(new[] { ':', ';', '(' });
                return (cut > 12 ? h.Substring(0, cut) : h).Trim();
            }

            // On a board's grid a node is drawn as the block it is: it fills its pad (a part that takes more squares is
            // a bigger block), and still grows downward while it's open.
            static Rect NodeRect(Node n)
            {
                float w = NodeW, h = Height(n);
                float x = n.X, y = n.Y;
                if ((AreaMode || Squares && !inspecting && !expandAll) && pads.TryGetValue(n.Id, out var p))
                {
                    // In the middle of its squares, with room each side for its legs. An edge part stands on its rail.
                    var col = EdgeSide(n) != 0 ? p.x : Mathf.RoundToInt(n.X / CellW);
                    w = p.w * CellW - 2 * PadX; h = Squares ? p.h * CellH - 2 * PadY : Mathf.Max(h, p.h * CellH - 2 * PadY);
                    x = col * CellW + PadX; y = Mathf.Round(n.Y / CellH) * CellH + PadY;
                }
                return new Rect(x * zoom + pan.x, y * zoom + pan.y, w * zoom, h * zoom);
            }

            static bool SquareOn(Node n) => Squares && !inspecting && !expandAll && pads.ContainsKey(n.Id);
            // A connector carrying several pins is named across its top, like a two-wide part.
            static bool Plug(Node n) => (EdgeSide(n) != 0 || Pipe(n)) && Math.Max(ShownIns(n).Length, n.Outs.Length) > 1;
            static float BandOf(Node n) => (pads.TryGetValue(n.Id, out var p) && (p.w >= 2 || Plug(n) || Pipe(n)) ? 16 : 5) * zoom;

            // A pipe part (unbundle, bundle) sits on a bundle that runs straight through it: bundle in on one
            // side, bundle out on the other, both up in its top band, with its own pins below. One square wide.
            static bool PipePin(Node n, string port) => PortKind(n, port) == "bundle";
            static bool Pipe(Node n) => EdgeSide(n) == 0 && n.Outs.Any(p => PipePin(n, p)) && ShownIns(n).Any(p => PipePin(n, p));
            static float PinAt(Node n, Rect r, string[] side, string port)
            {
                if (!Pipe(n)) return PinY(n, r, Array.IndexOf(side, port), side.Length);
                if (PipePin(n, port)) return r.y + BandOf(n) / 2;
                var rest = side.Where(p => !PipePin(n, p)).ToArray();
                return PinY(n, r, Array.IndexOf(rest, port), rest.Length);
            }

            // What a pin is called on the part: its label where the part gives one ("throttle" for "out").
            static string PinName(Node n, string port) =>
                n.Type.Labels != null && n.Type.Labels.TryGetValue(port, out var label) && label != "" ? label : port;

            // A pin's colour: what it carries. A wired input takes the colour of what is wired into it, so one
            // value is one colour from the pin it leaves to the pin it reaches.
            static Color PinColour(Node n, string port, bool input)
            {
                if (input)
                    foreach (var w in graph.Wires)
                        if (w.toNode == n.Id && w.toPort == port && graph.Nodes.TryGetValue(w.fromNode, out var from))
                            return KindColour(PortKind(from, w.fromPort));
                return KindColour(PortKind(n, port));
            }
            // A square part's pins stand evenly down its sides, under its top band.
            static float PinY(Node n, Rect r, int i, int count) => r.y + BandOf(n) + (r.height - BandOf(n)) * (i + 0.5f) / Math.Max(1, count);

            static Vector2 InPort(int id, string port, Dictionary<int, Rect> rects)
            {
                if (SquareOn(graph.Nodes[id]))
                {
                    var shown = ShownIns(graph.Nodes[id]);
                    return new Vector2(rects[id].x, PinAt(graph.Nodes[id], rects[id], shown, port));
                }
                var i = Array.IndexOf(ShownIns(graph.Nodes[id]), port);
                return new Vector2(rects[id].x, rects[id].y + (BodyOf(graph.Nodes[id]) + 3 + Row * i + Row / 2) * zoom);
            }

            static Vector2 OutPort(int id, string port, Dictionary<int, Rect> rects)
            {
                if (SquareOn(graph.Nodes[id]))
                {
                    var outs = graph.Nodes[id].Outs;
                    return new Vector2(rects[id].xMax, PinAt(graph.Nodes[id], rects[id], outs, port));
                }
                var i = Array.IndexOf(graph.Nodes[id].Outs, port);
                return new Vector2(rects[id].xMax, rects[id].y + (BodyOf(graph.Nodes[id]) + 3 + Row * i + Row / 2) * zoom);
            }

            static bool Near(Vector2 a, Vector2 b) => (a - b).sqrMagnitude <= Mathf.Pow(Mathf.Max(8f, Port * zoom), 2);

            static bool HitOut(Vector2 m, Dictionary<int, Rect> rects, out int id, out string port)
            {
                foreach (var n in DrawOrder().Reverse())
                    foreach (var p in n.Outs)
                        if (Near(m, OutPort(n.Id, p, rects))) { id = n.Id; port = p; return true; }
                id = -1; port = null;
                return false;
            }

            static bool HitIn(Vector2 m, Dictionary<int, Rect> rects, out int id, out string port)
            {
                foreach (var n in DrawOrder().Reverse())
                    foreach (var p in ShownIns(n))
                        if (Near(m, InPort(n.Id, p, rects))) { id = n.Id; port = p; return true; }
                id = -1; port = null;
                return false;
            }

            static void HandleMouse(Rect view, Dictionary<int, Rect> rects)
            {
                var e = Event.current;
                var m = e.mousePosition;
                switch (e.type)
                {
                    case EventType.MouseDown:
                        if (!view.Contains(m)) return;
                        if (choiceNode != null)
                        {
                            if (ChoiceRect().Contains(m)) return;
                            choiceNode = null;   // a click elsewhere closes the list and goes on as usual
                        }
                        if (menuOpen)
                        {
                            if (MenuRect().Contains(m)) return;   // the menu's own controls take it
                            menuOpen = false;
                            e.Use();
                            return;
                        }
                        // A click away from the comment title being typed ends the typing.
                        if (editingComment != null && !CommentHead(editingComment).Contains(m)) { editingComment = null; GUIUtility.keyboardControl = 0; }
                        if (e.button == 0 && PreviewMouseDown(m)) { e.Use(); return; }
                        if (e.button == 0)
                        {
                            if (HitOut(m, rects, out var outNode, out var outPort))
                            {
                                drag = Drag.Wire; wireNode = outNode; wirePort = outPort;
                                message = $"{PinName(graph.Nodes[outNode], outPort)} carries {KindWords(PortKind(graph.Nodes[outNode], outPort))}. The lit pins can take it.";
                                e.Use();
                                return;
                            }
                            if (HitIn(m, rects, out var inNode, out var inPort))
                            {
                                var i = graph.Wires.FindIndex(w => w.toNode == inNode && w.toPort == inPort);
                                if (i >= 0)
                                {
                                    // Pick the wire up by its end: it stays on its output and follows the mouse.
                                    drag = Drag.Wire; wireNode = graph.Wires[i].fromNode; wirePort = graph.Wires[i].fromPort;
                                    graph.Wires.RemoveAt(i);
                                    e.Use();
                                    return;
                                }
                            }
                            var hit = DrawOrder().Reverse().FirstOrDefault(n => rects[n.Id].Contains(m));
                            if (hit != null && e.clickCount == 2 && hit.Type.File != null && IsChipFile(hit.Type.File) &&
                                new Rect(rects[hit.Id].x, rects[hit.Id].y, rects[hit.Id].width, Head * zoom).Contains(m))
                            {
                                var chip = hit.Type;
                                Open(chip.File);   // on the Logic tab; the board stays as it is on its own
                                if (Same(file, chip.File)) message = $"The logic of {chip.Name}. Save it and everything using it updates. The board is on the Circuit tab.";
                                e.Use();
                                return;
                            }
                            if (hit != null)
                            {
                                // Shift adds or removes; a plain click on an unpicked node picks just it.
                                pickedComment = null;
                                if (e.shift) { if (!picked.Remove(hit.Id)) picked.Add(hit.Id); }
                                else if (!picked.Contains(hit.Id)) { picked.Clear(); picked.Add(hit.Id); }
                                selected = hit.Id;
                                var head = new Rect(rects[hit.Id].x, rects[hit.Id].y, rects[hit.Id].width - 22 * zoom, Head * zoom);
                                if (head.Contains(m) && picked.Contains(hit.Id))
                                {
                                    // Every picked node moves together.
                                    drag = Drag.Node; dragStart = m;
                                    dragFrom = picked.Where(graph.Nodes.ContainsKey).ToDictionary(id => id, id => new Vector2(graph.Nodes[id].X, graph.Nodes[id].Y));
                                    GUIUtility.keyboardControl = 0;
                                    e.Use();
                                }
                                return;   // a click in the body goes on to the node's fields
                            }
                            // Comments sit behind the nodes: the title moves one with what's inside it, a double-click
                            // there types its title, the corner resizes, the cross removes it.
                            for (int i = graph.Comments.Count - 1; i >= 0; i--)
                            {
                                var c = graph.Comments[i];
                                if (CommentClose(c).Contains(m)) { pendingDeleteComment = c; e.Use(); return; }
                                if (CommentHead(c).Contains(m))
                                {
                                    if (c == editingComment) return;   // the title field takes the click
                                    pickedComment = c;
                                    picked.Clear();
                                    selected = -1;
                                    if (e.clickCount == 2) { editingComment = c; e.Use(); return; }
                                    var inside = CommentRect(c);
                                    drag = Drag.Comment; dragComment = c; dragStart = m; commentFrom = new Vector2(c.X, c.Y);
                                    dragFrom = graph.Nodes.Values.Where(n => inside.Contains(rects[n.Id].center)).ToDictionary(n => n.Id, n => new Vector2(n.X, n.Y));
                                    GUIUtility.keyboardControl = 0;
                                    e.Use();
                                    return;
                                }
                                if (CommentCorner(c).Contains(m))
                                {
                                    pickedComment = c;
                                    drag = Drag.Resize; dragComment = c; dragStart = m; commentSizeFrom = new Vector2(c.W, c.H);
                                    e.Use();
                                    return;
                                }
                            }
                            // Empty canvas, or a comment's body: a box selection (Shift keeps what's picked).
                            if (!e.shift) { picked.Clear(); selected = -1; }
                            pickedComment = null;
                            drag = Drag.Box; boxStart = m;
                            GUIUtility.keyboardControl = 0;
                            e.Use();
                        }
                        else if (e.button == 1 || e.button == 2)
                        {
                            drag = Drag.Pan; dragStart = m; dragMoved = false;
                            e.Use();
                        }
                        break;

                    case EventType.MouseDrag:
                        var moved = (m - dragStart) / zoom;
                        if (drag == Drag.Node || drag == Drag.Comment)
                        {
                            foreach (var from in dragFrom)
                                if (graph.Nodes.TryGetValue(from.Key, out var n))
                                {
                                    n.X = AreaMode || Squares ? Mathf.Round((from.Value.x + moved.x) / CellW) * CellW : Snap(from.Value.x + moved.x);
                                    n.Y = AreaMode || Squares ? Mathf.Round((from.Value.y + moved.y) / CellH) * CellH : Snap(from.Value.y + moved.y);
                                }
                            if (drag == Drag.Comment) { dragComment.X = Snap(commentFrom.x + moved.x); dragComment.Y = Snap(commentFrom.y + moved.y); }
                            e.Use();
                        }
                        else if (drag == Drag.Resize)
                        {
                            dragComment.W = Mathf.Max(120, Snap(commentSizeFrom.x + moved.x));
                            dragComment.H = Mathf.Max(60, Snap(commentSizeFrom.y + moved.y));
                            e.Use();
                        }
                        else if (drag == Drag.Pan)
                        {
                            pan += e.delta;
                            if ((m - dragStart).sqrMagnitude > 16) dragMoved = true;
                            e.Use();
                        }
                        else if (drag == Drag.Place) { PreviewMouseDrag(m); e.Use(); }
                        else if (drag == Drag.Panel) { previewMoved += e.delta; e.Use(); }
                        else if (drag == Drag.Wire || drag == Drag.Box) e.Use();
                        break;

                    case EventType.MouseUp:
                        if (drag == Drag.Place)
                        {
                            drag = Drag.None;
                            PreviewMouseUp();
                            e.Use();
                        }
                        else if (drag == Drag.Wire)
                        {
                            if (HitIn(m, rects, out var toNode, out var toPort) && !Fits(PortKind(graph.Nodes[wireNode], wirePort), PortKind(graph.Nodes[toNode], toPort)))
                                message = $"{wirePort} carries {KindWords(PortKind(graph.Nodes[wireNode], wirePort))}, and {toPort} takes {KindWords(PortKind(graph.Nodes[toNode], toPort))}: they don't fit.";
                            else if (HitIn(m, rects, out toNode, out toPort))
                            {
                                // An input takes one wire; a video in takes one from each drawing node.
                                var shared = PortKind(graph.Nodes[wireNode], wirePort) == "video";
                                graph.Wires.RemoveAll(w => w.toNode == toNode && w.toPort == toPort && (!shared || w.fromNode == wireNode && w.fromPort == wirePort));
                                graph.Wires.Add((wireNode, wirePort, toNode, toPort, 0));
                                graph.Nodes[toNode].Settings.Remove(toPort);   // a wired input has no typed value
                            }
                            else if (!graph.Nodes.Values.Any(n => rects[n.Id].Contains(m)))
                            {
                                // Dropped on empty space: the node menu, and whatever is picked gets this wire.
                                pendingWire = (wireNode, wirePort);
                                OpenMenu(m);
                            }
                            drag = Drag.None;
                            e.Use();
                        }
                        else if (drag == Drag.Pan)
                        {
                            if (!dragMoved && e.button == 1)
                            {
                                pendingWire = null;
                                var over = DrawOrder().Reverse().FirstOrDefault(n => rects.TryGetValue(n.Id, out var nr) && nr.Contains(m));
                                if (over == null || !OpenPicks(over, m)) OpenMenu(m);
                            }
                            drag = Drag.None;
                            e.Use();
                        }
                        else if (drag == Drag.Box)
                        {
                            var box = BoxRect(boxStart, m);
                            if (box.width > 3 || box.height > 3)
                                foreach (var n in graph.Nodes.Values) if (box.Overlaps(rects[n.Id])) picked.Add(n.Id);
                            if (picked.Count == 1) selected = picked.First();
                            drag = Drag.None;
                            e.Use();
                        }
                        else if (drag != Drag.None)
                        {
                            if (drag == Drag.Node && dragFrom.Any(f => graph.Nodes.TryGetValue(f.Key, out var n) && (n.X != f.Value.x || n.Y != f.Value.y)))
                                if (!Settle(dragFrom.Keys.ToList(), dragFrom)) message = BoardFull;
                            drag = Drag.None;
                            e.Use();
                        }
                        break;

                    case EventType.ScrollWheel:
                        if (!view.Contains(m)) return;
                        if (menuOpen && MenuRect().Contains(m))
                        {
                            // The menu's list scrolls itself: Unity's scroll view didn't get the wheel in here. Three rows a
                            // notch, by direction only: Unity 6 reports far smaller wheel steps than older Unity did.
                            if (e.delta.y != 0f) menuScroll.y = Mathf.Clamp(menuScroll.y + Mathf.Sign(e.delta.y) * MenuRow * 3, 0, menuMax);
                            e.Use();
                            return;
                        }
                        var point = (m - pan) / zoom;
                        zoom = Mathf.Clamp(zoom * (e.delta.y > 0 ? 0.9f : 1.1f), 0.4f, 2f);
                        pan = m - point * zoom;
                        e.Use();
                        break;
                }
            }

            static float Snap(float v) => Mathf.Round(v / 10) * 10;

            // Nodes just dropped, added or pasted (`moved`, kept together) slide the shortest way off any node they
            // landed on, so nothing ends up hidden under something else.
            const float Gap = 10;

            // The room a node needs: its resting size, plus the line a link node gets under it once its graph runs.
            static Rect Room(Node n)
            {
                var noteLater = !notes.ContainsKey(n) && (n.Type.Name == "input" || n.Type.Name == "output" || n.Type.Name == "port in" || n.Type.Name == "port out" || n.Type.Name == "video out");
                return new Rect(n.X, n.Y, NodeW, RestHeight(n) + (noteLater ? Row : 0));
            }

            // The Tidy button: top to bottom, each node that sits on one above it moves down until it's clear.
            static void Tidy()
            {
                var placed = new List<Rect>();
                var count = 0;
                foreach (var n in graph.Nodes.Values.OrderBy(n => n.Y).ThenBy(n => n.X).ToList())
                {
                    var from = n.Y;
                    for (int tries = 0; tries < 200; tries++)
                    {
                        var r = Room(n);
                        var hit = placed.Where(p => p.Overlaps(new Rect(r.x - Gap, r.y - Gap, r.width + 2 * Gap, r.height + 2 * Gap))).ToList();
                        if (hit.Count == 0) break;
                        n.Y = Mathf.Ceil((hit.Max(p => p.yMax) + Gap) / 10) * 10;
                    }
                    if (n.Y != from) count++;
                    placed.Add(Room(n));
                }
                message = count == 0 ? "Nothing overlaps." : $"Tidied: moved {count} node{(count == 1 ? "" : "s")} down. Ctrl+Z puts them back.";
            }

            static void Unstack(IEnumerable<int> moved)
            {
                var group = moved.Where(graph.Nodes.ContainsKey).Select(id => graph.Nodes[id]).ToList();
                var others = graph.Nodes.Values.Except(group).Select(n => { var r = Room(n); return new Rect(r.x - Gap, r.y - Gap, r.width + 2 * Gap, r.height + 2 * Gap); }).ToList();
                if (group.Count == 0 || others.Count == 0) return;
                var mine = group.Select(Room).ToList();
                bool Clear(Vector2 by) => !mine.Any(a => others.Any(b => b.Overlaps(new Rect(a.x + by.x, a.y + by.y, a.width, a.height))));
                if (Clear(Vector2.zero)) return;
                var ways = new[] { Vector2.up, Vector2.right, Vector2.down, Vector2.left };   // up is down the screen here
                for (int step = 1; step <= 80; step++)
                    foreach (var way in ways)
                    {
                        var by = way * (step * 10);
                        if (!Clear(by)) continue;
                        foreach (var n in group) { n.X += by.x; n.Y += by.y; }
                        return;
                    }
            }

            // ---- The board (the "Computer boards" note): how big a program its memory holds ----
            // The canvas itself has no edge: lay a circuit out however reads best. What's limited is the size of the
            // program it turns into (Memory.cs), against the memory of the board in the computer running it.

            static int boardMemory;      // 0: no limit (no computer runs it, it's a chip's inside, or the setting is off)
            static int usedMemory, usedFrame = -1;
            static string boardName = "";
            static string BoardFull => AreaMode ? "There's no room for that on this board: move or remove something, or fit a bigger board."
                                                : "That doesn't fit in this board's memory: remove something, or fit a bigger board.";
            static string BoardOver => AreaMode ? "Some modules don't fit on the board (marked amber): move them on, press Pack, or remove some before adding more."
                                                : "The circuit is bigger than its board's memory: remove parts before adding more.";

            static void WorkOutBoard(LuaComputer owner)
            {
                boardMemory = boardCols = boardRows = 0;
                if (graph == null || owner == null || !Core.BoardLimit || IsChipFile(file)) { Measure(); return; }
                if (Core.BoardArea)
                {
                    (boardCols, boardRows) = Parts.BoardRoom(owner, out boardName, Squares);
                    if (railsFor != file) { railsFor = file; if (pan.x < (CellW + 14) * zoom) pan.x = (CellW + 24) * zoom; }   // the left rail in sight
                }
                else boardMemory = Parts.BoardMemory(owner, out boardName);
                Measure();
            }

            // The open circuit's size, measured once a frame (fresh: again now, after a change).
            static int Used(bool fresh = false)
            {
                if (graph == null) return 0;
                if (fresh || usedFrame != Time.frameCount) { usedMemory = Memory(graph); usedFrame = Time.frameCount; }
                return usedMemory;
            }

            static bool OverBoard(bool fresh = false)
            {
                if (!AreaMode) return boardMemory > 0 && Used(fresh) > boardMemory;
                if (fresh) Measure();
                return misfits.Count > 0;
            }

            // ---- Board room (test, 2026-11-12: the area build, to compare with memory; setting "BoardArea") ----
            // The board is a grid from the canvas's origin, as big as the board item makes it. Every module sits on a
            // pad of whole cells and no two pads may share a cell. A plain node's pad is its own size; code takes
            // more (a cell for every so many words), a chip takes part of what's inside it, and a node file can set
            // a size outright (cells = 120).

            // With the tile layout the board is a micro logic frame: true squares, a plain gate to a square.
            static bool Squares => Tiles;
            internal static float CellW => Squares ? 64 : NodeW + 20;
            internal static float CellH => Squares ? 64 : 40;
            static float PadX => Squares ? 7 : 13;   // from a part to the edge of its squares
            static float PadY => Squares ? 7 : 5;
            static int boardCols, boardRows;   // 0: not limited by room
            static string railsFor;            // the file whose view has been moved over to show the left rail
            static bool AreaMode => boardCols > 0;
            static int usedCells;
            static readonly Dictionary<int, (int x, int y, int w, int h)> pads = new Dictionary<int, (int, int, int, int)>();
            static readonly HashSet<int> misfits = new HashSet<int>();   // off the board's edge, or on another module's cells
            static readonly Dictionary<string, int> scriptCells = new Dictionary<string, int>();

            // The rows a node takes whatever is wired: every pin it could show, its summary line and its note.
            static int BaseRows(Node n)
            {
                var link = n.Type.Name == "input" || n.Type.Name == "output" || n.Type.Name == "port in" || n.Type.Name == "port out" || n.Type.Name == "video out";
                var height = Head + Row * (Math.Max(ShownIns(n, true).Length, n.Outs.Length) + Math.Max(1, Face(n).Count) + (link ? 1 : 0)) + 6 + 2 * PadY;
                return Mathf.CeilToInt(height / CellH);
            }

            static int CodeCells(string code)
            {
                if (string.IsNullOrEmpty(code)) return 0;
                if (scriptCells.TryGetValue(code, out var known)) return known;
                if (scriptCells.Count > 400) scriptCells.Clear();
                return scriptCells[code] = Mathf.CeilToInt(Lua.Words(code) / (float)WordsPerCell);
            }

            static int CellCount(Node n, int depth = 0)
            {
                var rows = BaseRows(n);
                var t = n.Type;
                if (t.Cells > 0) return Math.Max(rows, t.Cells);
                var cells = rows + CodeCells(n.Script);
                if (t.File != null && IsChipFile(t.File))
                {
                    if (depth < 8 && Inside(t.File) is Graph inner)
                        cells = Math.Max(rows, Mathf.CeilToInt(inner.Nodes.Values.Where(x => x.Type.Category != "Chip").Sum(x => CellCount(x, depth + 1)) * ChipPacking));
                }
                else if (t.Source != null) cells += Mathf.CeilToInt(RunWords(t.Source) / (float)WordsPerCell);
                return cells;
            }

            // A module's pad: one column wide while it's small, squarer as it grows, never shorter than the node drawn on it.
            // On true squares, size says what a part is: a gate is one square, a part with something to show is two
            // wide, a module with a face (a display, a processor, a packed chip) at least two by two. Two pins fit a
            // square's edge, so more pins make it taller; code and what's packed in a chip make it bigger still.
            static (int w, int h) SquareShape(Node n, int depth = 0)
            {
                var t = n.Type;
                var family = Family(n);
                var pipe = Pipe(n);
                var pins = pipe ? Math.Max(ShownIns(n, true).Count(p => !PipePin(n, p)), n.Outs.Count(p => !PipePin(n, p))) : Math.Max(ShownIns(n, true).Length, n.Outs.Length);
                var h = Math.Max(1, Mathf.CeilToInt(pins / (pipe ? 3f : 2f)));
                var faces = Face(n).Count;
                var w = family == "ic" && faces == 0 ? 1 : 2;
                if (family == "connector" || pipe) w = 1;
                // In a memory unit a program is the unit's size, whatever is inside (taller only for its pins).
                if (InUnit(n, out _, out var unitW, out var unitH)) return (unitW, Math.Max(unitH, h));
                if (t.Name == "helm") h = Math.Max(h, 4);   // a helm is a thick bundle: the whole edge of the smallest board
                if (family == "code" || family == "chip") h = Math.Max(h, 2);
                if (faces > 1) h = Math.Max(h, 2);
                var area = w * h;
                if (t.Cells > 0) area = Math.Max(area, Mathf.CeilToInt(t.Cells * 0.47f));
                else if (family == "chip")
                {
                    if (depth < 8 && Inside(t.File) is Graph inner)
                        area = Math.Max(area, Mathf.CeilToInt(inner.Nodes.Values.Where(x => x.Type.Category != "Chip").Sum(x => { var q = SquareShape(x, depth + 1); return q.w * q.h; }) * ChipPacking));
                }
                else
                {
                    area += (CodeCells(n.Script) + 1) / 2;   // code you write takes room; a stock part's own workings are the part
                }
                if (area <= w * h) return (w, h);
                var wide = Math.Max(w, Mathf.CeilToInt(Mathf.Sqrt(area)));   // wider before taller: a face reads better broad
                return (wide, Math.Max(h, Mathf.CeilToInt(area / (float)wide)));
            }

            static (int w, int h) Shape(Node n)
            {
                if (Squares) return SquareShape(n);
                int rows = BaseRows(n), cells = CellCount(n);
                var w = Math.Max(1, Mathf.RoundToInt(Mathf.Sqrt(cells * CellH / CellW)));
                return (w, Math.Max(rows, Mathf.CeilToInt(cells / (float)w)));
            }

            // Link nodes are the board's pinout: they mount on its edge, not on its squares. Links in stand in a
            // rail down the left edge, links out (video among them) down the right; a rail is as long as the board
            // is tall, so a taller board has room for more.
            internal static int EdgeSide(Node n)
            {
                var t = n.Type.Name;
                // The helm is a link in too: the ship computer's whole bundle, arriving at the board's edge.
                return t == "input" || t == "port in" || t == "helm" || t == "bundle receive" || t == "device" || t == "matter" || t == "intake" ? -1 : t == "output" || t == "port out" || t == "video out" || t == "flight" || t == "bundle send" || t == "device out" || t == "outlet" ? 1 : 0;   // flight: the pipe out to the yoke
            }
            static bool OnEdge(Node n) => AreaMode && EdgeSide(n) != 0;

            static (int x, int y, int w, int h) PadOf(Node n)
            {
                if (OnEdge(n)) return (EdgeSide(n) < 0 ? -1 : boardCols, Mathf.RoundToInt(n.Y / CellH), 1, Squares ? SquareShape(n).h : BaseRows(n));
                var (w, h) = Shape(n);
                return (Mathf.RoundToInt(n.X / CellW), Mathf.RoundToInt(n.Y / CellH), w, h);
            }

            static bool OnBoard((int x, int y, int w, int h) p, bool edge) =>
                p.y >= 0 && p.y + p.h <= boardRows && (edge || p.x >= 0 && p.x + p.w <= boardCols);

            static void Measure()
            {
                pads.Clear();
                misfits.Clear();
                usedCells = 0;
                if (graph == null || !AreaMode && !Squares) return;
                var taken = new Dictionary<(int, int), int>();
                foreach (var n in graph.Nodes.Values)
                {
                    var edge = OnEdge(n);
                    var p = pads[n.Id] = PadOf(n);
                    if (!AreaMode) continue;   // no board to fit: only the parts' sizes are wanted
                    if (!edge) usedCells += p.w * p.h;
                    if (!OnBoard(p, edge)) misfits.Add(n.Id);
                    // a program too big for its memory unit doesn't fit either
                    if (InUnit(n, out var limit, out _, out _) && ProgramWords(n) > limit) misfits.Add(n.Id);
                    for (int x = p.x; x < p.x + p.w; x++)
                        for (int y = p.y; y < p.y + p.h; y++)
                            if (taken.TryGetValue((x, y), out var other)) { misfits.Add(n.Id); misfits.Add(other); }
                            else taken[(x, y)] = n.Id;
                }
            }

            // After nodes are dropped, added or pasted. False: the board has no room for them (they are back where
            // `back` says, or left for the caller to remove).
            static bool Settle(ICollection<int> ids, Dictionary<int, Vector2> back)
            {
                if (!AreaMode) { Unstack(ids); return true; }
                var ok = Seat(ids);
                if (!ok && back != null)
                    foreach (var from in back)
                        if (graph.Nodes.TryGetValue(from.Key, out var n)) { n.X = from.Value.x; n.Y = from.Value.y; }
                Measure();
                return ok;
            }

            static bool Free(HashSet<(int, int)> taken, (int x, int y, int w, int h) p, bool edge)
            {
                if (!OnBoard(p, edge)) return false;
                for (int x = p.x; x < p.x + p.w; x++)
                    for (int y = p.y; y < p.y + p.h; y++)
                        if (taken.Contains((x, y))) return false;
                return true;
            }

            static void Take(HashSet<(int, int)> taken, (int x, int y, int w, int h) p)
            {
                for (int x = p.x; x < p.x + p.w; x++)
                    for (int y = p.y; y < p.y + p.h; y++)
                        taken.Add((x, y));
            }

            // Every way to slide on the board, nearest first (a column is as far as five and a half rows).
            static List<(int x, int y)> Slides()
            {
                var all = new List<(int x, int y)>();
                for (int x = -boardCols; x <= boardCols; x++)
                    for (int y = -boardRows; y <= boardRows; y++) all.Add((x, y));
                float Far((int x, int y) by) => by.x * CellW * (by.x * CellW) + by.y * CellH * (by.y * CellH);
                return all.OrderBy(Far).ToList();
            }

            // Puts the nodes on free cells: all together the shortest way if that works (a dragged group keeps its
            // shape), else each to the nearest free place of its own. A part on the edge only slides along its rail.
            static bool Seat(ICollection<int> ids)
            {
                var group = ids.Where(graph.Nodes.ContainsKey).Select(id => graph.Nodes[id]).ToList();
                if (group.Count == 0) return true;
                var taken = new HashSet<(int, int)>();
                foreach (var n in graph.Nodes.Values)
                    if (!ids.Contains(n.Id)) Take(taken, PadOf(n));
                var slides = Slides();
                var mine = group.Select(PadOf).ToList();
                var edge = group.Select(OnEdge).ToList();
                (int x, int y, int w, int h) Moved(int i, (int x, int y) by) => (mine[i].x + (edge[i] ? 0 : by.x), mine[i].y + by.y, mine[i].w, mine[i].h);
                void Put(int i, (int x, int y, int w, int h) p) { group[i].X = p.x * CellW; group[i].Y = p.y * CellH; }
                bool Apart()
                {
                    var seen = new HashSet<(int, int)>();
                    foreach (var p in mine)
                        for (int x = p.x; x < p.x + p.w; x++)
                            for (int y = p.y; y < p.y + p.h; y++)
                                if (!seen.Add((x, y))) return false;
                    return true;
                }
                if (Apart())
                    foreach (var by in slides)
                    {
                        if (!Enumerable.Range(0, group.Count).All(i => Free(taken, Moved(i, by), edge[i]))) continue;
                        for (int i = 0; i < group.Count; i++) Put(i, Moved(i, by));
                        return true;
                    }
                var places = new List<(int x, int y, int w, int h)>();
                for (int i = 0; i < group.Count; i++)
                {
                    var found = false;
                    foreach (var by in slides)
                    {
                        var at = Moved(i, by);
                        if (!Free(taken, at, edge[i])) continue;
                        Take(taken, at);
                        places.Add(at);
                        found = true;
                        break;
                    }
                    if (!found) return false;
                }
                for (int i = 0; i < group.Count; i++) Put(i, places[i]);
                return true;
            }

            // The Pack button: every module onto the grid, column by column, in the order they stand left to right;
            // the edge's parts down their rails.
            static void Pack()
            {
                if (!AreaMode) return;
                var taken = new HashSet<(int, int)>();
                int left = 0, below = 0;
                foreach (var n in graph.Nodes.Values.OrderBy(n => Mathf.RoundToInt(n.X / CellW)).ThenBy(n => n.Y).ToList())
                {
                    var edge = OnEdge(n);
                    var pad = PadOf(n);
                    int w = pad.w, h = pad.h;
                    var placed = false;
                    for (int x = edge ? pad.x : 0; (edge ? x == pad.x : x + w <= boardCols) && !placed; x++)
                        for (int y = 0; y + h <= boardRows && !placed; y++)
                        {
                            if (!Free(taken, (x, y, w, h), edge)) continue;
                            Take(taken, (x, y, w, h));
                            n.X = x * CellW; n.Y = y * CellH;
                            placed = true;
                        }
                    if (placed) continue;
                    n.X = (boardCols + 2) * CellW; n.Y = below * CellH;
                    below += h;
                    left++;
                }
                Measure();
                message = left == 0 ? "Packed onto the board. Ctrl+Z puts it back."
                                    : $"{left} module{(left == 1 ? " doesn't" : "s don't")} fit on this board: {(left == 1 ? "it stands" : "they stand")} to its right. Ctrl+Z puts it back.";
            }

            // The board, its cells' columns, each module's pad (amber where one doesn't fit) and the label.
            static void DrawRoom(Rect view)
            {
                Rect At(float x, float y, float w, float h) => new Rect(x * zoom + pan.x, y * zoom + pan.y, w * zoom, h * zoom);
                var board = Squares ? At(0, 0, boardCols * CellW, boardRows * CellH) : At(-3, -3, boardCols * CellW + 6, boardRows * CellH + 6);
                Fill(board, new Color(0.4f, 1f, 0.6f, 0.035f));
                // The edge rails: links in down the left, links out down the right.
                var gold = new Color(0.95f, 0.78f, 0.35f);
                foreach (var rail in Squares
                    ? new[] { At(-CellW + 3, 0, CellW - 6, boardRows * CellH), At(boardCols * CellW + 3, 0, CellW - 6, boardRows * CellH) }
                    : new[] { At(-CellW - 3, -3, CellW - 3, boardRows * CellH + 6), At(boardCols * CellW + 6, -3, CellW - 3, boardRows * CellH + 6) })
                {
                    Fill(rail, new Color(gold.r, gold.g, gold.b, 0.03f));
                    Border(rail, new Color(gold.r, gold.g, gold.b, 0.22f));
                }
                Border(board, new Color(0.4f, 1f, 0.6f, 0.4f));
                for (int c = 1; c < boardCols; c++)
                    Fill(new Rect(c * CellW * zoom + pan.x, board.y, 1, board.height), new Color(0.4f, 1f, 0.6f, 0.07f));
                if (Squares)
                    for (int row = 1; row < boardRows; row++)
                        Fill(new Rect(board.x, row * CellH * zoom + pan.y, board.width, 1), new Color(0.4f, 1f, 0.6f, 0.07f));
                foreach (var pad in pads)
                {
                    var p = pad.Value;
                    var bad = misfits.Contains(pad.Key);
                    var r = At(p.x * CellW + 2, p.y * CellH + 1, p.w * CellW - 4, p.h * CellH - 2);
                    Fill(r, bad ? new Color(1f, 0.72f, 0.3f, 0.1f) : new Color(1, 1, 1, 0.035f));
                    Border(r, bad ? new Color(1f, 0.72f, 0.3f, 0.8f) : new Color(1, 1, 1, 0.12f));
                }
                var all = boardCols * boardRows;
                var over = misfits.Count > 0 || usedCells > all;
                var text = $"{boardName}   room {usedCells:N0} / {all:N0} squares" +
                           (misfits.Count > 0 ? $"   {misfits.Count} don't fit: move them on, or press Pack" : usedCells > all ? "   over" : "");
                var size = noteText.CalcSize(new GUIContent(text));
                var label = new Rect(view.width - size.x - 26 - BesidePreview(view), 8, size.x + 16, 20);
                Fill(label, new Color(0, 0, 0, 0.5f));
                Fill(new Rect(label.x, label.yMax, label.width, 2), new Color(1, 1, 1, 0.08f));
                Fill(new Rect(label.x, label.yMax, label.width * Mathf.Clamp01(usedCells / (float)all), 2), over ? new Color(1f, 0.72f, 0.3f, 0.9f) : new Color(0.4f, 1f, 0.6f, 0.7f));
                GUI.Label(new Rect(label.x + 8, label.y + 1, size.x + 4, 18), text, over ? warnText : noteText);
            }

            static void Discard(ICollection<int> ids)
            {
                graph.Wires.RemoveAll(w => ids.Contains(w.fromNode) || ids.Contains(w.toNode));
                foreach (var id in ids.ToList()) { graph.Nodes.Remove(id); picked.Remove(id); }
                if (ids.Contains(selected)) selected = -1;
            }

            // The board's label, in the canvas's top right corner: whose it is, how much of its memory the circuit
            // takes (amber when over), and a bar of the same.
            static void DrawBoard(Rect view)
            {
                if (AreaMode) { DrawRoom(view); return; }
                if (boardMemory <= 0) return;
                var used = Used();
                var over = used > boardMemory;
                var text = $"{boardName}   memory {used:N0} / {boardMemory:N0}" + (over ? "   over: remove parts before adding more" : "");
                var size = noteText.CalcSize(new GUIContent(text));
                var r = new Rect(view.width - size.x - 26 - BesidePreview(view), 8, size.x + 16, 20);
                Fill(r, new Color(0, 0, 0, 0.5f));
                Fill(new Rect(r.x, r.yMax, r.width, 2), new Color(1, 1, 1, 0.08f));
                Fill(new Rect(r.x, r.yMax, r.width * Mathf.Clamp01(used / (float)boardMemory), 2), over ? new Color(1f, 0.72f, 0.3f, 0.9f) : new Color(0.4f, 1f, 0.6f, 0.7f));
                GUI.Label(new Rect(r.x + 8, r.y + 1, size.x + 4, 18), text, over ? warnText : noteText);
            }

            static Rect BoxRect(Vector2 a, Vector2 b) => Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));

            // ---- Comment boxes ----

            static Rect CommentRect(Comment c) => new Rect(c.X * zoom + pan.x, c.Y * zoom + pan.y, c.W * zoom, c.H * zoom);
            static Rect CommentHead(Comment c) { var r = CommentRect(c); return new Rect(r.x, r.y, r.width - 26 * zoom, 28 * zoom); }
            static Rect CommentClose(Comment c) { var r = CommentRect(c); return new Rect(r.xMax - 26 * zoom, r.y, 26 * zoom, 28 * zoom); }
            static Rect CommentCorner(Comment c) { var r = CommentRect(c); return new Rect(r.xMax - 18 * zoom, r.yMax - 18 * zoom, 18 * zoom, 18 * zoom); }

            static void DrawComment(Comment c)
            {
                var r = CommentRect(c);
                var head = new Rect(r.x, r.y, r.width, 28 * zoom);
                var e = Event.current;
                if (e.type == EventType.Repaint)
                {
                    // Silkscreen on the board: a thin white outline and lettering.
                    Fill(r, new Color(1, 1, 1, 0.025f));
                    Border(r, new Color(0.9f, 0.95f, 0.9f, 0.45f));
                    Fill(new Rect(head.x, head.yMax - 1, head.width, 1), new Color(0.9f, 0.95f, 0.9f, 0.3f));
                    if (c == pickedComment) Border(r, new Color(1f, 0.78f, 0.3f, 0.85f));
                    var k = r.max;   // the resize grip: three short diagonals in the corner
                    for (int i = 1; i <= 3; i++) Line(k - new Vector2(4 * i * zoom + 3, 3), k - new Vector2(3, 4 * i * zoom + 3), 1.5f, new Color(1, 1, 1, 0.35f));
                }
                if (c == editingComment)
                {
                    GUI.SetNextControlName(CommentField);
                    c.Text = GUI.TextField(new Rect(head.x + 6 * zoom, head.y + 4 * zoom, head.width - 38 * zoom, head.height - 8 * zoom), c.Text, field);
                    if (GUI.GetNameOfFocusedControl() != CommentField) GUI.FocusControl(CommentField);
                    if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
                    {
                        editingComment = null;
                        GUIUtility.keyboardControl = 0;
                        e.Use();
                    }
                }
                else GUI.Label(new Rect(head.x + 10 * zoom, head.y, head.width - 42 * zoom, head.height), c.Text, commentTitle);
                GUI.Label(CommentClose(c), "\u00d7", close);   // the click is taken in HandleMouse
            }

            static void DrawNode(Node n, Rect r)
            {
                if (SquareOn(n)) { DrawSquare(n, r); return; }
                var wired = new HashSet<string>(graph.Wires.Where(w => w.toNode == n.Id).Select(w => w.toPort));
                var outWired = new HashSet<string>(graph.Wires.Where(w => w.fromNode == n.Id).Select(w => w.fromPort));
                var colour = Header(n.Type);
                var headH = Head * zoom;
                // On the board (tiles), a node is drawn as the part it is; the panel's copy keeps the plain look.
                var part = Tiles && !inspecting && !expandAll;
                var family = part ? Family(n) : null;
                if (Event.current.type == EventType.Repaint)
                {
                    // A chip on the board: black epoxy, a pin-1 dot, its kind's colour as a stripe under the name.
                    Rounded(new Rect(r.x + 3 * zoom, r.y + 5 * zoom, r.width, r.height), new Color(0, 0, 0, 0.5f));   // shadow
                    if (picked.Contains(n.Id)) Rounded(new Rect(r.x - 2, r.y - 2, r.width + 4, r.height + 4), new Color(1f, 0.78f, 0.3f));
                    if (part) PartBody(n, r, family, colour);
                    else
                    {
                    Rounded(r, new Color(0.075f, 0.08f, 0.085f, 1f));
                    // The title bar: filled with its group's colour, or (Core.ColourHeaders off) dark with a stripe of it.
                    var filled = Core.ColourHeaders;
                    var bar = filled ? Color.Lerp(colour, Color.black, 0.15f) : new Color(0.11f, 0.115f, 0.12f, 1f);
                    Rounded(new Rect(r.x, r.y, r.width, headH), bar);
                    Fill(new Rect(r.x, r.y + headH - Mathf.Min(6, headH / 2), r.width, Mathf.Min(6, headH / 2)), bar);
                    if (!filled) Fill(new Rect(r.x + 6 * zoom, r.y + headH - 2 * zoom, r.width - 12 * zoom, 2 * zoom), colour);
                    Tinted(new Rect(r.x + 6 * zoom, r.y + headH / 2 - 3 * zoom, 6 * zoom, 6 * zoom), circle, filled ? new Color(0, 0, 0, 0.45f) : new Color(0.32f, 0.33f, 0.35f));
                    Border(r, n.Type.File != null && IsChipFile(n.Type.File) ? new Color(0.95f, 0.75f, 0.3f, 0.55f) : new Color(1, 1, 1, 0.07f));
                    }
                }
                GUI.Label(new Rect(r.x + 17 * zoom, r.y, r.width - 59 * zoom, headH), n.Type.Shown.ToUpperInvariant(), head);
                GUI.Label(new Rect(r.xMax - 52 * zoom, r.y, 28 * zoom, headH), "U" + n.Id, idStyle);   // a board's part number
                if ((!part || picked.Contains(n.Id)) && GUI.Button(new Rect(r.xMax - 21 * zoom, r.y + 3 * zoom, 17 * zoom, headH - 6 * zoom), "×", close)) pendingDelete = n.Id;
                if (Open(n))
                {
                    var descRect = new Rect(r.x + 8 * zoom, r.y + headH, r.width - 14 * zoom, Desc * zoom);
                    GUI.Label(descRect, ShortHelp(n.Type), desc);
                    if (descRect.Contains(Event.current.mousePosition)) hoverDoc = $"{n.Type.Name}: {n.Type.Help}";
                }
                else if (new Rect(r.x, r.y, r.width, headH).Contains(Event.current.mousePosition))
                    hoverDoc = $"{n.Type.Name}: {n.Type.Help}  (click it for its settings)";

                var ins = ShownIns(n);
                var rows = Math.Max(ins.Length, n.Outs.Length);
                for (int i = 0; i < rows; i++)
                {
                    var y = r.y + (BodyOf(n) + 3 + Row * i) * zoom;
                    var rowH = Row * zoom;
                    var hasOut = i < n.Outs.Length;
                    if (i < ins.Length)
                    {
                        var p = ins[i];
                        if (part && family != "connector" && Event.current.type == EventType.Repaint)
                            Fill(new Rect(r.x - 9 * zoom, y + rowH / 2 - 3 * zoom, 11 * zoom, 6 * zoom), new Color(0.7f, 0.72f, 0.76f));
                        InDot(n, p, new Vector2(r.x, y + rowH / 2), wired.Contains(p));
                        var nameW = label.CalcSize(new GUIContent(p)).x;
                        GUI.Label(new Rect(r.x + 10 * zoom, y, nameW + 2, rowH), p, label);
                        var inTag = KindTag(PortKind(n, p));
                        tag.normal.textColor = KindColour(PortKind(n, p));
                        var tagW = tag.CalcSize(new GUIContent(inTag)).x;
                        GUI.Label(new Rect(r.x + 12 * zoom + nameW, y, tagW + 2, rowH), inTag, tag);
                        if (!wired.Contains(p))
                        {
                            // An unwired input's value, typed in; empty means the node's default (shown greyed).
                            n.Settings.TryGetValue(p, out var v);
                            var fieldX = Mathf.Max(52 * zoom, 16 * zoom + nameW + tagW);
                            var width = hasOut ? r.width * 0.5f - fieldX : r.width - fieldX - 12 * zoom;
                            var box = new Rect(r.x + fieldX, y + 3 * zoom, width, rowH - 6 * zoom);
                            if (Tiles && !inspecting)
                            {
                                if (!string.IsNullOrEmpty(v)) GUI.Label(new Rect(box.x + 4 * zoom, box.y, box.width, box.height), v, dim);
                            }
                            else
                            {
                                var typed = GUI.TextField(box, v ?? "", field);
                                if (typed != (v ?? "")) { if (typed == "") n.Settings.Remove(p); else n.Settings[p] = typed; }
                                if (string.IsNullOrEmpty(typed) && Event.current.type == EventType.Repaint)
                                    GUI.Label(new Rect(box.x + 4 * zoom, box.y, box.width, box.height), Default(n.Type, p), hint);
                            }
                        }
                    }
                    if (hasOut)
                    {
                        var p = n.Outs[i];
                        GUI.Label(new Rect(r.x + r.width * 0.5f, y, r.width * 0.5f - 12 * zoom, rowH), p, labelRight);
                        var outTag = KindTag(PortKind(n, p));
                        tag.normal.textColor = KindColour(PortKind(n, p));
                        var outNameW = labelRight.CalcSize(new GUIContent(p)).x;
                        var outTagW = tag.CalcSize(new GUIContent(outTag)).x;
                        GUI.Label(new Rect(r.xMax - 14 * zoom - outNameW - outTagW, y, outTagW + 2, rowH), outTag, tag);
                        if (Live(n.Id, p, out var value) && !outWired.Contains(p))
                        {
                            // An output with no wire shows its value beside its name.
                            var nameW = labelRight.CalcSize(new GUIContent(p)).x;
                            GUI.Label(new Rect(r.x + 10 * zoom, y, r.width - 22 * zoom - nameW - outTagW - 8 * zoom, rowH), Show(value), liveText);
                        }
                        if (part && family != "connector" && Event.current.type == EventType.Repaint)
                            Fill(new Rect(r.xMax - 2 * zoom, y + rowH / 2 - 3 * zoom, 11 * zoom, 6 * zoom), new Color(0.7f, 0.72f, 0.76f));
                        OutDot(n, p, new Vector2(r.xMax, y + rowH / 2), outWired.Contains(p));
                    }
                }
                var settings = Open(n) ? Settings(n.Type).ToList() : new List<string>();
                var top = r.y + (BodyOf(n) + 3 + Row * rows + 3) * zoom;
                if (part && Event.current.type == EventType.Repaint)
                {
                    // What's left of the part's face under its pins and its summary line.
                    var faceRows = Face(n).Count;
                    var used = (faceRows > 0 ? Row * faceRows + 3 : 0) * zoom;
                    var under = (notes.ContainsKey(n) ? Row : 0) * zoom;
                    PartFace(n, new Rect(r.x + 12 * zoom, top + used + 2 * zoom, r.width - 24 * zoom, r.yMax - top - used - under - 10 * zoom), family, colour);
                }
                if (ins.Length < n.Ins.Length)
                {
                    // Inputs kept out of the way: a small dim pin under the others stands for them.
                    var more = new Rect(r.x - 3 * zoom, top - 5 * zoom, 6 * zoom, 4 * zoom);
                    if (Event.current.type == EventType.Repaint) Fill(more, new Color(1, 1, 1, 0.3f));
                    if (new Rect(more.x - 4, more.y - 4, more.width + 8, more.height + 8).Contains(Event.current.mousePosition))
                        hoverDoc = $"{n.Type.Name} has more inputs you don't have to use ({string.Join(", ", n.Ins.Except(ins).ToArray())}): click the part, or drag a wire, to see them.";
                }
                if (settings.Count > 0)
                {
                    if (Event.current.type == EventType.Repaint) Fill(new Rect(r.x + 8 * zoom, top - 2 * zoom, r.width - 16 * zoom, 1), new Color(1, 1, 1, 0.07f));
                    // Labels as wide as the longest name needs (within reason), so "background" isn't cut short.
                    var labelW = Mathf.Clamp(settings.Max(s => dim.CalcSize(new GUIContent(s)).x) + 6 * zoom, 56 * zoom, 92 * zoom);
                    for (int i = 0; i < settings.Count; i++)
                    {
                        var s = settings[i];
                        var y = top + Row * i * zoom;
                        var labelRect = new Rect(r.x + 10 * zoom, y, labelW, Row * zoom);
                        var onFace = Face(n).Any(f => f.key == s);
                        GUI.Label(labelRect, s, onFace ? label : dim);   // bright: it shows on the node
                        if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && labelRect.Contains(Event.current.mousePosition))
                        {
                            ToggleShown(n, s);
                            Event.current.Use();
                        }
                        var canPin = CanPin(n.Type, s);
                        var isPin = canPin && Pinned(n).Contains(s);
                        var rowRect = new Rect(r.x, y, r.width, Row * zoom);
                        if (labelRect.Contains(Event.current.mousePosition))
                            hoverDoc = (n.Type.Docs.TryGetValue(s, out var doc) ? $"{s}: {doc}" : $"{s}: a setting of {n.Type.Name}") +
                                       (onFace ? "  Click: take it off the part." : "  Click: show it on the part.") +
                                       (canPin ? isPin ? "  Right-click: back to a plain setting." : "  Right-click: make it a pin, so a wire can set it." : "");
                        if (canPin && Event.current.type == EventType.MouseDown && Event.current.button == 1 && rowRect.Contains(Event.current.mousePosition))
                        {
                            TogglePin(n, s);
                            Event.current.Use();
                        }
                        if (isPin && Event.current.type == EventType.Repaint)
                            Fill(new Rect(r.x + 3 * zoom, y + Row * zoom / 2 - 2.5f * zoom, 5 * zoom, 5 * zoom), KindColour("number"));
                        var value = n.Settings.TryGetValue(s, out var v) ? v : n.Type.Settings[s];
                        var box = new Rect(r.x + 12 * zoom + labelW, y + 3 * zoom, r.width - 24 * zoom - labelW, (Row - 6) * zoom);
                        var choices = ChoicesOf(n, s);
                        // An input or output node's index: still typed, with a list of what each number is linked to
                        // beside it once the circuit runs on a computer.
                        if (choices == null && s == "index" && runner != null && (n.Type.Name == "input" || n.Type.Name == "output"))
                        {
                            var pick = new Rect(box.xMax - 18 * zoom, box.y, 18 * zoom, box.height);
                            box.width -= 20 * zoom;
                            if (GUI.Button(pick, "▾", choiceButton))
                            {
                                var links = Lua.LinkList(runner, n.Type.Name == "output");
                                if (links.Count == 0) links.Add(null);
                                choiceNode = n; choiceKey = s; choiceSeveral = true;   // tick the links it carries
                                choiceZoom = zoom; choiceInPanel = inspecting;
                                choiceValues = links.Select((x, k) => (k + 1).ToString()).ToArray();
                                choiceItems = links.Select((x, k) => $"{k + 1}: {x ?? (links.Count == 1 && runner.Inputs.Count + runner.Outputs.Count == 0 ? "nothing linked yet" : "empty")}").ToArray();
                                choiceAt = new Rect(r.x + 10 * zoom, box.yMax + 2, Mathf.Max(r.width - 20 * zoom, 240 * zoom), 0);
                            }
                        }
                        if (choices == null)
                        {
                            var typed = GUI.TextField(box, value, field);
                            if (typed != value) n.Settings[s] = typed;
                        }
                        else if (choices.Length == 2 && choices[0] == "0" && choices[1] == "1")
                        {
                            // On/off: a click flips it.
                            var on = value == "1";
                            if (GUI.Button(box, on ? "  on" : "  off", choiceButton)) n.Settings[s] = on ? "0" : "1";
                            if (Event.current.type == EventType.Repaint)
                            {
                                var mark = new Rect(box.xMax - box.height, box.y + 2 * zoom, box.height - 4 * zoom, box.height - 4 * zoom);
                                Tinted(mark, on ? circle : ring, on ? new Color(0.45f, 1f, 0.6f) : new Color(1, 1, 1, 0.35f));
                            }
                        }
                        else
                        {
                            // A list to pick from (colours show a swatch).
                            var swatch = IsColour(s);
                            var several = n.Type.Multi != null && n.Type.Multi.Contains(s);
                            var count = several ? value.Split(',').Count(v => v.Trim() != "" && v.Trim() != "none") : 1;
                            if (GUI.Button(box, (swatch ? "     " : "") + (count > 2 ? count + " picked" : value) + "  ▾", choiceButton))
                            {
                                choiceNode = n; choiceKey = s; choiceItems = choices; choiceValues = null; choiceSeveral = several;
                                choiceZoom = zoom; choiceInPanel = inspecting;
                                choiceAt = new Rect(box.x, box.yMax + 2, Mathf.Max(box.width, 120 * zoom), 0);
                            }
                            if (swatch && Event.current.type == EventType.Repaint && SwatchColour(value, out var sc))
                                Fill(new Rect(box.x + 4 * zoom, box.y + 3 * zoom, 12 * zoom, box.height - 6 * zoom), sc);
                        }
                    }
                    top += Row * settings.Count * zoom + 6 * zoom;
                }
                else if (Face(n) is var face && face.Count > 0)
                {
                    foreach (var (key, value) in face)
                    {
                        var keyW = dim.CalcSize(new GUIContent(key)).x;
                        GUI.Label(new Rect(r.x + 10 * zoom, top, keyW + 2, Row * zoom), key, dim);
                        GUI.Label(new Rect(r.x + 15 * zoom + keyW, top, r.width - 27 * zoom - keyW, Row * zoom), value, label);
                        top += Row * zoom;
                    }
                    top += 3 * zoom;
                }
                else top -= 3 * zoom;
                if (notes.TryGetValue(n, out var note))
                    GUI.Label(new Rect(r.x + 10 * zoom, top, r.width - 18 * zoom, Row * zoom), (note.warn ? "! " : "") + note.text, note.warn ? warnText : noteText);
            }

            // ---- Square parts: a part on true squares ----
            // One square: a gate, its name on its body and a leg per pin. Two wide: the name on a band across the
            // top and one line saying what it's set to. Two by two and up: a face in the middle (a screen, a
            // processor's cap, a sensor's can), with the pins' names beside their legs.

            static GUIStyle tileName, tilePin;

            static void DrawSquare(Node n, Rect r)
            {
                var family = Family(n);
                var colour = Header(n.Type);
                var p = pads[n.Id];
                var big = p.w >= 2;
                var band = BandOf(n);
                var ins = ShownIns(n);
                var outs = n.Outs;
                var repaint = Event.current.type == EventType.Repaint;
                if (tileName == null || tilePin == null)
                {
                    tileName = new GUIStyle(GUI.skin.label) { font = GameLook.DisplayFont, alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip, wordWrap = false, padding = new RectOffset(0, 0, 0, 0) };
                    tileName.normal.textColor = Color.white;
                    tilePin = new GUIStyle(GUI.skin.label) { clipping = TextClipping.Clip, wordWrap = false, padding = new RectOffset(0, 0, 0, 0) };
                    tilePin.normal.textColor = new Color(0.78f, 0.81f, 0.86f);
                }
                tileName.fontSize = Mathf.Max(6, Mathf.RoundToInt(9 * zoom));
                tilePin.fontSize = Mathf.Max(6, Mathf.RoundToInt(9 * zoom));
                var silver = new Color(0.7f, 0.72f, 0.76f);
                var gold = new Color(0.95f, 0.78f, 0.35f);
                if (repaint)
                {
                    Rounded(new Rect(r.x + 2 * zoom, r.y + 3 * zoom, r.width, r.height), new Color(0, 0, 0, 0.5f));
                    if (family == "connector")
                    {
                        var side = EdgeSide(n);
                        for (var y = r.y + 4 * zoom; y + 4 * zoom < r.yMax - 2 * zoom; y += 8 * zoom)
                            Fill(new Rect(side < 0 ? r.x - 7 * zoom : r.xMax, y, 7 * zoom, 4 * zoom), gold);
                    }
                    else
                    {
                        for (int i = 0; i < ins.Length; i++) Fill(new Rect(r.x - 6 * zoom, PinAt(n, r, ins, ins[i]) - 2.5f * zoom, 8 * zoom, 5 * zoom), silver);
                        for (int i = 0; i < outs.Length; i++) Fill(new Rect(r.xMax - 2 * zoom, PinAt(n, r, outs, outs[i]) - 2.5f * zoom, 8 * zoom, 5 * zoom), silver);
                    }
                    if (picked.Contains(n.Id)) Rounded(new Rect(r.x - 2, r.y - 2, r.width + 4, r.height + 4), new Color(1f, 0.78f, 0.3f));
                    Color body;
                    switch (family)
                    {
                        case "connector": body = Color.Lerp(colour, Color.black, 0.55f); break;
                        case "source": body = new Color(0.2f, 0.215f, 0.24f); break;
                        case "display": body = new Color(0.1f, 0.11f, 0.135f); break;
                        case "code": body = new Color(0.055f, 0.085f, 0.075f); break;
                        default: body = new Color(0.065f, 0.07f, 0.075f); break;
                    }
                    Rounded(r, body);
                    var top = Color.Lerp(colour, Color.black, 0.2f);
                    Rounded(new Rect(r.x, r.y, r.width, band), top);
                    if (big || Plug(n)) Fill(new Rect(r.x, r.y + band / 2, r.width, band / 2), top);
                    Border(r, family == "chip" || family == "connector" ? new Color(gold.r, gold.g, gold.b, 0.5f) : new Color(1, 1, 1, 0.1f));
                }
                var name = n.Type.Shown.ToUpperInvariant();
                var face = Face(n);
                if (big)
                {
                    GUI.Label(new Rect(r.x + 2 * zoom, r.y, r.width - 4 * zoom, band), name, tileName);
                    // A one-square-high part has its pins' names on the same line: only the value there, no key.
                    var line = face.Count > 0 ? (face.Count > 1 || p.h < 2 && ins.Length + outs.Length > 0 ? string.Join("  ", face.Select(f => f.value).ToArray()) : face[0].key + " " + face[0].value) : null;
                    var lineH = 13 * zoom;
                    var inner = new Rect(r.x + r.width * 0.3f, r.y + band + 5 * zoom, r.width * 0.4f, r.height - band - 10 * zoom - (line != null && p.h >= 2 ? lineH : 0));
                    if (p.h >= 2 && repaint) PartFace(n, inner, family, colour);
                    if (line != null)
                    {
                        tilePin.alignment = TextAnchor.MiddleCenter;
                        GUI.Label(p.h >= 2 ? new Rect(r.x + 4 * zoom, r.yMax - lineH - 3 * zoom, r.width - 8 * zoom, lineH) : new Rect(r.x + r.width * 0.2f, r.y + band, r.width * 0.6f, r.height - band), line, tilePin);
                    }
                    // Pins' names beside their legs, where there's a clear strip down each side.
                    var strip = r.width * 0.29f;
                    for (int i = 0; i < ins.Length; i++)
                    {
                        tilePin.alignment = TextAnchor.MiddleLeft;
                        GUI.Label(new Rect(r.x + 6 * zoom, PinAt(n, r, ins, ins[i]) - 7 * zoom, strip, 14 * zoom), PinName(n, ins[i]), tilePin);
                    }
                    for (int i = 0; i < outs.Length; i++)
                    {
                        tilePin.alignment = TextAnchor.MiddleRight;
                        GUI.Label(new Rect(r.xMax - 6 * zoom - strip, PinAt(n, r, outs, outs[i]) - 7 * zoom, strip, 14 * zoom), PinName(n, outs[i]), tilePin);
                    }
                }
                else
                {
                    // One square wide: the name is the whole face (a connector says which link it is).
                    var numbered = n.Type.Settings.ContainsKey("index") || n.Type.Settings.ContainsKey("port");
                    var text = family == "connector" && numbered ? (EdgeSide(n) < 0 ? "IN " : "OUT ") + SettingOr(n, n.Type.Settings.ContainsKey("index") ? "index" : "port") : name;
                    if (Plug(n))
                    {
                        // Several pins on one connector: its name across the top, each pin's name beside it.
                        var pipe = Pipe(n);
                        // A pipe part's name shares its band with the pipe's two pins: set smaller, between them.
                        if (pipe) tileName.fontSize = Mathf.Max(6, Mathf.RoundToInt(5.8f * zoom));
                        GUI.Label(pipe ? new Rect(r.x + 5 * zoom, r.y, r.width - 10 * zoom, band) : new Rect(r.x + 1, r.y, r.width - 2, band), text, tileName);
                        if (pipe) tileName.fontSize = Mathf.Max(6, Mathf.RoundToInt(9 * zoom));
                        for (int i = 0; i < outs.Length; i++)
                        {
                            if (pipe && PipePin(n, outs[i])) continue;
                            tilePin.alignment = TextAnchor.MiddleRight;
                            GUI.Label(new Rect(r.x + 4 * zoom, PinAt(n, r, outs, outs[i]) - 7 * zoom, r.width - 11 * zoom, 14 * zoom), PinName(n, outs[i]), tilePin);
                        }
                        for (int i = 0; i < ins.Length; i++)
                        {
                            if (pipe && PipePin(n, ins[i])) continue;
                            tilePin.alignment = TextAnchor.MiddleLeft;
                            GUI.Label(new Rect(r.x + 7 * zoom, PinAt(n, r, ins, ins[i]) - 7 * zoom, r.width - 11 * zoom, 14 * zoom), PinName(n, ins[i]), tilePin);
                        }
                    }
                    else
                    {
                        // A name too long for the square (SHARED) is set smaller instead of cut (it doesn't wrap).
                        var longest = text.Length;
                        if (longest > 5) tileName.fontSize = Mathf.Max(6, Mathf.RoundToInt(9 * zoom * 5.3f / longest));
                        GUI.Label(new Rect(r.x + 1, r.y + band, r.width - 2, r.height - band), text, tileName);
                        if (longest > 5) tileName.fontSize = Mathf.Max(6, Mathf.RoundToInt(9 * zoom));
                    }
                }
                var wired = new HashSet<string>(graph.Wires.Where(w => w.toNode == n.Id).Select(w => w.toPort));
                var outWired = new HashSet<string>(graph.Wires.Where(w => w.fromNode == n.Id).Select(w => w.fromPort));
                for (int i = 0; i < ins.Length; i++) InDot(n, ins[i], new Vector2(r.x, PinAt(n, r, ins, ins[i])), wired.Contains(ins[i]));
                for (int i = 0; i < outs.Length; i++) OutDot(n, outs[i], new Vector2(r.xMax, PinAt(n, r, outs, outs[i])), outWired.Contains(outs[i]));
                if (notes.TryGetValue(n, out var note) && note.warn)
                {
                    if (repaint) Tinted(new Rect(r.xMax - 9 * zoom, r.y + band + 3 * zoom, 6 * zoom, 6 * zoom), circle, new Color(1f, 0.72f, 0.3f));
                }
                if (r.Contains(Event.current.mousePosition) && hoverDoc == null)
                    hoverDoc = $"{n.Type.Shown}: {n.Type.Help}" + (notes.TryGetValue(n, out var said) ? $"  ({said.text})" : "") +
                               (ins.Length + outs.Length > 0 ? $"  Pins: {string.Join(", ", ins.Concat(outs).ToArray())}." : "");
            }

            // ---- Parts: a tile drawn as the board component it is ----
            // connector: a link in or out, on the board's edge. chip: a packed chip. code: a part that runs written
            // code. display: draws on a monitor. timer: keeps time or remembers. source: reads the ship. ic: the rest.
            static string Family(Node n)
            {
                var t = n.Type;
                if (EdgeSide(n) != 0) return "connector";
                if (t.File != null && IsChipFile(t.File)) return "chip";
                if (!string.IsNullOrEmpty(n.Script) || t.Name == "lua" || t.Category == "Script" || t.Category == "Ship OS") return "code";
                if (t.Category == "Display" || t.Category == "Controls") return "display";
                if (t.Category == "Time and memory") return "timer";
                if (t.Category == "Ship" || t.Category == "Signals" || t.Name == "constant") return "source";
                return "ic";
            }

            static void PartBody(Node n, Rect r, string family, Color colour)
            {
                Color body;
                switch (family)
                {
                    case "connector": body = Color.Lerp(colour, Color.black, 0.55f); break;
                    case "source": body = new Color(0.2f, 0.215f, 0.24f); break;
                    case "display": body = new Color(0.1f, 0.11f, 0.135f); break;
                    case "code": body = new Color(0.055f, 0.085f, 0.075f); break;
                    default: body = new Color(0.065f, 0.07f, 0.075f); break;
                }
                var gold = new Color(0.95f, 0.78f, 0.35f);
                var headH = Head * zoom;
                if (family == "connector")
                {
                    // Gold fingers out of the board's side.
                    var side = EdgeSide(n);
                    for (var y = r.y + 5 * zoom; y + 4 * zoom < r.yMax - 3 * zoom; y += 8 * zoom)
                        Fill(new Rect(side < 0 ? r.x - 9 * zoom : r.xMax, y, 9 * zoom, 4 * zoom), gold);
                }
                Rounded(r, body);
                if (Core.ColourHeaders)
                {
                    // Its kind, as the colour of its top.
                    var bar = Color.Lerp(colour, Color.black, 0.2f);
                    Rounded(new Rect(r.x, r.y, r.width, headH), bar);
                    Fill(new Rect(r.x, r.y + headH - Mathf.Min(6, headH / 2), r.width, Mathf.Min(6, headH / 2)), bar);
                }
                else Fill(new Rect(r.x + 6 * zoom, r.y + headH - 2 * zoom, r.width - 12 * zoom, 2 * zoom), colour);
                if (family == "ic" || family == "chip" || family == "timer")
                    Tinted(new Rect(r.center.x - 4 * zoom, r.y + 2 * zoom, 8 * zoom, 8 * zoom), circle, new Color(0, 0, 0, 0.35f));   // the dimple in an IC's end
                Tinted(new Rect(r.x + 6 * zoom, r.y + headH / 2 - 3 * zoom, 6 * zoom, 6 * zoom), circle, new Color(0, 0, 0, 0.45f));   // pin 1
                Border(r, family == "chip" ? new Color(gold.r, gold.g, gold.b, 0.6f) : family == "connector" ? new Color(gold.r, gold.g, gold.b, 0.35f) : new Color(1, 1, 1, 0.09f));
            }

            static void PartFace(Node n, Rect free, string family, Color colour)
            {
                if (free.height < 12 * zoom || free.width < 20 * zoom) return;
                switch (family)
                {
                    case "display":
                    {
                        // A small lit screen.
                        Rounded(free, new Color(colour.r * 0.35f, colour.g * 0.5f, colour.b * 0.6f, 1f));
                        for (var y = free.y + 3 * zoom; y < free.yMax - 2 * zoom; y += 4 * zoom) Fill(new Rect(free.x + 2 * zoom, y, free.width - 4 * zoom, 1), new Color(1, 1, 1, 0.07f));
                        Border(free, new Color(1, 1, 1, 0.16f));
                        break;
                    }
                    case "code":
                    {
                        // A processor's cap.
                        var side = Mathf.Min(free.width, free.height);
                        var cap = new Rect(free.center.x - side / 2, free.center.y - side / 2, side, side);
                        Rounded(cap, new Color(0.5f, 0.42f, 0.2f));
                        Rounded(new Rect(cap.x + 4 * zoom, cap.y + 4 * zoom, cap.width - 8 * zoom, cap.height - 8 * zoom), new Color(0.72f, 0.6f, 0.28f));
                        break;
                    }
                    case "chip":
                    {
                        // A row of little windows on what's packed inside.
                        var count = Mathf.Max(1, Mathf.FloorToInt(free.height / (12 * zoom)));
                        for (int i = 0; i < count; i++)
                            Fill(new Rect(free.x, free.y + i * 12 * zoom + 2 * zoom, free.width, 7 * zoom), new Color(colour.r, colour.g, colour.b, 0.45f));
                        break;
                    }
                    case "timer":
                    {
                        // A crystal can.
                        var can = new Rect(free.center.x - Mathf.Min(free.width, 70 * zoom) / 2, free.center.y - Mathf.Min(free.height, 16 * zoom) / 2, Mathf.Min(free.width, 70 * zoom), Mathf.Min(free.height, 16 * zoom));
                        Rounded(can, new Color(0.62f, 0.64f, 0.68f));
                        Fill(new Rect(can.x + 6 * zoom, can.y + 3 * zoom, can.width - 12 * zoom, 1), new Color(1, 1, 1, 0.5f));
                        break;
                    }
                    case "source":
                    {
                        // A sensor's round can.
                        var side = Mathf.Min(Mathf.Min(free.width, free.height), 40 * zoom);
                        var can = new Rect(free.center.x - side / 2, free.center.y - side / 2, side, side);
                        Tinted(can, circle, new Color(0.45f, 0.47f, 0.52f));
                        Tinted(new Rect(can.x + side * 0.25f, can.y + side * 0.25f, side * 0.5f, side * 0.5f), circle, Color.Lerp(colour, Color.black, 0.3f));
                        break;
                    }
                    case "ic":
                    {
                        // Laser-marked lines.
                        for (int i = 0; i < 2 && free.y + (4 + i * 6) * zoom < free.yMax; i++)
                            Fill(new Rect(free.x + 8 * zoom, free.y + (4 + i * 6) * zoom, free.width * (i == 0 ? 0.6f : 0.4f), 1.5f * zoom), new Color(1, 1, 1, 0.09f));
                        break;
                    }
                }
            }

            // ---- A setting made into a pin (right-click it): a wire can then set it while the circuit runs ----

            static readonly Dictionary<string, bool> canPin = new Dictionary<string, bool>();

            static HashSet<string> Pinned(Node n) =>
                new HashSet<string>((n.Settings.TryGetValue("pinned", out var p) ? p : "").Split(',').Select(x => x.Trim()).Where(x => x != ""));

            // Number settings only, and only where the node really reads the wire: a Lua-written node's settings all
            // reach its code as values; a built-in one is asked what it would compile to with the setting wired.
            static bool CanPin(NodeType t, string setting)
            {
                var key = t.Name + "\n" + setting;
                if (canPin.TryGetValue(key, out var known)) return known;
                var can = false;
                try
                {
                    var number = double.TryParse(t.Settings[setting], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);
                    if (number && ChoicesOf(t, setting) == null && !(t.Ins ?? new string[0]).Contains(setting) && !(t.File != null && IsChipFile(t.File)))
                    {
                        if (t.Source != null)
                            can = !(t.Declares != null && t.Declares.Values.Contains(setting)) && !t.Source.Contains("$" + setting);
                        else if (t.Code != null)
                        {
                            var probe = new Node { Id = 0, Type = t };
                            probe.Settings["pinned"] = setting;
                            var emit = new Emit { Node = probe, wiredFrom = new Dictionary<string, string> { { setting, "0.pinprobe" } } };
                            can = (t.Code(emit) ?? "").Contains("V[\"0.pinprobe\"]");
                        }
                    }
                }
                catch { can = false; }
                canPin[key] = can;
                return can;
            }

            static void TogglePin(Node n, string setting)
            {
                var pins = Pinned(n);
                if (!pins.Remove(setting)) pins.Add(setting);
                else graph.Wires.RemoveAll(w => w.toNode == n.Id && w.toPort == setting);   // its pin goes, and the wire with it
                if (pins.Count == 0) n.Settings.Remove("pinned");
                else n.Settings["pinned"] = string.Join(",", n.Type.Settings.Keys.Where(pins.Contains).ToArray());
                message = pins.Contains(setting) ? $"{setting} is a pin now: wire a value into it." : $"{setting} is a plain setting again.";
            }

            // ---- The settings panel (setting "TileNodes"): the picked node, opened, beside the canvas ----
            // On the canvas a node is a tile: its name and labelled pins, the same size whether picked or not. Its
            // settings, the values typed for unwired inputs and its help are here instead.

            const float PanelW = 310, PanelZoom = 1.15f;
            // Inside a program (a chip file) there is no board: the free node graph comes back, with the memory bar.
            static bool Tiles => Core.TileNodes && !IsChipFile(file);
            static bool inspecting;      // drawing the panel's copy of the node: open, with its fields
            static bool choiceInPanel;   // the open list belongs to the panel, so it's drawn over the panel
            static float choiceZoom = 1f;

            static void DrawPanel(Rect strip)
            {
                if (Event.current.type == EventType.Repaint)
                {
                    Fill(strip, new Color(0.085f, 0.09f, 0.1f, 1f));
                    Fill(new Rect(strip.x, strip.y, 1, strip.height), new Color(1, 1, 1, 0.1f));
                }
                GUI.Label(new Rect(strip.x + 14, strip.y + 8, strip.width - 24, 16), "INSPECTOR", menuHeader);
                if (picked.Count > 1)
                {
                    float x = strip.x + 14, w = strip.width - 28, y = strip.y + 34;
                    GUI.Label(new Rect(x, y, w, 18), $"{picked.Count} PARTS PICKED", menuHeader);
                    y += 26;
                    const string many = "Drag one to move them all.\nCtrl+C copies them, Ctrl+D makes a second set, Ctrl+G puts a comment box around them, Delete removes them.\nPick one alone to see its settings.";
                    var manyH = menuHelp.CalcHeight(new GUIContent(many), w);
                    GUI.Label(new Rect(x, y, w, manyH), many, menuHelp);
                    PackBlock(new Rect(x, y + manyH + 16, w, 70));
                    return;
                }
                if (selected < 0 || !graph.Nodes.TryGetValue(selected, out var n))
                {
                    GUI.Label(new Rect(strip.x + 14, strip.y + 34, strip.width - 28, 60), "Click a part to see what it is and change its settings here.", menuHelp);
                    return;
                }
                var z = zoom;
                inspecting = true;
                zoom = PanelZoom; MakeStyles();
                try { DrawInspector(n, strip); }
                finally { inspecting = false; zoom = z; MakeStyles(); }
            }

            // Packing the picked parts into a program: a name and a button (it was a row under the board).
            static void PackBlock(Rect r)
            {
                GUI.Label(new Rect(r.x, r.y, r.width, 16), picked.Count == 1 ? "PACK THIS PART INTO A PROGRAM" : $"PACK THESE {picked.Count} PARTS INTO A PROGRAM", menuHeader);
                GUI.Label(new Rect(r.x, r.y + 22, 40, 20), "Name", GUI.skin.label);
                chipName = GUI.TextField(new Rect(r.x + 44, r.y + 22, r.width - 44, 22), chipName);
                if (GUI.Button(new Rect(r.x + 44, r.y + 50, 130, 24), "Make program")) MakeChip();
            }

            // ---- The inspector (2026-11-15, the user: "more of a godot-like inspector") ----
            // The picked part as a list of properties: what it is and its help at the top, then folding sections
            // (Inputs, Settings, Outputs), a row to a property with its name on the left and its value on the
            // right. A filter narrows the rows. On a settings row: the name shows it on the part's face (bright
            // while it does), the ring puts a changed setting back to what it starts as, the square makes a
            // number setting a pin a wire can set.

            static float insScroll, insHeight;
            static int insNode = -1;
            static string insFilter = "";
            static readonly HashSet<string> insFolded = new HashSet<string>();
            static bool insAlt;

            static bool InsSection(ref float y, float w, string name, int count)
            {
                var r = new Rect(0, y + 4, w, Row * zoom);
                var folded = insFolded.Contains(name);
                if (Event.current.type == EventType.Repaint) Fill(r, new Color(1, 1, 1, 0.07f));
                if (GUI.Button(new Rect(r.x + 10, r.y, r.width - 10, r.height), (folded ? ">  " : "v  ") + name.ToUpperInvariant() + "   " + count, dim))
                {
                    if (!insFolded.Remove(name)) insFolded.Add(name);
                }
                y += Row * zoom + 8;
                insAlt = false;
                return !folded;
            }

            static Rect InsRow(ref float y, float w)
            {
                var r = new Rect(0, y, w, Row * zoom);
                if (Event.current.type == EventType.Repaint)
                {
                    if (r.Contains(Event.current.mousePosition)) Fill(r, new Color(1, 1, 1, 0.06f));
                    else if (insAlt) Fill(r, new Color(1, 1, 1, 0.025f));
                }
                insAlt = !insAlt;
                y += Row * zoom;
                return r;
            }

            static void DrawInspector(Node n, Rect strip)
            {
                if (insNode != n.Id) { insNode = n.Id; insScroll = 0; }
                var e = Event.current;
                float x = strip.x + 12, w = strip.width - 24;

                // What it is.
                var y = strip.y + 30;
                if (e.type == EventType.Repaint) Fill(new Rect(x, y + 1, 4, 34), Header(n.Type));
                GUI.Label(new Rect(x + 10, y, w - 70, 18), n.Type.Shown.ToUpperInvariant(), label);
                GUI.Label(new Rect(strip.xMax - 74, y, 36, 18), "U" + n.Id, idStyle);
                if (GUI.Button(new Rect(strip.xMax - 34, y, 20, 18), "×", close)) pendingDelete = n.Id;
                var program = n.Type.File != null && IsChipFile(n.Type.File);
                var kind = program ? "program" : n.Type.File != null ? "written in Lua" : "built in";
                GUI.Label(new Rect(x + 10, y + 18, w - 10, 16), string.IsNullOrEmpty(n.Type.Category) ? kind : kind + "  ·  " + n.Type.Category, dim);
                y += 42;
                var helpH = menuHelp.CalcHeight(new GUIContent(n.Type.Help), w);
                GUI.Label(new Rect(x, y, w, helpH), n.Type.Help, menuHelp);
                y += helpH + 8;
                GUI.Label(new Rect(x, y, 40, 20), "Filter", dim);
                insFilter = GUI.TextField(new Rect(x + 44, y + 1, w - 44, 18), insFilter, field);
                if (e.type == EventType.Repaint) Border(new Rect(x + 44, y + 1, w - 44, 18), new Color(1, 1, 1, 0.22f));   // the field's own look has no edge
                y += 26;

                var body = new Rect(strip.x, y, strip.width, strip.yMax - y - 4);
                if (e.type == EventType.ScrollWheel && body.Contains(e.mousePosition)) { insScroll += e.delta.y * 18; e.Use(); }
                insScroll = Mathf.Clamp(insScroll, 0, Mathf.Max(0, insHeight - body.height));
                bool Match(string name) => insFilter == "" || name.IndexOf(insFilter, StringComparison.OrdinalIgnoreCase) >= 0;
                var rowH = Row * zoom;
                var nameW = Mathf.Round(strip.width * 0.4f);
                GUI.BeginGroup(body);
                var cy = -insScroll;
                var W = body.width;

                void Name(Rect r, string name, string portKind, GUIStyle style)
                {
                    GUI.Label(new Rect(14, r.y, nameW - 14, rowH), name, style);
                    if (portKind == null) return;
                    var text = KindTag(portKind);
                    tag.normal.textColor = KindColour(portKind);
                    var tagW = tag.CalcSize(new GUIContent(text)).x;
                    GUI.Label(new Rect(nameW - tagW - 2, r.y, tagW + 2, rowH), text, tag);
                }
                string DocOf(string name, string fallback) => n.Type.Docs.TryGetValue(name, out var doc) && doc != "" ? $"{name}: {doc}" : $"{name}: {fallback}";

                // Inputs: what feeds each, or the value typed for one with no wire.
                var ins = n.Ins.Where(Match).ToArray();
                if (ins.Length > 0 && InsSection(ref cy, W, "Inputs", ins.Length))
                    foreach (var p in ins)
                    {
                        var r = InsRow(ref cy, W);
                        Name(r, p, PortKind(n, p), label);
                        if (r.Contains(e.mousePosition)) hoverDoc = DocOf(p, "an input of " + n.Type.Shown);
                        var box = new Rect(nameW + 6, r.y + 3 * zoom, W - nameW - 20, rowH - 6 * zoom);
                        var from = graph.Wires.Where(wire => wire.toNode == n.Id && wire.toPort == p).ToList();
                        if (from.Count > 0)
                        {
                            var text = from.Count > 1 ? from.Count + " wires" : $"U{from[0].fromNode} {from[0].fromPort}";
                            if (from.Count == 1 && Live(from[0].fromNode, from[0].fromPort, out var v)) text += "  =  " + Show(v);
                            GUI.Label(box, text, liveText);
                            continue;
                        }
                        n.Settings.TryGetValue(p, out var typedBefore);
                        var typed = GUI.TextField(box, typedBefore ?? "", field);
                        if (e.type == EventType.Repaint) Border(box, new Color(1, 1, 1, 0.22f));
                        if (typed != (typedBefore ?? "")) { if (typed == "") n.Settings.Remove(p); else n.Settings[p] = typed; }
                        if (string.IsNullOrEmpty(typed) && e.type == EventType.Repaint)
                            GUI.Label(new Rect(box.x + 4 * zoom, box.y, box.width, box.height), Default(n.Type, p), hint);
                    }

                // Settings.
                var settings = Settings(n.Type).Where(Match).ToList();
                if (settings.Count > 0 && InsSection(ref cy, W, "Settings", settings.Count))
                    foreach (var s in settings)
                    {
                        var r = InsRow(ref cy, W);
                        var onFace = Face(n).Any(f => f.key == s);
                        var canPin = CanPin(n.Type, s);
                        var isPin = canPin && Pinned(n).Contains(s);
                        var starts = n.Type.Settings[s];
                        var value = n.Settings.TryGetValue(s, out var set) ? set : starts;
                        var changed = value != starts;
                        Name(r, s, null, onFace ? label : dim);
                        var nameRect = new Rect(0, r.y, nameW, rowH);
                        if (nameRect.Contains(e.mousePosition))
                            hoverDoc = DocOf(s, "a setting of " + n.Type.Shown) + (onFace ? "  Click: take it off the part's face." : "  Click: show it on the part's face.");
                        if (e.type == EventType.MouseDown && e.button == 0 && nameRect.Contains(e.mousePosition)) { ToggleShown(n, s); e.Use(); }

                        // The row's right end: back to how it starts, and (a number) a pin.
                        var mark = rowH - 10 * zoom;
                        var right = W - 14;
                        var revert = new Rect(right - mark, r.y + 5 * zoom, mark, mark);
                        if (changed)
                        {
                            if (e.type == EventType.Repaint) Tinted(revert, ring, new Color(1f, 0.78f, 0.3f));
                            if (revert.Contains(e.mousePosition)) hoverDoc = $"{s}: back to what it starts as ({(starts == "" ? "empty" : starts)}).";
                            if (GUI.Button(revert, GUIContent.none, GUIStyle.none)) { n.Settings.Remove(s); value = starts; }
                        }
                        right -= mark + 4;
                        if (canPin)
                        {
                            var pin = new Rect(right - mark, r.y + 5 * zoom, mark, mark);
                            if (e.type == EventType.Repaint)
                            {
                                if (isPin) Fill(pin, KindColour("number")); else Border(pin, new Color(1, 1, 1, 0.3f));
                            }
                            if (pin.Contains(e.mousePosition)) hoverDoc = isPin ? $"{s} is a pin: a wire sets it. Click: back to a plain setting." : $"{s}: click to make it a pin, so a wire can set it.";
                            if (GUI.Button(pin, GUIContent.none, GUIStyle.none)) TogglePin(n, s);
                            right -= mark + 4;
                        }

                        var box = new Rect(nameW + 6, r.y + 3 * zoom, right - nameW - 6, rowH - 6 * zoom);
                        Rect Popup(float minWidth) => new Rect(body.x + box.x, body.y + box.yMax + 2, Mathf.Max(box.width, minWidth), 0);
                        var choices = ChoicesOf(n, s);
                        // A link in or link out's index: typed, with a list of what each number is linked to once
                        // the circuit runs on a computer.
                        if (choices == null && s == "index" && runner != null && (n.Type.Name == "input" || n.Type.Name == "output"))
                        {
                            var pick = new Rect(box.xMax - 18 * zoom, box.y, 18 * zoom, box.height);
                            box.width -= 20 * zoom;
                            if (GUI.Button(pick, "▾", choiceButton))
                            {
                                var links = Lua.LinkList(runner, n.Type.Name == "output");
                                if (links.Count == 0) links.Add(null);
                                choiceNode = n; choiceKey = s; choiceSeveral = true;
                                choiceZoom = zoom; choiceInPanel = true;
                                choiceValues = links.Select((link, k) => (k + 1).ToString()).ToArray();
                                choiceItems = links.Select((link, k) => $"{k + 1}: {link ?? (links.Count == 1 && runner.Inputs.Count + runner.Outputs.Count == 0 ? "nothing linked yet" : "empty")}").ToArray();
                                choiceAt = new Rect(body.x + 12, body.y + box.yMax + 2, W - 24, 0);
                            }
                        }
                        if (choices == null)
                        {
                            var typed = GUI.TextField(box, value, field);
                            if (typed != value) n.Settings[s] = typed;
                        }
                        else if (choices.Length == 2 && choices[0] == "0" && choices[1] == "1")
                        {
                            var on = value == "1";
                            if (GUI.Button(box, on ? "  on" : "  off", choiceButton)) n.Settings[s] = on ? "0" : "1";
                            if (e.type == EventType.Repaint)
                                Tinted(new Rect(box.xMax - box.height, box.y + 2 * zoom, box.height - 4 * zoom, box.height - 4 * zoom), on ? circle : ring, on ? new Color(0.45f, 1f, 0.6f) : new Color(1, 1, 1, 0.35f));
                        }
                        else
                        {
                            var swatch = IsColour(s);
                            var several = n.Type.Multi != null && n.Type.Multi.Contains(s);
                            var count = several ? value.Split(',').Count(part => part.Trim() != "" && part.Trim() != "none") : 1;
                            if (GUI.Button(box, (swatch ? "     " : "") + (count > 2 ? count + " picked" : value) + "  ▾", choiceButton))
                            {
                                choiceNode = n; choiceKey = s; choiceItems = choices; choiceValues = null; choiceSeveral = several;
                                choiceZoom = zoom; choiceInPanel = true;
                                choiceAt = Popup(120 * zoom);
                            }
                            if (swatch && e.type == EventType.Repaint && SwatchColour(value, out var sc))
                                Fill(new Rect(box.x + 4 * zoom, box.y + 3 * zoom, 12 * zoom, box.height - 6 * zoom), sc);
                        }
                        if (e.type == EventType.Repaint) Border(box, new Color(1, 1, 1, 0.22f));
                    }

                // Outputs: what each gives now, and how many wires leave it.
                var outs = n.Outs.Where(Match).ToArray();
                if (outs.Length > 0 && InsSection(ref cy, W, "Outputs", outs.Length))
                    foreach (var p in outs)
                    {
                        var r = InsRow(ref cy, W);
                        Name(r, p, PortKind(n, p), label);
                        if (r.Contains(e.mousePosition)) hoverDoc = DocOf(p, "an output of " + n.Type.Shown);
                        var wires = graph.Wires.Count(wire => wire.fromNode == n.Id && wire.fromPort == p);
                        var text = (Live(n.Id, p, out var v) ? Show(v) : "-") + (wires == 0 ? "   no wire" : wires == 1 ? "   1 wire" : $"   {wires} wires");
                        GUI.Label(new Rect(nameW + 6, r.y, W - nameW - 20, rowH), text, liveText);
                    }

                if (notes.TryGetValue(n, out var note))
                {
                    cy += 8;
                    var noteH = menuHelp.CalcHeight(new GUIContent(note.text), W - 28);
                    GUI.Label(new Rect(14, cy, W - 28, noteH), (note.warn ? "! " : "") + note.text, note.warn ? warnText : noteText);
                    cy += noteH;
                }
                // A program: into its logic, or back to the parts it was made from.
                if (program)
                {
                    cy += 14;
                    GUI.Label(new Rect(14, cy, W - 28, 16), "THIS PROGRAM", menuHeader);
                    cy += 22;
                    GUI.Label(new Rect(14, cy, W - 28, 18), "Its logic: double-click its name.", dim);
                    cy += 22;
                    if (GUI.Button(new Rect(14, cy, 110, 24), new GUIContent("Unpack", "Puts the parts inside it back on the board in its place. The program itself stays in the add menu."), GUI.skin.button)) unpack = n.Id;
                    cy += 30;
                }
                cy += 14;
                PackBlock(new Rect(14, cy, W - 28, 76));
                cy += 80;
                insHeight = cy + insScroll + 12;
                GUI.EndGroup();
            }

            // ---- The monitor preview: what the running graph draws, in the canvas's corner ----
            // Display nodes show as outlines on it; drag one to move it (its x and y), and the graph saves when you let
            // go, so the monitor shows it there a moment later.

            static bool showPreview = true;
            static Rect previewRect, previewPicture;
            static Monitors.Display previewDisplay;
            static Node placing;
            static Vector2 placeStart, placeFrom;
            const float PreviewTitle = 22, SnapUnits = 10;
            // The preview's two sizes: a corner thumbnail, and the layout view, as big as the canvas allows, with a
            // snap grid for placing a HUD's elements. The title's button switches between them.
            static bool previewBig;
            static float previewWide = 250;
            static float PreviewW => previewBig ? previewWide : 250;
            static bool sizing;            // the drag on the preview is resizing the element, not moving it
            static Vector2 sizeFrom;       // its w and h (or r, r) when the resize began
            static float SnapUnit(float v) => previewBig && !Event.current.alt ? Mathf.Round(v / SnapUnits) * SnapUnits : Mathf.Round(v);
            static Rect PreviewButton => new Rect(previewRect.xMax - 78, previewRect.y + 2, 74, PreviewTitle - 4);
            static bool CanSize(Node n) => n.Type.Settings.ContainsKey("w") || n.Type.Settings.ContainsKey("r");
            static Rect SizeGrip(Rect r) => new Rect(r.xMax - 7, r.yMax - 7, 12, 12);
            static Vector2 previewMoved;   // how far the panel has been dragged from its corner
            // The board's label sits in the same corner: it steps left while the preview is there.
            static float BesidePreview(Rect view) => previewRect != Rect.zero && previewRect.y < 34 && previewRect.xMax > view.width - 60 ? view.width - previewRect.x : 0;

            static bool DrawsOnScreen(Node n) => n.Type.Category == "Display" && n.Type.Name != "screen";

            // The screen the preview shows: the selected Display node's, else the first.
            static string PreviewScreen()
            {
                if (selected >= 0 && graph.Nodes.TryGetValue(selected, out var n) && n.Type.Settings.ContainsKey("screen")) return SettingOf(n, "screen");
                return "1";
            }

            static Monitors.Display PreviewDisplay()
            {
                if (!showPreview || runner == null || !graph.Nodes.Values.Any(DrawsOnScreen)) return null;
                var which = PreviewScreen();
                var key = double.TryParse(which, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
                    ? MoonSharp.Interpreter.DynValue.NewNumber(number) : MoonSharp.Interpreter.DynValue.NewString(which);
                try { return Monitors.Get(runner, key); } catch { return null; }
            }

            // Where a Display node draws, in the monitor's canvas units, worked out from its settings.
            static Rect? PlaceBox(Node n, float screenW)
            {
                var s = n.Type.Settings;
                if (!s.ContainsKey("x") && !s.ContainsKey("y")) return null;
                float F(string k, float def) => float.TryParse(SettingOf(n, k), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : def;
                float x = F("x", 0), y = F("y", 0);
                if (n.Type.Name == "alert") return new Rect(0, y, screenW, F("height", 22));
                if (s.ContainsKey("r")) { var r = F("r", 40); return new Rect(x - r, y - r, r * 2, r * 2); }
                if (s.ContainsKey("w")) return new Rect(x, y, F("w", 200), s.ContainsKey("h") ? F("h", 80) : 24);
                if (n.Type.Name == "readout" || n.Type.Name == "label")
                {
                    var size = F("size", 14);
                    var w = Mathf.Max(20, SettingOf(n, "text").Replace("{v}", "000").Length * size * 0.6f);
                    var align = SettingOf(n, "align");
                    return new Rect(align == "center" ? x - w / 2 : align == "right" ? x - w : x, y, w, size * 1.2f);
                }
                return new Rect(x, y, 40, 20);
            }

            static Rect ToPicture(Rect box, Monitors.Display d) => new Rect(
                previewPicture.x + box.x / d.Width * previewPicture.width, previewPicture.y + box.y / d.Height * previewPicture.height,
                box.width / d.Width * previewPicture.width, box.height / d.Height * previewPicture.height);

            // The Display node under a point on the preview: the smallest box there, so a meter wins over its panel.
            static Node PlacedAt(Vector2 m)
            {
                var d = previewDisplay;
                if (d == null || !previewPicture.Contains(m)) return null;
                var screen = PreviewScreen();
                return graph.Nodes.Values.Where(n => DrawsOnScreen(n) && SettingOf(n, "screen") == screen)
                    .Select(n => (n, box: PlaceBox(n, d.Width))).Where(p => p.box.HasValue && ToPicture(p.box.Value, d).Contains(m))
                    .OrderBy(p => p.box.Value.width * p.box.Value.height).Select(p => p.n).FirstOrDefault();
            }

            static void DrawPreview(Rect view)
            {
                // During Layout the canvas has no real size yet: a place worked out then would be what the next
                // mouse press is tested against, and it would never land on the panel.
                if (Event.current.type == EventType.Layout) return;
                previewDisplay = PreviewDisplay();
                if (previewDisplay == null) { previewRect = Rect.zero; return; }
                var d = previewDisplay;
                var aspect = d.Width > 0 && d.Height > 0 ? (float)d.Height / d.Width : 1f;
                previewWide = Mathf.Max(250, Mathf.Min(view.width - 20, (view.height - PreviewTitle - 28) / aspect + 8));
                var panelH = PreviewTitle + (PreviewW - 8) * aspect + 8;
                // In the corner until it's dragged somewhere else by its title; never off the canvas.
                previewRect = new Rect(Mathf.Clamp(view.width - PreviewW - 10 + previewMoved.x, 0, Mathf.Max(0, view.width - PreviewW)),
                    Mathf.Clamp(10 + previewMoved.y, 0, Mathf.Max(0, view.height - panelH)), PreviewW, panelH);
                previewPicture = new Rect(previewRect.x + 4, previewRect.y + PreviewTitle, PreviewW - 8, (PreviewW - 8) * aspect);
                if (Event.current.type != EventType.Repaint) return;
                Rounded(new Rect(previewRect.x + 3, previewRect.y + 5, previewRect.width, previewRect.height), new Color(0, 0, 0, 0.5f));
                Rounded(previewRect, new Color(0.12f, 0.13f, 0.155f, 1f));
                GUI.Label(new Rect(previewRect.x + 8, previewRect.y + 2, PreviewW - 96, PreviewTitle - 2),
                    previewBig ? $"MONITOR {PreviewScreen()}  ·  LAYOUT  ·  drag to move, corner to resize, snaps to {SnapUnits:0} (hold Alt for free)" : $"MONITOR {PreviewScreen()}  ·  drag title to move", menuHeader);
                Border(PreviewButton, new Color(1, 1, 1, 0.25f));
                GUI.Label(new Rect(PreviewButton.x + 6, PreviewButton.y - 1, PreviewButton.width - 8, PreviewButton.height), previewBig ? "SMALLER" : "LAYOUT", menuHeader);
                Fill(previewPicture, Color.black);
                // A monitor shows its finished picture; a surface another mod draws (a Display Decal) only has the drawing.
                var picture = d.External ? d.Draw : d.Shown;
                if (picture != null) GUI.DrawTexture(previewPicture, picture, ScaleMode.StretchToFill, false);
                else GUI.Label(previewPicture, "  nothing drawn yet", hint);
                if (previewBig && d.Width > 0)
                {
                    // The snap grid, in the monitor's own units; every fifth line and the centre lines stand out.
                    var step = previewPicture.width / d.Width * SnapUnits;
                    for (int i = 1; i * SnapUnits < d.Width; i++)
                        Fill(new Rect(previewPicture.x + i * step, previewPicture.y, 1, previewPicture.height), new Color(1, 1, 1, i % 5 == 0 ? 0.11f : 0.045f));
                    for (int i = 1; i * SnapUnits < d.Height; i++)
                        Fill(new Rect(previewPicture.x, previewPicture.y + i * step, previewPicture.width, 1), new Color(1, 1, 1, i % 5 == 0 ? 0.11f : 0.045f));
                    Fill(new Rect(previewPicture.center.x, previewPicture.y, 1, previewPicture.height), new Color(0.4f, 0.9f, 1f, 0.22f));
                    Fill(new Rect(previewPicture.x, previewPicture.center.y, previewPicture.width, 1), new Color(0.4f, 0.9f, 1f, 0.22f));
                }
                var hot = drag == Drag.Place ? placing : PlacedAt(Event.current.mousePosition);
                var screen = PreviewScreen();
                foreach (var n in graph.Nodes.Values.Where(x => DrawsOnScreen(x) && SettingOf(x, "screen") == screen))
                {
                    var box = PlaceBox(n, d.Width);
                    if (!box.HasValue) continue;
                    var r = ToPicture(box.Value, d);
                    var lit = n == hot || picked.Contains(n.Id);
                    Border(r, lit ? new Color(1f, 0.78f, 0.3f, 0.95f) : new Color(1, 1, 1, 0.18f));
                    if (lit) GUI.Label(new Rect(r.x + 2, r.yMax, 240, 14), $"{n.Type.Shown} #{n.Id}   x {SettingOf(n, "x")}  y {SettingOf(n, "y")}", menuHeader);
                    if (lit && previewBig && CanSize(n)) Fill(new Rect(r.xMax - 4, r.yMax - 4, 7, 7), new Color(1f, 0.78f, 0.3f, 0.95f));
                }
            }

            // Mouse on the preview: press on an outline to pick that node and start moving it.
            static bool PreviewMouseDown(Vector2 m)
            {
                if (previewRect == Rect.zero || !previewRect.Contains(m)) return false;
                if (PreviewButton.Contains(m))
                {
                    previewBig = !previewBig;
                    previewMoved = Vector2.zero;
                    message = previewBig ? "Layout: drag an element to move it, its corner to resize it. It snaps to the grid; hold Alt to place it freely." : "";
                    return true;
                }
                sizing = false;
                var d = previewDisplay;
                // A picked element's corner: resize it. (Tested before what's under the mouse, since the corner pokes out.)
                var grip = !previewBig || d == null ? null : graph.Nodes.Values.FirstOrDefault(x => picked.Contains(x.Id) && DrawsOnScreen(x) && CanSize(x) &&
                    PlaceBox(x, d.Width) is Rect gb && SizeGrip(ToPicture(gb, d)).Contains(m));
                if (grip != null)
                {
                    float F(string k) => float.TryParse(SettingOf(grip, k), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
                    placing = grip; placeStart = m; sizing = true;
                    sizeFrom = grip.Type.Settings.ContainsKey("r") ? new Vector2(F("r"), F("r")) : new Vector2(F("w"), grip.Type.Settings.ContainsKey("h") ? F("h") : 0);
                    drag = Drag.Place;
                    GUIUtility.keyboardControl = 0;
                    return true;
                }
                var n = PlacedAt(m);
                if (n != null)
                {
                    picked.Clear();
                    picked.Add(n.Id);
                    selected = n.Id;
                    placing = n;
                    placeStart = m;
                    float.TryParse(SettingOf(n, "x"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out placeFrom.x);
                    float.TryParse(SettingOf(n, "y"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out placeFrom.y);
                    drag = Drag.Place;
                    GUIUtility.keyboardControl = 0;
                }
                else if (m.y < previewRect.y + PreviewTitle) drag = Drag.Panel;
                return true;
            }

            static void PreviewMouseDrag(Vector2 m)
            {
                var d = previewDisplay;
                if (placing == null || d == null || previewPicture.width <= 0) return;
                var units = (m - placeStart) / previewPicture.width * d.Width;
                string Round(float v) => SnapUnit(v).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (sizing)
                {
                    if (placing.Type.Settings.ContainsKey("r")) placing.Settings["r"] = Round(Mathf.Clamp(sizeFrom.x + Mathf.Max(units.x, units.y), 5, d.Width));
                    else
                    {
                        placing.Settings["w"] = Round(Mathf.Clamp(sizeFrom.x + units.x, 10, d.Width));
                        if (placing.Type.Settings.ContainsKey("h")) placing.Settings["h"] = Round(Mathf.Clamp(sizeFrom.y + units.y, 10, d.Height));
                    }
                    return;
                }
                if (placing.Type.Name != "alert") placing.Settings["x"] = Round(Mathf.Clamp(placeFrom.x + units.x, -20, d.Width + 20));
                placing.Settings["y"] = Round(Mathf.Clamp(placeFrom.y + units.y, -20, d.Height + 20));
            }

            static void PreviewMouseUp()
            {
                if (placing != null && Dirty && runner != null)
                {
                    Save();
                    message = sizing ? $"Resized {placing.Type.Shown}, and saved." : $"Moved {placing.Type.Shown} to x={SettingOf(placing, "x")} y={SettingOf(placing, "y")}, and saved.";
                }
                placing = null;
                sizing = false;
            }

            // ---- Settings with fixed choices: a list, an on/off flip, or a colour palette ----

            static Node choiceNode;
            static string choiceKey;
            static string[] choiceItems;
            static string[] choiceValues;   // what a pick sets when it isn't the item's own text (the index picker)
            static bool choiceSeveral;      // the setting holds several picks ("a,b,c"): a pick ticks one on or off
            const int ChoiceRows = 12;      // a longer list runs on into more columns
            static Rect choiceAt;
            static string hoverDoc;   // what the mouse is over (a setting's name, a port), shown under the canvas

            static readonly string[] Palette = { "theme", "green", "amber", "red", "blue", "cyan", "white", "grey", "dim", "black" };
            static bool IsColour(string setting) => setting == "color" || setting == "colour" || setting == "background";

            // A part's first tick list (the helm's values, the ship's readings), opened at the mouse: right-click the
            // part. Picks it too, so the settings panel shows its other lists. False: it has no such list.
            static bool OpenPicks(Node n, Vector2 at)
            {
                var key = n.Type.Multi == null ? null : n.Type.Settings.Keys.FirstOrDefault(k => n.Type.Multi.Contains(k) && ChoicesOf(n, k) != null);
                if (key == null) return false;
                selected = n.Id;
                picked.Clear();
                picked.Add(n.Id);
                choiceNode = n; choiceKey = key; choiceItems = ChoicesOf(n, key); choiceValues = null; choiceSeveral = true;
                choiceZoom = zoom; choiceInPanel = false;
                choiceAt = new Rect(at.x, at.y, 130 * zoom, 0);
                message = $"Tick what {n.Type.Shown} should have as pins. Its other settings are in the panel.";
                return true;
            }

            // A part's list for one setting. An unbundle part on a machine's bundle lists what that machine really
            // has: the device connector's link, read from the computer running the circuit.
            static string[] ChoicesOf(Node n, string setting)
            {
                if (n.Type.Name == "unbundle" && setting == "values" && DeviceChoices(n) is string[] has) return has;
                if ((n.Type.Name == "stock" || n.Type.Name == "request") && setting == "item")
                {
                    try { var kinds = Machines.KindNames(runner); if (kinds.Length > 0) return kinds; } catch { }
                }
                if (n.Type.Name == "build order" && setting == "item")
                {
                    try { var names = Machines.SchematicNames(); if (names.Length > 0) return names; } catch { }
                }
                // A computer's own clips and poses (its Anim tab), for the parts that play them.
                if (n.Type.Name == "clip" || n.Type.Name == "pose" || n.Type.Name == "walk")
                {
                    try
                    {
                        var computer = runner ?? Lua.Attached;
                        string[] names = null;
                        var none = false;
                        if (n.Type.Name == "clip" && setting == "clip") names = Anim.Names(computer, true, false);
                        else if (n.Type.Name == "pose" && (setting == "pose" || setting == "back")) { names = Anim.Names(computer, false, true); none = setting == "back"; }
                        else if (n.Type.Name == "walk" && System.Array.IndexOf(new[] { "walk", "idle", "run", "turn", "fall", "land" }, setting) >= 0) { names = Anim.Names(computer, true, true); none = setting != "walk"; }
                        if (names != null && none) return new[] { "none" }.Concat(names).ToArray();
                        if (names != null && names.Length > 0) return names;
                    }
                    catch { }
                }
                // A memory chip's apps: the other programs. On the board (no memory unit) there is nothing to tick.
                if (setting == "apps" && n.Type.File != null && IsChipFile(n.Type.File) && n.Type.Multi != null && n.Type.Multi.Contains("apps"))
                    return InUnit(n, out _, out _, out _)
                        ? new[] { "none" }.Concat(Types.Values.Where(t => t != n.Type && t.File != null && IsChipFile(t.File)).Select(t => t.Name).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)).ToArray()
                        : new[] { "none" };
                // A shared part reads a name some program gives with a share part: the names any program shares.
                if (n.Type.Name == "shared" && setting == "name")
                {
                    var names = Types.Values.Where(t => t.File != null && IsChipFile(t.File)).Select(t => Inside(t.File)).Where(g => g != null)
                        .Concat(new[] { graph }.Where(g => g != null))
                        .SelectMany(g => g.Nodes.Values.Where(x => x.Type.Name == "share").Select(x => SettingOf(x, "name")))
                        .Where(x => x != "").Distinct().OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
                    if (names.Length > 0) return names;
                }
                return ChoicesOf(n.Type, setting);
            }

            static string[] DeviceChoices(Node n)
            {
                Node device = null;
                var at = n;
                for (int hop = 0; hop < 16 && device == null; hop++)
                {
                    Node from = null;
                    foreach (var w in graph.Wires)
                        if (w.toNode == at.Id && w.toPort == "bundle" && graph.Nodes.TryGetValue(w.fromNode, out var found)) { from = found; break; }
                    if (from == null) return null;
                    if (from.Type.Name == "device") device = from;
                    else if (from.Type.Name == "unbundle" || from.Type.Name == "bundle") at = from;
                    else return null;
                }
                if (device == null) return null;
                var names = new List<string> { "linked", "running", "state" };
                try
                {
                    if (runner != null && int.TryParse(SettingOf(device, "link"), out var link) && link >= 1 && link <= runner.Inputs.Count)
                    {
                        // an assembler also says what it is doing
                        if (Machines.Assembler(runner.Inputs[link - 1], out _)) names.AddRange(new[] { "building", "waiting", "idle", "queued" });
                    }
                    if (runner != null && int.TryParse(SettingOf(device, "link"), out link) && link >= 1 && link <= runner.Inputs.Count)
                        foreach (var name in Lua.Names(runner.Inputs[link - 1]))
                        {
                            var clean = System.Text.RegularExpressions.Regex.Replace(name.ToLowerInvariant(), @"[^\w]", "_");
                            if (!names.Contains(clean)) names.Add(clean);
                        }
                }
                catch { }
                return names.ToArray();
            }

            static string[] ChoicesOf(NodeType t, string setting)
            {
                if (t.Choices != null && t.Choices.TryGetValue(setting, out var list)) return list;
                if (IsColour(setting) && t.Source != null) return setting == "background" ? new[] { "none" }.Concat(Palette.Skip(1)).ToArray() : Palette;
                return null;
            }

            // The colour names the displays know (Monitors.cs), roughly, for the swatches; #rrggbb too.
            static bool SwatchColour(string name, out Color c)
            {
                switch (name)
                {
                    case "green": c = new Color(0.26f, 1f, 0.55f); return true;
                    case "amber": c = new Color(1f, 0.69f, 0.23f); return true;
                    case "red": c = new Color(1f, 0.3f, 0.35f); return true;
                    case "blue": c = new Color(0.3f, 0.55f, 1f); return true;
                    case "cyan": c = new Color(0.26f, 1f, 0.91f); return true;
                    case "white": c = Color.white; return true;
                    case "grey": c = new Color(0.55f, 0.55f, 0.58f); return true;
                    case "dim": c = new Color(0.2f, 0.25f, 0.22f); return true;
                    case "black": c = Color.black; return true;
                }
                return ColorUtility.TryParseHtmlString(name ?? "", out c);
            }

            static Rect ChoiceRect() => new Rect(choiceAt.x, choiceAt.y, choiceAt.width * Mathf.CeilToInt(choiceItems.Length / (float)ChoiceRows),
                Mathf.Min(choiceItems.Length, ChoiceRows) * (Row * choiceZoom) + 6);

            // The open list, drawn over everything on the canvas; a pick sets the setting.
            // Drawn at the size it was opened at: the panel's own, when the panel opened it.
            static void DrawChoices()
            {
                if (choiceNode == null) return;
                var z = zoom;
                zoom = choiceZoom; MakeStyles();
                try { DrawChoiceList(); }
                finally { zoom = z; MakeStyles(); }
            }

            static void DrawChoiceList()
            {
                if (choiceNode == null) return;
                if (!graph.Nodes.ContainsValue(choiceNode)) { choiceNode = null; return; }
                var box = ChoiceRect();
                if (Event.current.type == EventType.Repaint)
                {
                    Rounded(new Rect(box.x + 2, box.y + 4, box.width, box.height), new Color(0, 0, 0, 0.5f));
                    Rounded(box, new Color(0.12f, 0.13f, 0.155f, 1f));
                    Border(box, new Color(1, 1, 1, 0.15f));
                }
                var rowH = Row * zoom;
                var current = SettingOf(choiceNode, choiceKey);
                var ticked = choiceSeveral ? current.Split(',').Select(v => v.Trim()).Where(v => v != "" && v != "none").ToList() : null;
                for (int i = 0; i < choiceItems.Length; i++)
                {
                    var row = new Rect(box.x + 3 + (i / ChoiceRows) * choiceAt.width, box.y + 3 + (i % ChoiceRows) * rowH, choiceAt.width - 6, rowH);
                    var item = choiceItems[i];
                    if (Event.current.type == EventType.Repaint)
                    {
                        if (row.Contains(Event.current.mousePosition)) Rounded(row, new Color(1, 1, 1, 0.1f));
                        else if (ticked != null ? ticked.Contains(choiceValues != null ? choiceValues[i] : item) : (choiceValues != null ? choiceValues[i] : item) == current) Rounded(row, new Color(1f, 0.78f, 0.3f, 0.18f));
                        if (IsColour(choiceKey) && SwatchColour(item, out var c)) Fill(new Rect(row.x + 5, row.y + 4 * zoom, 12 * zoom, rowH - 8 * zoom), c);
                    }
                    if (ticked != null)
                    {
                        // Several at once: a click ticks this one on or off (the last one stays), and the list stays open.
                        var pick = choiceValues != null ? choiceValues[i] : item;
                        if (GUI.Button(row, (ticked.Contains(pick) ? "+ " : "   ") + item, label))
                        {
                            // nothing ticked is allowed where the setting starts as none, or the part has names of its own besides (fields)
                            var mayBeNone = choiceNode.Type.Settings.TryGetValue(choiceKey, out var start) && start == "none" || choiceNode.Type.Settings.ContainsKey("fields");
                            if (!ticked.Remove(pick)) ticked.Add(pick);
                            else if (ticked.Count == 0 && !mayBeNone) ticked.Add(pick);
                            // kept in the list's own order, so pins don't jump about as they are ticked
                            choiceNode.Settings[choiceKey] = ticked.Count == 0 ? "none" : string.Join(",", choiceItems.Where(ticked.Contains).Concat(ticked.Where(x => !choiceItems.Contains(x))).ToArray());
                            // A pin that's gone takes its wires.
                            string[] outs = choiceNode.Outs, ins = choiceNode.Ins;
                            graph.Wires.RemoveAll(w => w.fromNode == choiceNode.Id && !outs.Contains(w.fromPort) || w.toNode == choiceNode.Id && !ins.Contains(w.toPort));
                            Event.current.Use();
                            return;
                        }
                        continue;
                    }
                    if (GUI.Button(row, (IsColour(choiceKey) ? "      " : "  ") + item, label))
                    {
                        choiceNode.Settings[choiceKey] = choiceValues != null ? choiceValues[i] : item;
                        choiceNode = null;
                        Event.current.Use();
                        return;
                    }
                }
            }

            // A node drawn on its own, as the canvas would show it: the Nodes tab's preview. Uses a throwaway graph so
            // its fields and close cross touch nothing real.
            internal static float PreviewHeight(NodeType t) => Height(new Node { Type = t });

            internal static void Preview(NodeType t, Rect at)
            {
                float keptZoom = zoom;
                var keptGraph = graph;
                int keptDelete = pendingDelete, keptSelected = selected;
                zoom = 1f;
                MakeStyles();
                expandAll = true;
                try
                {
                    graph = new Graph();
                    var n = new Node { Id = 0, Type = t, Placed = true };
                    graph.Nodes[0] = n;
                    selected = -1;
                    DrawNode(n, new Rect(at.x + 12, at.y + 10, NodeW, Height(n)));
                }
                finally
                {
                    graph = keptGraph;
                    zoom = keptZoom;
                    expandAll = false;
                    pendingDelete = keptDelete;
                    selected = keptSelected;
                }
            }

            // What an unwired input reads as when nothing is typed in.
            static string Default(NodeType t, string port) =>
                t.InDefaults.TryGetValue(port, out var d) ? d.ToString(System.Globalization.CultureInfo.InvariantCulture) : "0";

            // Title colours by what a node does; wires take their output's colour, lighter.
            internal static Color Header(NodeType t)
            {
                switch (t.Category)
                {
                    case "Links": return new Color(0.2f, 0.36f, 0.6f);
                    case "Logic": return new Color(0.22f, 0.46f, 0.3f);
                    case "Maths": return new Color(0.36f, 0.32f, 0.58f);
                    case "Time and memory": return new Color(0.62f, 0.4f, 0.16f);
                    case "Ship": return new Color(0.55f, 0.24f, 0.48f);
                    case "Custom": return new Color(0.13f, 0.45f, 0.47f);
                    case "Display": return new Color(0.16f, 0.42f, 0.56f);
                    case "Controls": return new Color(0.56f, 0.5f, 0.16f);
                    case "Shortcuts": return new Color(0.6f, 0.28f, 0.22f);
                    case "Bus": return new Color(0.24f, 0.3f, 0.62f);
                    case "Lights": return new Color(0.62f, 0.26f, 0.42f);
                    case "Joints": return new Color(0.2f, 0.5f, 0.5f);
                    case "Encode": return new Color(0.4f, 0.42f, 0.2f);
                    case "Ship OS": return new Color(0.14f, 0.5f, 0.34f);
                    case "Chips": case "Chip": return new Color(0.6f, 0.46f, 0.14f);
                    case "Script": return new Color(0.42f, 0.24f, 0.56f);
                    default: return new Color(0.32f, 0.33f, 0.37f);
                }
            }


            // A pin: a pad sticking out of the chip's edge, filled when a trace is soldered to it. Inputs on the left
            // edge, outputs on the right, in the colour of what they carry (KindColour), like their wires.
            // An input pin. While a wire is being dragged it shows whether that wire fits: the pins it can go to
            // light up in the wire's colour with a halo, the ones it can't go grey.
            static void InDot(Node n, string port, Vector2 at, bool wired)
            {
                if (drag == Drag.Wire && graph.Nodes.TryGetValue(wireNode, out var from))
                {
                    if (Event.current.type != EventType.Repaint) return;
                    var kind = PortKind(from, wirePort);
                    if (n.Id == wireNode || !Fits(kind, PortKind(n, port))) { PortDot(at, new Color(0.5f, 0.52f, 0.56f), false); return; }
                    var c = KindColour(kind);
                    var beat = 0.25f + 0.3f * Mathf.PingPong(Time.realtimeSinceStartup * 2f, 1f);
                    float w = 19f * zoom, h = 17f * zoom;
                    Rounded(new Rect(at.x - w / 2, at.y - h / 2, w, h), new Color(c.r, c.g, c.b, beat));
                    PortDot(at, c, true);
                    return;
                }
                PortDot(at, PinColour(n, port, true), wired);
            }

            // An output pin: greyed while another pin's wire is being dragged, since a wire ends at an input.
            static void OutDot(Node n, string port, Vector2 at, bool wired)
            {
                var dragging = drag == Drag.Wire && !(n.Id == wireNode && port == wirePort);
                PortDot(at, dragging ? new Color(0.5f, 0.52f, 0.56f) : KindColour(PortKind(n, port)), wired && !dragging);
            }

            static void PortDot(Vector2 at, Color colour, bool wired)
            {
                if (Event.current.type != EventType.Repaint) return;
                var w = 9f * zoom;
                var h = 7f * zoom;
                var r = new Rect(at.x - w / 2, at.y - h / 2, w, h);
                Fill(new Rect(r.x - 1, r.y - 1, r.width + 2, r.height + 2), new Color(0.02f, 0.05f, 0.035f, 1f));
                Fill(r, wired ? colour : new Color(colour.r * 0.25f, colour.g * 0.25f, colour.b * 0.25f, 1f));
                if (!wired) Border(r, colour);
                else Fill(new Rect(r.x + 1, r.y + 1, r.width - 2, Mathf.Max(1, r.height * 0.35f)), new Color(1, 1, 1, 0.25f));   // a shine on the solder
            }

            // ---- The node menu ----

            static float menuMax;

            // For DevBridge: the node menu open at a spot on the canvas, on a group or with a search typed.
            internal static string MenuDemo(float x, float y, string group, string search)
            {
                if (!IsOpen) return "the editor is not open";
                OpenMenu(new Vector2(x, y));
                if (!string.IsNullOrEmpty(group) && group != "-") menuCategory = group;
                if (!string.IsNullOrEmpty(search) && search != "-") menuSearch = search;
                return "menu open";
            }

            static void OpenMenu(Vector2 at)
            {
                menuOpen = true;
                menuAt = at;
                menuSearch = "";
                menuScroll = Vector2.zero;
                menuIndex = 0;
                GUI.FocusControl(MenuSearch);
            }

            // Two columns (2026-11-14: one list of every node had become a long scroll): the groups on the left, the
            // picked group's nodes on the right. "Recent" on top holds the last few added. Typing in the search box
            // lists matches from every group instead, names before help text. The wheel scrolls the right column
            // (HandleMouse), up and down move the highlight, Enter adds the highlighted node, Escape closes it.
            const float MenuRow = 22;

            const float MenuW = 450;
            const string RecentGroup = "Recent";
            static string menuCategory = "";
            static int menuIndex;
            static readonly List<string> recentParts = new List<string>();

            // Where the menu is: at the click, kept inside the canvas, as tall as the canvas allows up to 560.
            static Rect MenuRect()
            {
                var h = Mathf.Clamp(canvasView.height - 8, 200, 560);
                var x = canvasView.width > MenuW + 8 ? Mathf.Clamp(menuAt.x, 4, canvasView.width - MenuW - 4) : menuAt.x;
                var y = canvasView.height > h + 8 ? Mathf.Clamp(menuAt.y, 4, canvasView.height - h - 4) : menuAt.y;
                return new Rect(x, y, MenuW, h);
            }

            static void DrawMenu(Rect view)
            {
                const float W = MenuW, RowH = MenuRow, HelpH = 46, Bar = 12, Left = 170;
                var menuRect = MenuRect();
                var H = menuRect.height;
                var e = Event.current;

                // The groups, in the order the nodes were defined. Not offered: nodes folded into others, and a
                // chip's own pins anywhere but inside a chip.
                // board-only nodes are not offered inside logic, nor a program's own pins on a board.
                bool Offered(NodeType t) => !t.Hidden && !Retired.Contains(t.Name) && (InLogic ? !BoardOnly(t) : t.Category != "Chip");
                string GroupName(string category) =>
                    category == "" ? "Other" : category == "Chips" ? (InLogic ? "Sub-logic" : "Programs") : category == "Chip" ? "Pins" : category;
                var groups = new List<(string name, List<NodeType> types)>();
                var recent = recentParts.Select(n => Types.TryGetValue(n, out var t) ? t : null).Where(t => t != null && Offered(t)).ToList();
                if (recent.Count > 0) groups.Add((RecentGroup, recent));
                foreach (var group in Types.Values.Distinct().GroupBy(t => t.Category))
                {
                    var offered = group.Where(Offered).ToList();
                    if (offered.Count > 0) groups.Add((GroupName(group.Key), offered));
                }
                groups.Add(("Layout", new List<NodeType> { CommentEntry }));
                if (!groups.Any(g => g.name == menuCategory)) menuCategory = groups[0].name;

                // What the right column lists: the picked group, or while searching every match, best first.
                var searching = menuSearch.Trim() != "";
                List<NodeType> shown;
                if (searching)
                {
                    var q = menuSearch.Trim();
                    int Score(NodeType t)
                    {
                        if (t.Shown.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return 0;
                        if (t.Shown.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || t.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return 1;
                        return (t.Help ?? "").IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 3;
                    }
                    shown = groups.Where(g => g.name != RecentGroup).SelectMany(g => g.types).Distinct()
                        .Select((t, i) => (t, score: Score(t), i)).Where(x => x.score < 3).OrderBy(x => x.score).ThenBy(x => x.i).Select(x => x.t).ToList();
                }
                else shown = groups.First(g => g.name == menuCategory).types;
                menuIndex = Mathf.Clamp(menuIndex, 0, Mathf.Max(0, shown.Count - 1));

                var list = new Rect(menuRect.x + Left + 10, menuRect.y + 36, W - Left - 16, H - 36 - HelpH - 4);
                menuMax = Mathf.Max(0, shown.Count * RowH - list.height);

                // Up and down move the highlight (keeping it in view), Page Up/Down scroll a page: before the search
                // field, which would take the arrows.
                if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.PageDown || e.keyCode == KeyCode.PageUp || e.keyCode == KeyCode.DownArrow || e.keyCode == KeyCode.UpArrow))
                {
                    var down = e.keyCode == KeyCode.PageDown || e.keyCode == KeyCode.DownArrow;
                    if (e.keyCode == KeyCode.PageDown || e.keyCode == KeyCode.PageUp) menuScroll.y += (down ? 1 : -1) * (list.height - RowH);
                    else
                    {
                        menuIndex = Mathf.Clamp(menuIndex + (down ? 1 : -1), 0, Mathf.Max(0, shown.Count - 1));
                        if (menuIndex * RowH < menuScroll.y) menuScroll.y = menuIndex * RowH;
                        if ((menuIndex + 1) * RowH > menuScroll.y + list.height) menuScroll.y = (menuIndex + 1) * RowH - list.height;
                    }
                    e.Use();
                }
                menuScroll.y = Mathf.Clamp(menuScroll.y, 0, menuMax);

                if (e.type == EventType.Repaint)
                {
                    Rounded(new Rect(menuRect.x + 3, menuRect.y + 5, W, H), new Color(0, 0, 0, 0.5f));
                    Rounded(new Rect(menuRect.x - 1, menuRect.y - 1, W + 2, H + 2), new Color(1, 1, 1, 0.12f));
                    Rounded(menuRect, new Color(0.12f, 0.13f, 0.155f, 1f));
                    Fill(new Rect(menuRect.x + Left + 4, menuRect.y + 36, 1, H - 36 - HelpH - 6), new Color(1, 1, 1, 0.07f));
                }
                GUI.SetNextControlName(MenuSearch);
                var search = new Rect(menuRect.x + 8, menuRect.y + 8, W - 16, 22);
                var typed = GUI.TextField(search, menuSearch, menuField);
                if (typed != menuSearch) { menuSearch = typed; menuIndex = 0; menuScroll.y = 0; }
                if (menuSearch == "" && e.type == EventType.Repaint) GUI.Label(new Rect(search.x + 6, search.y, search.width, search.height), "search every group...", hintMenu);
                if (GUI.GetNameOfFocusedControl() != MenuSearch && GUIUtility.keyboardControl == 0) GUI.FocusControl(MenuSearch);

                // The left column: the groups, each with how many nodes it holds. Clicking one leaves the search.
                var groupsRect = new Rect(menuRect.x + 6, menuRect.y + 36, Left - 4, H - 36 - HelpH - 4);
                GUI.BeginGroup(groupsRect);
                for (int i = 0; i < groups.Count; i++)
                {
                    var row = new Rect(0, i * RowH, groupsRect.width, RowH);
                    if (row.y > groupsRect.height) break;
                    var g = groups[i];
                    var picked = !searching && g.name == menuCategory;
                    if (e.type == EventType.Repaint)
                    {
                        if (picked) Rounded(new Rect(row.x + 1, row.y + 1, row.width - 2, row.height - 2), new Color(1, 1, 1, 0.13f));
                        else if (row.Contains(e.mousePosition)) Rounded(new Rect(row.x + 1, row.y + 1, row.width - 2, row.height - 2), new Color(1, 1, 1, 0.06f));
                        Tinted(new Rect(row.x + 8, row.y + 8, 6, 6), circle, g.name == RecentGroup ? new Color(0.85f, 0.85f, 0.85f) : Header(g.types[0]));
                        GUI.Label(new Rect(row.xMax - 26, row.y + 1, 24, row.height - 2), g.types.Count.ToString(), menuHeader);
                    }
                    if (GUI.Button(new Rect(row.x + 20, row.y, row.width - 48, row.height), g.name, menuItem))
                    {
                        menuCategory = g.name;
                        menuSearch = "";
                        menuIndex = 0;
                        menuScroll.y = 0;
                    }
                }
                GUI.EndGroup();

                // The scroll bar: drag the handle, or click the track above or below it for a page.
                var track = new Rect(list.xMax - Bar, list.y, Bar, list.height);
                var thumbH = Mathf.Max(28, list.height * list.height / (list.height + menuMax));
                var thumb = new Rect(track.x, track.y + (track.height - thumbH) * (menuMax > 0 ? menuScroll.y / menuMax : 0), Bar, thumbH);
                if (menuMax > 0)
                {
                    if (e.type == EventType.MouseDown && e.button == 0 && track.Contains(e.mousePosition))
                    {
                        if (thumb.Contains(e.mousePosition)) { menuBarDrag = true; menuBarGrab = e.mousePosition.y - thumb.y; }
                        else menuScroll.y = Mathf.Clamp(menuScroll.y + (e.mousePosition.y > thumb.y ? 1 : -1) * (list.height - RowH), 0, menuMax);
                        e.Use();
                    }
                    else if (e.type == EventType.MouseDrag && menuBarDrag)
                    {
                        var room = Mathf.Max(1f, track.height - thumbH);
                        menuScroll.y = Mathf.Clamp((e.mousePosition.y - menuBarGrab - track.y) / room * menuMax, 0, menuMax);
                        e.Use();
                    }
                }
                if (e.type == EventType.MouseUp && menuBarDrag) { menuBarDrag = false; e.Use(); }

                // The right column: the nodes.
                NodeType hovered = null;
                GUI.BeginGroup(list);
                for (int i = 0; i < shown.Count; i++)
                {
                    var row = new Rect(0, i * RowH - menuScroll.y, list.width - (menuMax > 0 ? Bar + 4 : 0), RowH);
                    if (row.yMax < 0 || row.y > list.height) continue;
                    var type = shown[i];
                    var over = row.Contains(e.mousePosition);
                    if (over) hovered = type;
                    if (e.type == EventType.Repaint)
                    {
                        if (over || i == menuIndex) Rounded(new Rect(row.x + 2, row.y + 1, row.width - 4, row.height - 2), new Color(1, 1, 1, over ? 0.1f : 0.06f));
                        Tinted(new Rect(row.x + 10, row.y + 8, 6, 6), circle, type == CommentEntry ? new Color(0.85f, 0.85f, 0.85f) : Header(type));
                    }
                    if (GUI.Button(new Rect(row.x + 22, row.y, row.width - 22, row.height), type.Shown, menuItem)) Add(type);
                }
                GUI.EndGroup();
                if (menuMax > 0 && e.type == EventType.Repaint)
                {
                    Rounded(track, new Color(1, 1, 1, 0.05f));
                    var lit = menuBarDrag || thumb.Contains(e.mousePosition);
                    Rounded(new Rect(thumb.x + 2, thumb.y + 1, thumb.width - 4, thumb.height - 2), new Color(1, 1, 1, lit ? 0.42f : 0.24f));
                }

                var help = hovered ?? (shown.Count > 0 ? shown[menuIndex] : null);
                var helpRect = new Rect(menuRect.x + 10, menuRect.yMax - HelpH - 2, W - 20, HelpH);
                if (e.type == EventType.Repaint) Fill(new Rect(helpRect.x, helpRect.y - 3, helpRect.width, 1), new Color(1, 1, 1, 0.07f));
                GUI.Label(helpRect, help != null ? (searching && help.Category != "" ? $"{GroupName(help.Category)}: " : "") + help.Help : "Nothing matches.", menuHelp);

                if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
                {
                    if (shown.Count > 0) Add(shown[menuIndex]);
                    e.Use();
                }
                else if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape) { menuOpen = false; e.Use(); }
            }

            static void Add(NodeType type)
            {
                if (type == CommentEntry)
                {
                    var spot = (menuAt - pan) / zoom;
                    var c = new Comment { X = Snap(spot.x), Y = Snap(spot.y) };
                    graph.Comments.Add(c);
                    pickedComment = editingComment = c;
                    menuOpen = false;
                    return;
                }
                if (OverBoard()) { message = BoardOver; pendingWire = null; menuOpen = false; return; }
                var id = graph.Nodes.Count > 0 ? graph.Nodes.Keys.Max() + 1 : 1;
                var at = (menuAt - pan) / zoom;
                var node = new Node { Id = id, Type = type, X = Mathf.Round(at.x / 10) * 10, Y = Mathf.Round(at.y / 10) * 10, Placed = true };
                foreach (var s in type.Settings.Where(s => s.Value == "")) node.Settings[s.Key] = "";   // required: typed in the node
                if (type.Name == "lua" && type.Source == null) node.Script = LuaNodeExample;
                graph.Nodes[id] = node;
                // Added from a wire dropped on empty space: plug the wire into the input that fits best.
                if (pendingWire.HasValue && graph.Nodes.ContainsKey(pendingWire.Value.node))
                {
                    var ins = node.Ins;
                    var into = ins.FirstOrDefault(p => p == pendingWire.Value.port) ??
                               new[] { "value", "x", "in", "a", "in1" }.FirstOrDefault(ins.Contains) ?? ins.FirstOrDefault(p => type.Optional?.Contains(p) != true);
                    if (into != null) graph.Wires.Add((pendingWire.Value.node, pendingWire.Value.port, id, into, 0));
                }
                pendingWire = null;
                if (!Settle(new[] { id }, null) || OverBoard(true)) { Discard(new[] { id }); message = BoardFull; menuOpen = false; return; }
                selected = id;
                picked.Clear();
                picked.Add(id);
                menuOpen = false;
                GUIUtility.keyboardControl = 0;
                // The menu's "Recent" group: the last eight added, newest first.
                recentParts.Remove(type.Name);
                recentParts.Insert(0, type.Name);
                if (recentParts.Count > 8) recentParts.RemoveAt(8);
            }

            // ---- Drawing helpers ----

            static Texture2D round, circle, ring, soft, fieldBack, fieldFocus;
            static GUIStyle roundStyle;

            // The few textures everything is drawn from, made once in code: a rounded square (drawn 9-slice, so the
            // corners keep their size), a circle and a ring for ports, a strip with soft edges for wires, and the text
            // fields' backgrounds.
            static void MakeTextures()
            {
                if (round != null) return;
                round = Shape(24, (x, y) => RoundedCoverage(x, y, 24, 7));
                circle = Shape(32, (x, y) => Mathf.Clamp01(15.5f - Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(16, 16)) + 0.5f));
                ring = Shape(32, (x, y) =>
                {
                    var d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(16, 16));
                    return Mathf.Clamp01(15.5f - d + 0.5f) * Mathf.Clamp01(d - 10f + 0.5f);
                });
                soft = new Texture2D(1, 8, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                var a = new[] { 0f, 0.45f, 1f, 1f, 1f, 1f, 0.45f, 0f };
                for (int i = 0; i < 8; i++) soft.SetPixel(0, i, new Color(1, 1, 1, a[i]));
                soft.Apply();
                fieldBack = Solid(new Color(0.085f, 0.09f, 0.11f, 1f));
                fieldFocus = Solid(new Color(0.11f, 0.13f, 0.18f, 1f));
                roundStyle = new GUIStyle { border = new RectOffset(8, 8, 8, 8) };
                roundStyle.normal.background = round;
            }

            static float RoundedCoverage(int x, int y, int size, float radius)
            {
                var p = new Vector2(x + 0.5f, y + 0.5f);
                var c = new Vector2(Mathf.Clamp(p.x, radius, size - radius), Mathf.Clamp(p.y, radius, size - radius));
                return Mathf.Clamp01(radius - Vector2.Distance(p, c) + 0.5f);
            }

            static Texture2D Shape(int size, Func<int, int, float> alpha)
            {
                var t = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++) t.SetPixel(x, y, new Color(1, 1, 1, alpha(x, y)));
                t.Apply();
                return t;
            }

            static Texture2D Solid(Color c)
            {
                var t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                t.SetPixel(0, 0, c);
                t.Apply();
                return t;
            }

            internal static void Fill(Rect r, Color c) => Tinted(r, Texture2D.whiteTexture, c);

            internal static void Tinted(Rect r, Texture t, Color c)
            {
                var old = GUI.color;
                GUI.color = c;
                GUI.DrawTexture(r, t);
                GUI.color = old;
            }

            // A rounded rectangle; too small for its corners, a plain one.
            static void Rounded(Rect r, Color c)
            {
                MakeTextures();
                if (r.width < 16 || r.height < 16) { Fill(r, c); return; }
                var old = GUI.color;
                GUI.color = c;
                roundStyle.Draw(r, false, false, false, false);
                GUI.color = old;
            }

            static void Border(Rect r, Color c)
            {
                Fill(new Rect(r.x, r.y, r.width, 1), c);
                Fill(new Rect(r.x, r.yMax - 1, r.width, 1), c);
                Fill(new Rect(r.x, r.y, 1, r.height), c);
                Fill(new Rect(r.xMax - 1, r.y, 1, r.height), c);
            }

            // A filled dot (the canvas's port circle), for other screens' drawings (the Anim tab's skeleton).
            internal static void Dot(Vector2 at, float radius, Color c)
            {
                MakeTextures();
                Tinted(new Rect(at.x - radius, at.y - radius, radius * 2, radius * 2), circle, c);
            }

            internal static void Ring(Vector2 at, float radius, Color c)
            {
                MakeTextures();
                Tinted(new Rect(at.x - radius, at.y - radius, radius * 2, radius * 2), ring, c);
            }

            // A straight piece of wire: the soft strip, rotated about its start.
            internal static void Line(Vector2 a, Vector2 b, float width, Color c)
            {
                var d = b - a;
                var length = d.magnitude;
                if (length < 0.01f) return;
                var matrix = GUI.matrix;
                GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, a);
                Tinted(new Rect(a.x, a.y - width / 2, length + 0.5f, width), soft, c);
                GUI.matrix = matrix;
            }

            // A wire is a circuit-board trace: out of the pin to the right, 45 degree bends, a straight run, into the pin
            // from the left. A wire running backwards goes round, under the two pins.
            static List<Vector2> Route(Vector2 a, Vector2 b)
            {
                var lead = 14f * zoom;
                var pts = new List<Vector2> { a };
                if (Squares && b.x - a.x >= 6f * zoom)
                {
                    // On the square grid a trace runs straight, turns once at right angles and runs straight again.
                    var xm = Mathf.Round((a.x + b.x) / 2);
                    if (Mathf.Abs(b.y - a.y) > 0.5f) { pts.Add(new Vector2(xm, a.y)); pts.Add(new Vector2(xm, b.y)); }
                }
                else if (b.x - a.x >= lead * 2)
                {
                    var xm = (a.x + b.x) / 2;
                    var dy = b.y - a.y;
                    var s = Mathf.Sign(dy);
                    var h = Mathf.Max(0, Mathf.Min(Mathf.Abs(dy) / 2, (b.x - a.x) / 2 - lead));
                    pts.Add(new Vector2(xm - h, a.y));
                    pts.Add(new Vector2(xm, a.y + s * h));
                    pts.Add(new Vector2(xm, b.y - s * h));
                    pts.Add(new Vector2(xm + h, b.y));
                }
                else
                {
                    var under = Mathf.Max(a.y, b.y) + 30f * zoom;
                    pts.Add(new Vector2(a.x + lead, a.y));
                    pts.Add(new Vector2(a.x + lead, under));
                    pts.Add(new Vector2(b.x - lead, under));
                    pts.Add(new Vector2(b.x - lead, b.y));
                }
                pts.Add(b);
                return pts;
            }

            static Vector2 CurvePoint(Vector2 a, Vector2 b, float t)
            {
                var pts = Route(a, b);
                float total = 0;
                for (int i = 1; i < pts.Count; i++) total += (pts[i] - pts[i - 1]).magnitude;
                var want = total * t;
                for (int i = 1; i < pts.Count; i++)
                {
                    var len = (pts[i] - pts[i - 1]).magnitude;
                    if (want <= len && len > 0) return Vector2.Lerp(pts[i - 1], pts[i], want / len);
                    want -= len;
                }
                return b;
            }

            // A wire's live value: a small dark tag on the wire, mint when the value is on.
            static void Pill(Vector2 at, string text, bool on)
            {
                var size = pill.CalcSize(new GUIContent(text));
                var r = new Rect(at.x - size.x / 2 - 5 * zoom, at.y - size.y / 2 - 1, size.x + 10 * zoom, size.y + 2);
                Rounded(r, new Color(0.06f, 0.07f, 0.09f, 0.92f));
                pill.normal.textColor = on ? new Color(0.63f, 1f, 0.88f) : new Color(0.75f, 0.78f, 0.83f);
                GUI.Label(r, text, pill);
            }

            // thickness above 1 means the wire is on: brighter, with a glow around it.
            // fat: a bundle, drawn as the thick cable it is.
            static void Curve(Vector2 a, Vector2 b, Color c, float thickness = 1f, bool fat = false)
            {
                MakeTextures();
                var pts = Route(a, b);
                var w = Mathf.Max(2f, 3f * zoom) * Mathf.Min(thickness, 1.3f) * (fat ? 2.4f : 1f);
                for (int i = 1; i < pts.Count; i++)
                {
                    if (thickness > 1f) Line(pts[i - 1], pts[i], w * 3.2f, new Color(c.r, c.g, c.b, 0.18f));
                    Line(pts[i - 1], pts[i], w + 2f, new Color(0.01f, 0.05f, 0.03f, 0.75f));   // the board's mask around the copper
                }
                for (int i = 1; i < pts.Count; i++) Line(pts[i - 1], pts[i], w, c);
                // a via where the trace bends
                for (int i = 1; i < pts.Count - 1; i++)
                    if (Vector2.Angle(pts[i] - pts[i - 1], pts[i + 1] - pts[i]) > 1f) Tinted(new Rect(pts[i].x - w * 0.6f, pts[i].y - w * 0.6f, w * 1.2f, w * 1.2f), circle, c);
            }

            static GUIStyle idStyle, close, dim, hint, menuField, hintMenu, menuHeader, menuItem, menuHelp, pill, liveText, commentTitle, desc, noteText, warnText, choiceButton, tag;

            static void MakeStyles()
            {
                MakeTextures();
                if (Mathf.Approximately(stylesFor, zoom) && label != null) return;
                stylesFor = zoom;
                var styleKey = Mathf.RoundToInt(zoom * 1000);
                if (styleSets.TryGetValue(styleKey, out var kept) && kept[0] != null && menuItem != null)
                {
                    label = kept[0]; labelRight = kept[1]; dim = kept[2]; head = kept[3]; idStyle = kept[4]; close = kept[5]; field = kept[6]; pill = kept[7];
                    liveText = kept[8]; commentTitle = kept[9]; hint = kept[10]; desc = kept[11]; noteText = kept[12]; warnText = kept[13]; choiceButton = kept[14]; tag = kept[15];
                    return;
                }
                int size = Mathf.Max(6, Mathf.RoundToInt(12 * zoom)), small = Mathf.Max(5, Mathf.RoundToInt(10 * zoom));
                Color text = new Color(0.88f, 0.9f, 0.94f), muted = new Color(0.72f, 0.75f, 0.8f);
                label = new GUIStyle(GUI.skin.label) { fontSize = size, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0), wordWrap = false, clipping = TextClipping.Clip };
                label.normal.textColor = text;
                labelRight = new GUIStyle(label) { alignment = TextAnchor.MiddleRight };
                dim = new GUIStyle(label);
                dim.normal.textColor = muted;
                head = new GUIStyle(label) { font = GameLook.DisplayFont, fontSize = Mathf.Max(6, Mathf.RoundToInt(12 * zoom)) };   // silkscreen lettering
                head.normal.textColor = Color.white;
                idStyle = new GUIStyle(label) { fontSize = small, alignment = TextAnchor.MiddleRight };
                idStyle.normal.textColor = new Color(1, 1, 1, 0.55f);
                close = new GUIStyle(label) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.Max(6, Mathf.RoundToInt(13 * zoom)) };
                close.normal.textColor = new Color(1, 1, 1, 0.6f);
                close.hover.textColor = new Color(1f, 0.55f, 0.5f);
                field = new GUIStyle(GUI.skin.textField) { fontSize = size, padding = new RectOffset(4, 4, 0, 0), alignment = TextAnchor.MiddleLeft, border = new RectOffset(0, 0, 0, 0) };
                field.normal.background = field.hover.background = fieldBack;
                field.focused.background = field.onFocused.background = fieldFocus;
                field.normal.textColor = field.hover.textColor = field.focused.textColor = text;
                pill = new GUIStyle(label) { font = GameLook.CodeFont, fontSize = Mathf.Max(6, Mathf.RoundToInt(11 * zoom)), alignment = TextAnchor.MiddleCenter };
                liveText = new GUIStyle(labelRight) { font = GameLook.CodeFont, fontSize = Mathf.Max(6, Mathf.RoundToInt(11 * zoom)) };
                liveText.normal.textColor = new Color(0.63f, 1f, 0.88f);
                commentTitle = new GUIStyle(label) { fontStyle = FontStyle.Bold, fontSize = Mathf.Max(6, Mathf.RoundToInt(13 * zoom)) };
                commentTitle.normal.textColor = new Color(1, 1, 1, 0.85f);
                hint = new GUIStyle(label) { fontSize = size };
                hint.normal.textColor = new Color(1, 1, 1, 0.25f);
                desc = new GUIStyle(label) { fontSize = small, fontStyle = FontStyle.Italic };
                desc.normal.textColor = new Color(1, 1, 1, 0.45f);
                noteText = new GUIStyle(label) { fontSize = small };
                noteText.normal.textColor = new Color(0.55f, 0.85f, 1f);
                warnText = new GUIStyle(label) { fontSize = small };
                warnText.normal.textColor = new Color(1f, 0.72f, 0.3f);
                choiceButton = new GUIStyle(field) { alignment = TextAnchor.MiddleLeft };
                tag = new GUIStyle(label) { fontSize = Mathf.Max(5, Mathf.RoundToInt(10 * zoom)) };
                choiceButton.hover.textColor = Color.white;

                menuField = new GUIStyle(field) { fontSize = 12, padding = new RectOffset(6, 6, 0, 0) };
                hintMenu = new GUIStyle(hint) { fontSize = 12 };
                menuHeader = new GUIStyle(GUI.skin.label) { fontSize = 9, fontStyle = FontStyle.Bold, alignment = TextAnchor.LowerLeft, padding = new RectOffset(0, 0, 0, 0) };
                menuHeader.normal.textColor = muted;
                menuItem = new GUIStyle(GUI.skin.label) { fontSize = 12, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0) };
                menuItem.normal.textColor = menuItem.hover.textColor = text;
                menuHelp = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true, alignment = TextAnchor.UpperLeft };
                menuHelp.normal.textColor = muted;
                if (styleSets.Count > 24) styleSets.Clear();
                styleSets[styleKey] = new[] { label, labelRight, dim, head, idStyle, close, field, pill, liveText, commentTitle, hint, desc, noteText, warnText, choiceButton, tag };
            }
            static readonly Dictionary<int, GUIStyle[]> styleSets = new Dictionary<int, GUIStyle[]>();

            static GUIStyle Code()
            {
                if (code != null) return code;
                code = new GUIStyle(GUI.skin.label) { wordWrap = false, richText = false };
                try
                {
                    var mono = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Lucida Console", "Courier New" }, 13);
                    if (mono != null) code.font = mono;
                }
                catch { }
                return code;
            }

            static GUIStyle rich;
            static GUIStyle wrapped;
            static GUIStyle Wrapped() => wrapped ?? (wrapped = new GUIStyle(GUI.skin.label) { wordWrap = true });
            static GUIStyle Rich() => rich ?? (rich = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true });

            static bool Same(string a, string b) =>
                a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
    }
}
