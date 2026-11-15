-- controller.lua: a stock Display node (EvoCore; delete it to get the stock one back).
-- A machine controller: a small OS for one machine. Wire a device connector's bundle in and it shows the machine on
-- a screen of its own (whether it is running, its level, and every readout it has) with a POWER button you can
-- touch. Its bundle carries on out the other side with the button's answer on it, to a device connector on the
-- output edge. Anything else on the board can still read the bundle, or set values on it after this part.
function on_touch(x, y, screen, down, button) nodeui.touch(x, y, screen, down, button) end

local skip = { device = true, link = true, linked = true, running = true, state = true, on = true, set = true,
               building = true, waiting = true, idle = true, clear_queue = true }

return {
  help = "a machine controller: wire a device's bundle in and it shows the machine on its own screen, with a POWER button to touch. Its bundle goes on to the device connector on the output edge",
  category = "Display",
  cells = 12,
  declares = { displays = "screen" },
  ins = { "bundle", "hide" },
  outs = { "out" },
  settings = { title = "MACHINE", power = "button", x = 10, y = 10, w = 220, h = 210, color = "theme", screen = 1 },
  optional = { "hide" },
  kinds = { bundle = "bundle", out = "bundle", hide = "onoff" },
  labels = { bundle = "bundle", out = "bundle" },
  choices = { power = { "button", "always on", "leave alone" } },
  docs = {
    bundle = "the machine's bundle, from a device connector", hide = "on: not drawn, and its button can't be pressed",
    out = "the same bundle with the power button's answer on it: wire it to the device connector on the output edge",
    title = "the name across the top",
    power = "button: the POWER button switches the machine; always on: it is kept running; leave alone: this part only shows it",
    x = "left edge", y = "top edge", w = "width", h = "height",
    color = "a colour name or #rrggbb (theme: the usual green)",
    screen = "which monitor: 1, 2... or a display port's name",
  },
  run = function(i, s, state)
    if not state.name then
      nodeui.buttons = (nodeui.buttons or 0) + 1
      state.name = "node button " .. nodeui.buttons
    end
    local b = type(i.bundle) == "table" and i.bundle or {}
    local linked = b.linked == true or b.linked == 1
    local running = b.running == true or b.running == 1
    -- The button starts where the machine is, so opening the screen never switches anything by itself.
    if state.on == nil and linked then state.on = running end
    local presses = nodeui.presses[state.name] or 0
    if presses > (state.presses or 0) and (presses - (state.presses or 0)) % 2 == 1 and linked then state.on = not state.on end
    state.presses = presses
    local held = nodeui.held[state.name] == true

    local out = {}
    for k, v in pairs(b) do out[k] = v end
    if linked then
      if s.power == "always on" then out.on = true
      elseif s.power == "button" then out.on = state.on == true end
    end

    local hidden = i.hide > 0.5
    nodeui.draw(state, s.screen, 1, not hidden and function(d)
      local t = ui.theme
      local color = nodeui.opt(s.color) or t.fg
      local x, y, w, h = ui.panel(d, s.x, s.y, s.w, s.h, tostring(s.title), { color = color })
      if not linked then
        d.text(x + w / 2, y + h / 2 - 14, "NO MACHINE", t.muted, 14, "center", "display")
        d.text(x + w / 2, y + h / 2 + 6, "link one into the computer", t.muted, 9, "center")
        return
      end
      -- an assembler says what it is doing; anything else is running or stopped
      local said = type(b.status) == "string" and string.upper(b.status) or (running and "RUNNING" or "STOPPED")
      local fine = b.status == nil and running or b.status == "building" or b.status == "idle"
      d.text(x, y, said, fine and color or t.warn, 14, "left", "display")
      if type(b.state) == "number" then ui.meter(d, x, y + 20, w, b.state, "LEVEL", { color = color }) end
      local top = y + 50
      local button = s.power == "button" and 30 or 0
      -- every readout the machine has, in name order, as many as fit
      local names = {}
      for k, v in pairs(b) do
        if not skip[k] and (type(v) == "number" or type(v) == "boolean") then names[#names + 1] = k end
      end
      table.sort(names)
      local rows = {}
      local room = math.floor((y + h - button - top) / 18)
      for n = 1, math.min(#names, room) do
        local v = b[names[n]]
        if type(v) == "boolean" then v = v and "YES" or "NO" end
        rows[#rows + 1] = { string.upper((string.gsub(names[n], "_", " "))), v }
      end
      if #rows > 0 then ui.rows(d, x, top, w, rows, { color = t.text }) end
      if #names > #rows then d.text(x + w, top + #rows * 18, "+" .. (#names - #rows) .. " more", t.muted, 9, "right") end
      if button > 0 then
        local bx, by, bw, bh = x, y + h - 26, w, 24
        local label = state.on and "POWER  ON" or "POWER  OFF"
        d.button(state.name, bx, by, bw, bh, label, color)
        if state.on or held then ui.button(d, bx, by, bw, bh, label, true, { color = color }) end
      end
    end or nil)
    return { out = out }
  end,
}
