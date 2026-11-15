-- helm.lua: a stock node (EvoCore; delete it to get the stock one back).
-- The helm cable. One link between a Spaceship Computer and this Lua Computer arrives here as a single bundle:
-- who is at the helm, what they are pushing, and the ship's own state as its computer knows it. Wire the bundle to
-- an unbundle part to use any of it, and through a bundle part to the ctrl connector to send controls back.
-- It mounts on the board's input edge and it is a thick cable: four squares of the edge. Without the link the
-- bundle is empty.
return {
  help = "the helm cable: link a Spaceship Computer with this computer and everything it knows arrives as one bundle. Wire it to an unbundle part to use it",
  category = "Ship",
  ins = {},
  outs = { "bundle" },
  settings = {},
  kinds = { bundle = "bundle" },
  labels = { bundle = "bundle" },
  docs = { bundle = "everything the helm carries, on one wire: unbundle it to use the values" },
  run = function(i, s, state)
    local on = helm.linked
    local right, up, forward = helm.move()
    local pitch, yaw, roll = helm.turn()
    local b = { helm = true, linked = on, pilot = helm.pilot, forward = forward, right = right, up = up,
                pitch = pitch, yaw = yaw, roll = roll }
    if on then
      b.boosting = helm.mode == "boost"
      -- the yoke's own buttons, where a Flight Yoke is linked with this computer
      b.yoke = helm.yoke
      for _, name in ipairs({ "fire", "fire2", "gear", "hotkey1", "hotkey2", "hotkey3", "hotkey4" }) do b[name] = helm.button(name) end
      b.speed, b.heading, b.altitude = ship.speed, ship.heading, ship.altitude
      b.fuel, b.power, b.heat, b.hull, b.shield = ship.fuel, ship.power, ship.heat, ship.hull, ship.shield
      b.cruising, b.warping, b.stalled, b.autopilot = ship.cruising, ship.warping, ship.stalled, pilot.autopilot
      local vr, vu = ship.velocity()
      b.drift = math.sqrt((vr or 0) ^ 2 + (vu or 0) ^ 2)
      local t = ship.target
      b.target = t ~= nil
      if t then
        b.target_range = t.distance
        local ok, closing = pcall(function() return t.closing end)
        b.target_closing = ok and closing or 0
      end
    end
    return { bundle = b }
  end,
}
