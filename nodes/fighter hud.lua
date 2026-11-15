-- fighter hud.lua: a stock Display node (EvoCore; delete it to get the stock one back).
-- A whole fighter HUD in one part: heading tape, pitch ladder, reticle, speed, altitude, bars for fuel, power, hull
-- and shield, and warnings. It reads the ship itself, so the only wire it needs is its video to a link out.
-- Drawn in lines only, nothing filled, so on a Display Decal you see through it. Switch its pieces on and off in its
-- settings; build the same from single parts (compass, horizon, readout...) when you want it laid out your own way.
local function clamp(v, a, b) if v < a then return a elseif v > b then return b end return v end

-- A heading tape with no backing: ticks every 5 degrees, a name or number every 30, a pointer under the middle.
local function tape(d, x, y, w, h, heading, color, dim)
  local span = 90
  heading = heading % 360
  local names = { [0] = "N", [90] = "E", [180] = "S", [270] = "W" }
  local first = math.floor((heading - span / 2) / 5) * 5
  for deg = first, heading + span / 2, 5 do
    local px = x + w / 2 + (deg - heading) / span * w
    if px > x and px < x + w then
      local norm = deg % 360
      if norm % 30 == 0 then
        d.line(px, y + h, px, y + h * 0.5, color, 1.5)
        d.text(px, y, names[norm] or tostring(norm), color, h * 0.42, "center")
      else
        d.line(px, y + h, px, y + h * 0.78, dim, 1)
      end
    end
  end
  d.line(x, y + h, x + w, y + h, dim, 1)
  d.tri(x + w / 2 - 5, y + h + 8, x + w / 2 + 5, y + h + 8, x + w / 2, y + h + 2, color)
  d.text(x + w / 2, y + h + 10, string.format("%03d", math.floor(heading + 0.5) % 360), color, h * 0.5, "center", "display")
end

-- The pitch ladder: the horizon and a rung every 10 degrees, turned by roll, kept inside radius r.
local function ladder(d, x, y, r, pitch, roll, color, dim)
  local scale = r / 30   -- canvas units per degree
  local a = math.rad(roll)
  local cx, cy = math.cos(a), math.sin(a)
  local nx, ny = -cy, cx
  local function rung(off, half, gap, c, thick)
    if math.abs(off) >= r then return end
    local reach = math.sqrt(r * r - off * off)
    half = math.min(half, reach)
    local mx, my = x + nx * off, y + ny * off
    if gap > 0 and half > gap then
      d.line(mx - cx * half, my - cy * half, mx - cx * gap, my - cy * gap, c, thick)
      d.line(mx + cx * gap, my + cy * gap, mx + cx * half, my + cy * half, c, thick)
    else
      d.line(mx - cx * half, my - cy * half, mx + cx * half, my + cy * half, c, thick)
    end
    return mx + cx * (half + 4), my + cy * (half + 4)
  end
  rung(pitch * scale, r, r * 0.22, color, 2)
  for step = -60, 60, 10 do
    if step ~= 0 then
      local tx, ty = rung((pitch - step) * scale, r * 0.42, r * 0.16, dim, 1)
      if tx then d.text(tx, ty - 5, tostring(math.abs(step)), dim, 9, "left") end
    end
  end
end

-- A thin bar with its name: the outline always, the fill to its level, amber then red as it runs low.
local function bar(d, x, y, w, name, level, color, t, right)
  level = clamp(level or 0, 0, 1)
  local c = level < 0.12 and t.alert or level < 0.3 and t.warn or color
  d.text(right and x + w or x, y, name, c, 9, right and "right" or "left")
  d.box(x, y + 12, w, 5, c, 1)
  if right then d.rect(x + w - w * level, y + 13, w * level, 3, c) else d.rect(x, y + 13, w * level, 3, c) end
end

