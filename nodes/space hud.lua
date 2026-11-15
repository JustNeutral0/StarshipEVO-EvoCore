-- space hud.lua: a stock Display node (EvoCore; delete it to get the stock one back).
-- A space fighter's HUD in one part. Space has no horizon and no altitude, so this one is about where you are
-- really going and what you are chasing: a flight path marker (the way the ship is moving, which is not always the
-- way its nose points), a marker on the selected target with its name, range and closing speed, speed and drift,
-- bars for power, heat, hull and shield, and cruise and warp lights. It reads the ship itself: wire its video to a
-- link out and nothing else. Lines only, so a Display Decal stays see-through.
local function clamp(v, a, b) if v < a then return a elseif v > b then return b end return v end

-- A direction given along the ship's right, up and forward, put on the display: `fov` degrees off the nose reach
-- the edge of a circle `reach` wide. Anything further off, or behind, is held on the circle's edge, on the side to
-- turn towards. Returns x, y and whether it is really inside.
local function project(cx, cy, reach, fov, rt, up, fw)
  local px, py
  if fw > 0 then
    px = math.deg(math.atan(rt / fw)) / fov * reach
    py = -math.deg(math.atan(up / fw)) / fov * reach
  else
    px, py = rt * reach * 4, -up * reach * 4
    if math.abs(px) + math.abs(py) < 0.001 then py = reach end   -- dead astern: show it below
  end
  local len = math.sqrt(px * px + py * py)
  local inside = fw > 0 and len <= reach
  if not inside then
    local k = reach / math.max(len, 0.001)
    px, py = px * k, py * k
  end
  return cx + px, cy + py, inside
end

-- The flight path marker: a small ring with wings and a fin. Retrograde (moving backwards): a ring with a cross.
local function path(d, x, y, r, color, retro)
  d.ring(x, y, r, color, 1.5)
  if retro then
    d.line(x - r * 0.7, y - r * 0.7, x + r * 0.7, y + r * 0.7, color, 1.5)
    d.line(x - r * 0.7, y + r * 0.7, x + r * 0.7, y - r * 0.7, color, 1.5)
  else
    d.line(x - r * 2.2, y, x - r, y, color, 1.5)
    d.line(x + r, y, x + r * 2.2, y, color, 1.5)
    d.line(x, y - r, x, y - r * 1.9, color, 1.5)
  end
end

-- A thin bar with its name. `high`: a full bar is the bad end (heat).
local function bar(d, x, y, w, name, level, color, t, right, high)
  level = clamp(level or 0, 0, 1)
  local c = color
  if high then c = level > 0.85 and t.alert or level > 0.65 and t.warn or color
  else c = level < 0.12 and t.alert or level < 0.3 and t.warn or color end
  d.text(right and x + w or x, y, name, c, 9, right and "right" or "left")
  d.box(x, y + 12, w, 5, c, 1)
  if right then d.rect(x + w - w * level, y + 13, w * level, 3, c) else d.rect(x, y + 13, w * level, 3, c) end
end

local function range(m)
  if m >= 100000 then return string.format("%d km", m / 1000) end
  if m >= 1000 then return string.format("%.1f km", m / 1000) end
  return string.format("%d m", m)
end

