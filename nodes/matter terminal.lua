-- matter terminal.lua: a stock Display node (EvoCore; delete it to get the stock one back).
-- The matter terminal: a program, not a block. Wire the matter network's bundle in and it lists what the network
-- holds on whatever display is linked, most first, with touch buttons to page through. Touch a row to pick it,
-- then 1, 10 or 100 to ask for that many: the request goes out on the bundle, to the outlet it is wired on to.
-- Any display plus a computer is a terminal.
function on_touch(x, y, screen, down, button) nodeui.touch(x, y, screen, down, button) end

local function amount(v)
  if v >= 1000000 then return string.format("%.1fM", v / 1000000) end
  if v >= 10000 then return string.format("%.1fk", v / 1000) end
  if v == math.floor(v) then return string.format("%d", v) end
  return string.format("%.1f", v)
end

return {
  help = "the matter terminal, a program: wire the matter network's bundle in and it lists what the network holds on its own screen. Touch a row, then 1, 10 or 100, and that many go to the outlet its bundle is wired on to",
  category = "Display",
  cells = 12,
  declares = { displays = "screen" },
  ins = { "bundle", "hide" },
  outs = { "out" },
  settings = { title = "MATTER", sort = "most first", x = 10, y = 10, w = 300, h = 220, color = "theme", screen = 1 },
  optional = { "hide" },
  kinds = { bundle = "bundle", out = "bundle", hide = "onoff" },
  labels = { bundle = "bundle", out = "bundle" },
  choices = { sort = { "most first", "by name" } },
  docs = {
    bundle = "the matter network's bundle, from the matter connector", hide = "on: not drawn, and its buttons can't be pressed",
    out = "the bundle with what you asked for on it: wire it on to an outlet",
    title = "the name across the top", sort = "most first, or by name",
    x = "left edge", y = "top edge", w = "width", h = "height",
    color = "a colour name or #rrggbb (theme: the usual green)",
    screen = "which monitor: 1, 2... or a display port's name",
  },
  run = function(i, s, state)
    if not state.up then
      local function new() nodeui.buttons = (nodeui.buttons or 0) + 1; return "node button " .. nodeui.buttons end
      state.up, state.down = new(), new()
      state.ask = { { new(), 1 }, { new(), 10 }, { new(), 100 } }
      state.row = {}
      for n = 1, 16 do state.row[n] = new() end
      state.id = state.up
    end
    local b = type(i.bundle) == "table" and i.bundle or {}
    local list = {}
    if type(b.items) == "table" then
      for name, held in pairs(b.items) do list[#list + 1] = { tostring(name), held } end
    end
    if s.sort == "by name" then table.sort(list, function(p, q) return string.lower(p[1]) < string.lower(q[1]) end)
    else table.sort(list, function(p, q) if p[2] ~= q[2] then return p[2] > q[2] end return p[1] < q[1] end) end

    -- the page buttons: one step a press
    local function pressed(name, key)
      local n = nodeui.presses[name] or 0
      local new = n - (state[key] or 0)
      state[key] = n
      return new
    end
    state.page = (state.page or 0) - pressed(state.up, "ups") + pressed(state.down, "downs")
    -- a row touched: that kind is picked (the rows are what was on screen last tick)
    for n = 1, 16 do
      if pressed(state.row[n], "row" .. n) > 0 and state.shown and state.shown[n] then state.pick = state.shown[n] end
    end
    for _, ask in ipairs(state.ask) do
      if pressed(ask[1], "ask" .. ask[2]) > 0 and state.pick then
        state.n = (state.n or 0) + 1
        state.request = { serial = state.id .. ":" .. state.n, item = state.pick, count = ask[2] }
      end
    end

    local hidden = i.hide > 0.5
    nodeui.draw(state, s.screen, 1, not hidden and function(d)
      local t = ui.theme
      local color = nodeui.opt(s.color) or t.fg
      local x, y, w, h = ui.panel(d, s.x, s.y, s.w, s.h, tostring(s.title), { color = color })
      if b.matter ~= true then
        d.text(x + w / 2, y + h / 2 - 14, "NO NETWORK", t.muted, 14, "center", "display")
        d.text(x + w / 2, y + h / 2 + 6, "wire the matter connector in", t.muted, 9, "center")
        return
      end
      d.text(x, y, string.format("%d STORES   %d KINDS   %s IN ALL", b.stores or 0, #list, amount(b.total or 0)), t.muted, 9, "left")
      local top, foot = y + 16, 26
      state.shown = {}
      local rows = math.min(16, math.max(1, math.floor((y + h - foot - top) / 18)))
      local pages = math.max(1, math.ceil(#list / rows))
      if state.page < 0 then state.page = 0 elseif state.page > pages - 1 then state.page = pages - 1 end
      if #list == 0 then
        d.text(x + w / 2, top + 20, b.linked and "EMPTY" or "NO STORES LINKED", t.muted, 12, "center", "display")
      else
        local shown = {}
        for n = state.page * rows + 1, math.min(#list, (state.page + 1) * rows) do
          local at = #shown + 1
          shown[at] = { string.upper(list[n][1]), amount(list[n][2]) }
          state.shown[at] = list[n][1]
          local ry = top + (at - 1) * 18
          if state.pick == list[n][1] then d.rect(x - 2, ry - 2, w + 4, 17, t.dim) end
          d.button(state.row[at], x - 2, ry - 2, w + 4, 17, "", t.dim)
        end
        ui.rows(d, x, top, w, shown, { color = color })
      end
      local by, bw = y + h - 22, 40
      d.button(state.up, x, by, bw, 20, "UP", color)
      d.button(state.down, x + bw + 4, by, bw + 6, 20, "DOWN", color)
      d.text(x + bw * 2 + 16, by + 5, string.format("%d/%d", state.page + 1, pages), t.muted, 9, "left")
      -- ask for the picked kind: 1, 10 or 100 of it
      local ax = x + w - 3 * 38
      d.text(ax - 6, by + 5, state.pick and "SEND" or "PICK A ROW", state.pick and color or t.muted, 9, "right")
      if state.pick then
        for n, ask in ipairs(state.ask) do d.button(ask[1], ax + (n - 1) * 38, by, 34, 20, tostring(ask[2]), color) end
      end
    end or nil)
    local out = {}
    for k, v in pairs(b) do out[k] = v end
    if state.request then out.request = state.request end
    return { out = out }
  end,
}
