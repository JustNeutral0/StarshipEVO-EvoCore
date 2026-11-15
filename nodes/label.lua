-- label.lua: a stock Display node (EvoCore; delete it to get the stock one back).
-- A HUD element: words on the screen. `when` picks whether they always show, or only while the show input is on
-- (CRUISE, WARP, GEAR DOWN, a warning) or off. Blink makes them flash.
return {
  help = "a HUD element: words that always show, or only while its input is on. Blink makes a warning of it. Place it in the preview's layout view",
  category = "Display",
  declares = { displays = "screen" },
  ins = { "show", "hide" },
  outs = {},
  settings = { text = "LABEL", when = "always", x = 160, y = 10, size = 12, color = "theme", align = "center", font = "display", blink = 0, box = 0, screen = 1 },
  optional = { "show", "hide" },
  kinds = { show = "onoff", hide = "onoff" },
  choices = { when = { "always", "input on", "input off" }, align = { "left", "center", "right" }, font = { "display", "text", "code" }, blink = { 0, 1 }, box = { 0, 1 } },
  docs = {
    show = "what `when` goes by", hide = "on: not drawn",
    when = "always, or only while the show input is on, or only while it is off",
    text = "what it says", x = "where it starts (or its middle or right end, by align)", y = "its top", size = "text height",
    color = "a colour name or #rrggbb (theme: the usual accent)",
    align = "left, center or right", font = "display, text or code",
    blink = "1: it flashes", box = "1: a frame round it",
    screen = "which monitor: 1, 2... or a display port's name",
  },
  run = function(i, s, state)
    local on = s.when == "always" or (s.when == "input on") == (i.show > 0.5)
    nodeui.draw(state, s.screen, 1, (i.hide <= 0.5 and on and (s.blink ~= 1 or math.floor(time() * 3) % 2 == 0)) and function(d)
      local c = nodeui.opt(s.color) or ui.theme.accent
      local text = tostring(s.text)
      d.text(s.x, s.y, text, c, s.size, s.align, s.font)
      if s.box == 1 then
        local w = #text * s.size * 0.62 + 12
        local x = s.align == "center" and s.x - w / 2 or s.align == "right" and s.x - w + 6 or s.x - 6
        d.box(x, s.y - 3, w, s.size * 1.2 + 6, c, 1)
      end
    end or nil)
  end,
}
