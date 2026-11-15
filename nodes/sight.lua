-- sight.lua: a stock Display node (EvoCore; delete it to get the stock one back).
-- A HUD element: the space fighter's sight on its own. A circle of ticks stands for so many degrees off the nose;
-- inside it ride the flight path marker (the way the ship is really moving) and a marker on the selected target,
-- which becomes an arrow on the edge when the target is outside. It reads the ship itself. Lines only.
local function project(cx, cy, reach, fov, rt, up, fw)
  local px, py
  if fw > 0 then
    px = math.deg(math.atan(rt / fw)) / fov * reach
    py = -math.deg(math.atan(up / fw)) / fov * reach
  else
    px, py = rt * reach * 4, -up * reach * 4
    if math.abs(px) + math.abs(py) < 0.001 then py = reach end
  end
  local len = math.sqrt(px * px + py * py)
  local inside = fw > 0 and len <= reach
  if not inside then
    local k = reach / math.max(len, 0.001)
    px, py = px * k, py * k
  end
  return cx + px, cy + py, inside
end

return {
  help = "a HUD element: a sight with the flight path marker and a marker on your target (an arrow at the edge when it is outside). Place and size it in the preview's layout view",
  category = "Display",
  declares = { displays = "screen" },
  ins = { "hide" },
  outs = {},
  settings = { x = 160, y = 120, r = 80, fov = 40, path = 1, target = 1, ticks = 1, color = "theme", screen = 1 },
  optional = { "hide" },
  kinds = { hide = "onoff" },
  choices = { path = { 0, 1 }, target = { 0, 1 }, ticks = { 0, 1 } },
  docs = {
    hide = "on: not drawn",
    x = "centre", y = "centre", r = "how far out the edge is",
    fov = "how many degrees off the nose reach the edge",
    path = "the flight path marker: the way the ship is really moving (a cross in it when that is backwards)",
    target = "a marker on the selected target, or an arrow at the edge towards it",
    ticks = "the ring of ticks at the edge",
    color = "a colour name or #rrggbb (theme: the usual green)",
    screen = "which monitor: 1, 2... or a display port's name",
  },
  run = function(i, s, state)
    nodeui.draw(state, s.screen, 1, i.hide <= 0.5 and function(d)
      local t = ui.theme
      local color = nodeui.opt(s.color) or t.fg
      local cx, cy, reach = s.x, s.y, s.r
      local fov = math.max(5, tonumber(s.fov) or 40)
      if s.ticks == 1 then
        for a = 0, 315, 45 do
          local ca, sa = math.cos(math.rad(a)), math.sin(math.rad(a))
          d.line(cx + ca * reach, cy + sa * reach, cx + ca * (reach - 6), cy + sa * (reach - 6), t.muted, 1)
        end
      end
      if s.path == 1 and (ship.speed or 0) > 0.5 then
        local rt, up, fw = ship.velocity()
        rt, up, fw = rt or 0, up or 0, fw or 0
        local retro = fw < 0
        local x, y = project(cx, cy, reach, fov, retro and -rt or rt, retro and -up or up, math.abs(fw))
        local r = 5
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
      local target = s.target == 1 and ship.target or nil
      if target then
        local ok, tr, tu, tf = pcall(function() return target.direction() end)
        if ok and tr then
          local x, y, inside = project(cx, cy, reach, fov, tr, tu, tf)
          if inside then
            ui.reticle(d, x, y, 22, "brackets", t.accent)
          else
            local ax, ay = x - cx, y - cy
            local len = math.max(0.001, math.sqrt(ax * ax + ay * ay))
            ax, ay = ax / len, ay / len
            d.tri(x + ax * 8, y + ay * 8, x - ay * 5, y + ax * 5, x + ay * 5, y - ax * 5, t.accent)
          end
        end
      end
    end or nil)
  end,
}
