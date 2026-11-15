-- reticle.lua: a stock Display node (EvoCore; delete it to get the stock one back).
-- A HUD element: the mark for where the nose points. Lines only, so a see-through display stays see-through.
return {
  help = "a HUD element: an aiming mark (cross, circle, brackets, dot or diamond). Place it in the preview's layout view",
  category = "Display",
  declares = { displays = "screen" },
  ins = { "hide" },
  outs = {},
  settings = { style = "cross", x = 160, y = 120, r = 16, color = "theme", screen = 1 },
  optional = { "hide" },
  kinds = { hide = "onoff" },
  choices = { style = { "cross", "circle", "brackets", "dot", "diamond" } },
  docs = {
    hide = "on: not drawn",
    style = "its shape", x = "centre", y = "centre", r = "half its size",
    color = "a colour name or #rrggbb (theme: the usual accent)",
    screen = "which monitor: 1, 2... or a display port's name",
  },
  run = function(i, s, state)
    nodeui.draw(state, s.screen, 1, i.hide <= 0.5 and function(d)
      ui.reticle(d, s.x, s.y, s.r * 2, tostring(s.style), nodeui.opt(s.color))
    end or nil)
  end,
}
