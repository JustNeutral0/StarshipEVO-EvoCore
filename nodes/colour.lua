-- colour.lua: a stock node (EvoCore; delete it to get the stock one back).
-- A colour is one number, 0xRRGGBB. Wired into a link out it paints the lights linked there; several of these
-- into a colour sequence make the lights cycle.
local named = {
  white = 0xFFFFFF, red = 0xFF0000, orange = 0xFF7A00, yellow = 0xFFD800, green = 0x00FF30, cyan = 0x00E5FF,
  blue = 0x0050FF, purple = 0x9000FF, pink = 0xFF40B0, black = 0x000000,
}
return {
  help = "one colour, on a colour wire: into a link out it paints the lights linked there. Pick one from the list, or pick custom and give its hex",
  category = "Lights",
  ins = {},
  outs = { "colour" },
  settings = { preset = "white", hex = "#FFFFFF" },
  choices = { preset = { "white", "red", "orange", "yellow", "green", "cyan", "blue", "purple", "pink", "black", "custom" } },
  kinds = { colour = "colour" },
  docs = {
    preset = "a colour from the list; custom uses the hex below",
    hex = "used when the preset is custom: six hex digits, red green blue, like #FF8800",
    colour = "the colour, as one number",
  },
  run = function(i, s, state)
    local known = named[tostring(s.preset)]
    if known then return known end
    local digits = tostring(s.hex):gsub("[^%x]", "")
    return tonumber(digits, 16) or 0
  end,
}
