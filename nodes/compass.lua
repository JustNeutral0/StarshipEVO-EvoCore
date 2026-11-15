-- compass.lua: a stock Display node (EvoCore; delete it to get the stock one back).
-- What it shows is picked by `source`: the heading wired in, the ship's own heading, where you're looking from the
-- ship's nose, or the two added together (where you're looking, as a heading).
local function reading(source, wired)
  if source == "ship" then return ship.heading end
  if source == "look" then return (player.look()) end
  if source == "ship+look" then return (ship.heading or 0) + (player.look()) end
  return wired
end

return {
  help = "a heading tape with N E S W: the ship's heading, where you're looking, or a heading you wire in",
  category = "Display",
  declares = { displays = "screen" },
  ins = { "heading", "hide" },
  outs = {},
  settings = { source = "wire", x = 10, y = 10, w = 220, h = 30, span = 90, screen = 1 },
  optional = { "heading", "hide" },
  kinds = { hide = "onoff" },
  choices = { source = { "wire", "ship", "look", "ship+look" } },
  docs = {
    heading = "degrees, 0 is north, clockwise (used when source is wire)", hide = "on: not drawn",
    source = "wire: the heading input. ship: the ship's heading. look: where you're looking, from the ship's nose. ship+look: where you're looking, as a heading",
    x = "left edge", y = "top edge", w = "width", h = "height",
    span = "how many degrees fit across it",
    screen = "which monitor: 1, 2... or a display port's name",
  },
  run = function(i, s, state)
    local heading = reading(s.source, i.heading) or 0
    nodeui.draw(state, s.screen, 1, i.hide <= 0.5 and function(d)
      ui.compass(d, s.x, s.y, s.w, s.h, heading, { span = s.span })
    end or nil)
  end,
}
