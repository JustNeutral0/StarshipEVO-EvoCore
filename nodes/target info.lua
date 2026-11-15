-- target info.lua: a stock Display node (EvoCore; delete it to get the stock one back).
-- A HUD element: the selected target's name, range and closing speed, as three lines of text. It reads the ship.
local function range(m)
  if m >= 100000 then return string.format("%d km", m / 1000) end
  if m >= 1000 then return string.format("%.1f km", m / 1000) end
  return string.format("%d m", m)
end

return {
  help = "a HUD element: the selected target's name, range and closing speed. Place it in the preview's layout view",
  category = "Display",
  declares = { displays = "screen" },
  ins = { "hide" },
  outs = {},
  settings = { x = 250, y = 96, w = 110, h = 44, align = "left", empty = 1, color = "theme", screen = 1 },
  optional = { "hide" },
  kinds = { hide = "onoff" },
  choices = { align = { "left", "right" }, empty = { 0, 1 } },
  docs = {
    hide = "on: not drawn",
    x = "its left edge", y = "its top", w = "its width", h = "its height",
    align = "which side the text stands against",
    empty = "1: says NO TARGET when nothing is selected; 0: draws nothing then",
    color = "a colour name or #rrggbb (theme: the usual green)",
    screen = "which monitor: 1, 2... or a display port's name",
  },
  run = function(i, s, state)
    nodeui.draw(state, s.screen, 1, i.hide <= 0.5 and function(d)
      local t = ui.theme
      local color = nodeui.opt(s.color) or t.fg
      local right = s.align == "right"
      local x = right and s.x + s.w or s.x
      local align = right and "right" or "left"
      local target = ship.target
      if not target then
        if s.empty == 1 then d.text(x, s.y + 16, "NO TARGET", t.muted, 9, align) end
        return
      end
      d.text(x, s.y, string.sub(tostring(target.name), 1, 16), t.accent, 10, align)
      d.text(x, s.y + 13, range(target.distance or 0), color, 16, align, "display")
      local ok, closing = pcall(function() return target.closing end)
      if ok and closing then d.text(x, s.y + 33, string.format("%+d m/s", closing), closing >= 0 and t.muted or t.warn, 9, align) end
    end or nil)
  end,
}