return {
  help = "a space fighter's HUD in one part: flight path marker, a marker on your target with range and closing speed, speed and drift, power, heat, hull and shield, cruise and warp lights. Lines only, so a Display Decal stays see-through",
  category = "Display",
  cells = 25,   -- a ready-made HUD takes more room than a few single parts: about twelve squares
  declares = { displays = "screen" },
  ins = { "warn", "hide" },
  outs = {},
  settings = { path = 1, target = 1, reticle = "dot", speed = 1, bars = 1, lights = 1, warnings = 1,
               fov = 40, color = "theme", message = "WARNING", screen = 1 },
  optional = { "warn", "hide" },
  kinds = { warn = "onoff", hide = "onoff" },
  choices = { path = { 0, 1 }, target = { 0, 1 }, speed = { 0, 1 }, bars = { 0, 1 }, lights = { 0, 1 }, warnings = { 0, 1 },
              reticle = { "none", "cross", "circle", "brackets", "dot", "diamond" } },
  docs = {
    warn = "on: flashes your own message across the top (the message setting)", hide = "on: not drawn",
    path = "the flight path marker: the way the ship is really moving (a cross in it when that's backwards)",
    target = "a marker on the selected target, or an arrow at the edge towards it, and its name, range and closing speed",
    reticle = "the mark for the ship's nose in the centre, or none",
    speed = "speed and sideways drift, on the left",
    bars = "power and heat bottom left, hull and shield bottom right",
    lights = "CRUISE and WARP at the top while they are on",
    warnings = "HULL, HOT and LOW POWER on their own, when they happen (the shield bar goes red by itself)",
    fov = "how many degrees off the nose reach the edge of the marker circle",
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
      local reach = math.min(w, h) * 0.34
      local fov = math.max(5, tonumber(s.fov) or 40)
      local rt, up, fw = ship.velocity()
      rt, up, fw = rt or 0, up or 0, fw or 0
      local speed = ship.speed or 0

      -- the edge of what the markers can show: four short arcs' worth of ticks, so it reads as a sight, not a dial
      for a = 0, 315, 45 do
        local ca, sa = math.cos(math.rad(a)), math.sin(math.rad(a))
        d.line(cx + ca * reach, cy + sa * reach, cx + ca * (reach - 6), cy + sa * (reach - 6), dim, 1)
      end
      local mark = nodeui.opt(s.reticle)
      if mark then ui.reticle(d, cx, cy, reach * 0.3, mark, color) end

      if s.path == 1 and speed > 0.5 then
        local retro = fw < 0
        local x, y = project(cx, cy, reach, fov, retro and -rt or rt, retro and -up or up, math.abs(fw))
        path(d, x, y, 5, color, retro)
      end

      local target = s.target == 1 and ship.target or nil
      if target then
        local ok, tr, tu, tf = pcall(function() return target.direction() end)
        if ok and tr then
          local x, y, inside = project(cx, cy, reach, fov, tr, tu, tf)
          if inside then
            ui.reticle(d, x, y, 22, "brackets", t.accent)
          else
            -- an arrow on the edge, pointing the way to turn
            local ax, ay = x - cx, y - cy
            local len = math.max(0.001, math.sqrt(ax * ax + ay * ay))
            ax, ay = ax / len, ay / len
            d.tri(x + ax * 8, y + ay * 8, x - ay * 5, y + ax * 5, x + ay * 5, y - ax * 5, t.accent)
          end
        end
        local x = cx + reach + 12
        d.text(x, cy - 24, string.sub(tostring(target.name), 1, 16), t.accent, 10, "left")
        d.text(x, cy - 11, range(target.distance or 0), color, 16, "left", "display")
        local okc, closing = pcall(function() return target.closing end)
        if okc and closing then d.text(x, cy + 9, string.format("%+d m/s", closing), closing >= 0 and dim or t.warn, 9, "left") end
      elseif s.target == 1 then
        d.text(cx + reach + 12, cy - 6, "NO TARGET", dim, 9, "left")
      end

      if s.speed == 1 then
        local x = cx - reach - 12
        d.text(x, cy - 24, "SPD", dim, 9, "right")
        d.text(x, cy - 13, string.format("%d", speed), color, 18, "right", "display")
        d.text(x, cy + 9, string.format("DRIFT %d", math.sqrt(rt * rt + up * up)), dim, 9, "right")
      end

      if s.bars == 1 then
        local bw = w * 0.2
        bar(d, 10, h - 46, bw, "PWR", ship.power, color, t)
        bar(d, 10, h - 24, bw, "HEAT", ship.heat, color, t, false, true)
        bar(d, w - 10 - bw, h - 46, bw, "HULL", ship.hull, color, t, true)
        bar(d, w - 10 - bw, h - 24, bw, "SHLD", ship.shield, color, t, true)
      end

      if s.lights == 1 then
        if ship.warping then d.text(cx, 6, "WARP", t.accent, 12, "center", "display")
        elseif ship.cruising then d.text(cx, 6, "CRUISE", t.accent, 12, "center", "display") end
      end

      -- One warning at a time, the worst first, flashing.
      local said
      if warn then said = tostring(s.message)
      elseif s.warnings == 1 then
        if (ship.hull or 1) < 0.3 then said = "HULL"
        elseif (ship.heat or 0) > 0.85 then said = "HOT"
        elseif (ship.power or 1) < 0.12 then said = "LOW POWER" end
      end
      if said and math.floor(time() * 3) % 2 == 0 then
        local c = (said == "HOT" or said == "LOW POWER") and t.warn or t.alert
        d.text(cx, 24, said, c, 14, "center", "display")
        d.box(cx - 60, 21, 120, 20, c, 1)
      end
    end or nil)
  end,
}
