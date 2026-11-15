-- terminal.lua: a stock Display node (EvoCore; delete it to get the stock one back).
-- A picture of this computer's own program on the monitor: its board, the parts on it as coloured blocks and the
-- wires as lines. Aim at it and press use: the editor opens, as it does from the computer block.
function on_touch(x, y, screen, down, button) nodeui.touch(x, y, screen, down, button) end

return {
  help = "shows this computer's program as a small picture on the monitor; aim at it and press use to open the editor",
  category = "Display",
  declares = { displays = "screen" },
  ins = { "hide" },
  outs = {},
  settings = { title = "COMPUTER", color = "theme", screen = 1 },
  optional = { "hide" },
  kinds = { hide = "onoff" },
  docs = {
    hide = "on: not drawn, and can't be pressed",
    title = "the text above the picture",
    color = "a colour name or #rrggbb (theme: green)",
    screen = "which monitor: 1, 2... or a display port's name",
  },
  run = function(i, s, state)
    if not state.name then
      nodeui.buttons = (nodeui.buttons or 0) + 1
      state.name = "node terminal " .. nodeui.buttons
    end
    local presses = nodeui.presses[state.name] or 0
    if presses > (state.presses or 0) and board then board.open() end
    state.presses = presses
    local hidden = i.hide > 0.5
    nodeui.draw(state, s.screen, 1, not hidden and function(d)
      local t = ui.theme
      local color = nodeui.opt(s.color) or t.fg
      local W, H = d.width, d.height
      local v = board and board.view() or nil
      -- the whole screen is one touch button; it is drawn first, as the frame and background behind the picture
      d.button(state.name, 0, 0, W, H, "", color)
      d.text(8, 6, tostring(s.title), color, 12, "left", "display")
      d.text(W - 8, H - 14, "USE TO OPEN", t.muted, 9, "right")
      if not v then return end
      if v.kind ~= "graph" then
        d.text(W / 2, H / 2 - 10, "LUA PROGRAM", color, 16, "center", "display")
        d.text(W / 2, H / 2 + 12, string.format("%d lines", v.lines or 0), t.muted, 10, "center")
        return
      end
      -- the board with a square of room each side for the parts on its edges, as big as the screen allows
      local cols, rows = math.max(1, v.cols), math.max(1, v.rows)
      local top, bottom, side = 24, 20, 8
      local cell = math.min((W - 2 * side) / (cols + 2), (H - top - bottom) / rows)
      local ox = (W - cell * (cols + 2)) / 2 + cell
      local oy = top + (H - top - bottom - cell * rows) / 2
      d.box(ox, oy, cell * cols, cell * rows, t.dim, 1)
      for _, w in ipairs(v.wires) do
        d.line(ox + w.x1 * cell, oy + w.y1 * cell, ox + w.x2 * cell, oy + w.y2 * cell, t.muted, 1)
      end
      for _, p in ipairs(v.parts) do
        d.rect(ox + p.x * cell + 1, oy + p.y * cell + 1, p.w * cell - 2, p.h * cell - 2, p.color)
      end
      d.text(8, H - 14, string.format("%d PARTS", #v.parts), t.muted, 9, "left")
    end or nil)
  end,
}
