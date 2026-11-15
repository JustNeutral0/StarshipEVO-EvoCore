-- flight.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Where a bundle ends: the control out, to a control block (a Flight Yoke or a joystick: one block type in the game). Wire a bundle in and whoever flies from the seat gets its controls: forward, right,
-- up, pitch, yaw and roll are what the ship should do in all, so the helm's bundle wired straight here changes
-- nothing, and a value put on the bundle with a bundle part takes that control over. boost and cruise switch the
-- drive when a bundle part sets them. It mounts on the board's output edge. Link a yoke or joystick with this Lua
-- Computer and only the pilot at that yoke is flown this way; with no yoke linked it acts for whoever flies the
-- linked ship computer. The game's autopilot overrides it.
return {
  title = "ctrl",
  help = "where the bundle ends: the control out. Its controls fly the ship for whoever flies from the yoke or joystick linked with this computer. The helm's bundle straight in changes nothing; a bundle part on the way takes a control over",
  category = "Ship",
  ins = { "bundle" },
  outs = {},
  settings = {},
  kinds = { bundle = "bundle" },
  labels = { bundle = "bundle" },
  docs = { bundle = "the bundle to fly with: the helm's bundle, with what bundle parts have set on the way" },
  run = function(i, s, state)
    local b = i.bundle
    if not helm.linked or not helm.pilot or type(b) ~= "table" then
      if state.held then pilot.release(); state.held = false end
      return
    end
    -- what the pilot is pushing already: only the difference is added
    local pr, pu, pf = helm.move()
    local pp, py, pl = helm.turn()
    local function d(want, have) if want == nil then return 0 end return want - (have or 0) end
    pilot.move(d(b.right, pr), d(b.up, pu), d(b.forward, pf))
    pilot.turn(d(b.pitch, pp), d(b.yaw, py), d(b.roll, pl))
    -- one drive mode at a time, and only when something has set it: cruise wins over boost
    if b.cruise == true then pilot.mode = "cruise"
    elseif b.boost == true then pilot.mode = "boost"
    elseif b.cruise == false or b.boost == false then pilot.mode = "standard" end
    state.held = true
  end,
}