return {
  help = "a whole fighter HUD in one part: heading, pitch ladder, reticle, speed, altitude, fuel, power, hull, shield and warnings. Lines only, so a Display Decal stays see-through",
  category = "Display",
  cells = 25,   -- a ready-made HUD takes more room than a few single parts: about twelve squares
  declares = { displays = "screen" },
  ins = { "warn", "hide" },
  outs = {},
  settings = { heading = 1, ladder = 1, reticle = "cross", speed = 1, altitude = 1, bars = 1, warnings = 1,
               color = "theme", message = "WARNING", screen = 1 },
  optional = { "warn", "hide" },
  kinds = { warn = "onoff", hide = "onoff" },
  choices = { heading = { 0, 1 }, ladder = { 0, 1 }, speed = { 0, 1 }, altitude = { 0, 1 }, bars = { 0, 1 }, warnings = { 0, 1 },
              reticle = { "none", "cross", "circle", "brackets", "dot", "diamond" } },
  docs = {
    warn = "on: flashes your own message across the top (the message setting)", hide = "on: not drawn",
    heading = "the heading tape along the top", ladder = "the horizon and pitch rungs in the middle",
    reticle = "the aiming mark in the centre, or none", speed = "speed, on the left", altitude = "altitude, on the right",
    bars = "fuel and power bottom left, hull and shield bottom right",
    warnings = "STALL, LOW FUEL, HULL and HOT on their own, when they happen",
    color = "a colour name or #rrggbb for the lines (theme: the usual green)",
    message = "what the warn input flashes",
    screen = "which monitor: 1, 2... or a display port's name",
  },
  run = function(i, s, state)
    local warn = i.warn > 0.5
    nodeui.draw(state, s.screen, 1, i.hide <= 0.5 and function(d)
      local t = ui.theme
      local color = nodeui.opt(s.color) or t.fg
      local dim = t.muted
      local w, h = d.width, d.height
      local cx, cy = w / 2, h / 2
      local r = math.min(w, h) * 0.3
      if s.heading == 1 then tape(d, cx - w * 0.25, 6, w * 0.5, 20, ship.heading or 0, color, dim) end
      if s.ladder == 1 then ladder(d, cx, cy, r, ship.pitch or 0, ship.roll or 0, color, dim) end
      local mark = nodeui.opt(s.reticle)
      if mark then ui.reticle(d, cx, cy, r * 0.42, mark, color) end
      if s.speed == 1 then
        local x = cx - r - 14
        d.text(x, cy - 20, "SPD", dim, 9, "right")
        d.text(x, cy - 9, string.format("%d", ship.speed or 0), color, 18, "right", "display")
        d.line(x + 5, cy - 16, x + 5, cy + 14, dim, 1)
      end
      if s.altitude == 1 then
        local x = cx + r + 14
        d.text(x, cy - 20, "ALT", dim, 9, "left")
        d.text(x, cy - 9, string.format("%d", ship.altitude or 0), color, 18, "left", "display")
        d.line(x - 5, cy - 16, x - 5, cy + 14, dim, 1)
      end
      if s.bars == 1 then
        local bw = w * 0.2
        bar(d, 10, h - 46, bw, "FUEL", ship.fuel, color, t)
        bar(d, 10, h - 24, bw, "PWR", ship.power, color, t)
        bar(d, w - 10 - bw, h - 46, bw, "HULL", ship.hull, color, t, true)
        bar(d, w - 10 - bw, h - 24, bw, "SHLD", ship.shield, color, t, true)
      end
      -- One warning at a time, the worst first, flashing.
      local said
      if warn then said = tostring(s.message)
      elseif s.warnings == 1 then
        if ship.stalled then said = "STALL"
        elseif (ship.hull or 1) < 0.3 then said = "HULL"
        elseif (ship.fuel or 1) < 0.15 then said = "LOW FUEL"
        elseif (ship.heat or 0) > 0.85 then said = "HOT" end
      end
      if said and math.floor(time() * 3) % 2 == 0 then
        local y = s.heading == 1 and 50 or 10
        local c = (said == "LOW FUEL" or said == "HOT") and t.warn or t.alert
        d.text(cx, y, said, c, 14, "center", "display")
        d.box(cx - 50, y - 3, 100, 20, c, 1)
      end
    end or nil)
  end,
}
