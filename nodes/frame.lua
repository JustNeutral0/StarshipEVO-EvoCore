-- frame.lua: a stock Display node (EvoCore; delete it to get the stock one back).
-- A HUD element: an outline to group other elements. Corners only, a full box, or side rails. Lines only.
return {
  help = "a HUD element: an outline to group other elements: corners, a box, or side rails. Place and size it in the preview's layout view",
  category = "Display",
  declares = { displays = "screen" },
  ins = { "hide" },
  outs = {},
  settings = { style = "corners", x = 20, y = 20, w = 120, h = 80, color = "theme", screen = 1 },
  optional = { "hide" },
  kinds = { hide = "onoff" },
  choices = { style = { "corners", "box", "rails" } },
  docs = {
    hide = "on: not drawn",
    style = "corners: four corner marks; box: a full outline; rails: a line down each side",
    x = "its left edge", y = "its top", w = "its width", h = "its height",
    color = "a colour name or #rrggbb (theme: the usual muted line)",
    screen = "which monitor: 1, 2... or a display port's name",
  },
  run = function(i, s, state)
    nodeui.draw(state, s.screen, 1, i.hide <= 0.5 and function(d)
      local c = nodeui.opt(s.color) or ui.theme.muted
      local x, y, w, h = s.x, s.y, s.w, s.h
      if s.style == "box" then d.box(x, y, w, h, c, 1)
      elseif s.style == "rails" then
        d.line(x, y, x, y + h, c, 1.5); d.line(x + w, y, x + w, y + h, c, 1.5)
        d.line(x, y, x + 6, y, c, 1.5); d.line(x, y + h, x + 6, y + h, c, 1.5)
        d.line(x + w, y, x + w - 6, y, c, 1.5); d.line(x + w, y + h, x + w - 6, y + h, c, 1.5)
      else
        local k = math.min(w, h) * 0.2
        for _, p in ipairs({ { x, y, 1, 1 }, { x + w, y, -1, 1 }, { x, y + h, 1, -1 }, { x + w, y + h, -1, -1 } }) do
          d.line(p[1], p[2], p[1] + p[3] * k, p[2], c, 1.5)
          d.line(p[1], p[2], p[1], p[2] + p[4] * k, c, 1.5)
        end
      end
    end or nil)
  end,
}
