-- unbundle.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Takes values off a bundle: wire a bundle in (the helm's, or one from another computer), tick what you want, and
-- each becomes a pin. The bundle itself carries on out the other side unchanged, so parts sit in a line along it.
-- The seat's keys come off here too. `fields` is for names of your own, the ones a bundle part put on.
return {
  help = "takes values off a bundle: wire a bundle in (the helm's, or another computer's), tick what you want, and each becomes a pin. The bundle carries on out the other side",
  category = "Ship",
  ins = { "bundle" },
  outs = { "out", "$values", "$keys", "$fields" },
  settings = { values = "pilot, forward", keys = "none", fields = "none" },
  kinds = { bundle = "bundle", out = "bundle", linked = "onoff", pilot = "onoff", boosting = "onoff", cruising = "onoff", warping = "onoff",
            stalled = "onoff", autopilot = "onoff", target = "onoff",
            yoke = "onoff", fire = "onoff", fire2 = "onoff", gear = "onoff", hotkey1 = "onoff", hotkey2 = "onoff", hotkey3 = "onoff", hotkey4 = "onoff",
            fuel = "level", power = "level", heat = "level", hull = "level", shield = "level" },
  labels = { bundle = "bundle", out = "bundle" },
  pick = {
    values = { "linked", "pilot", "forward", "right", "up", "pitch", "yaw", "roll", "boosting",
               "speed", "drift", "heading", "altitude", "fuel", "power", "heat", "hull", "shield",
               "cruising", "warping", "stalled", "autopilot", "target", "target_range", "target_closing",
               "yoke", "fire", "fire2", "gear", "hotkey1", "hotkey2", "hotkey3", "hotkey4" },
    keys = { "q", "e", "r", "t", "y", "u", "i", "o", "p", "f", "g", "h", "j", "k", "l", "z", "x", "c", "v", "b", "n", "m",
             "space", "tab", "f1", "f2", "f3", "f4", "f5", "f6", "f7", "f8", "f9", "f10", "f11", "f12" },
  },
  docs = {
    bundle = "the bundle to take values from",
    fields = "names of your own to take off, the ones a bundle part put on (commas between), or none",
    out = "the same bundle, carried on for the next part",
    values = "what to take out: tick them in the list (right-click the part to open it). Each becomes a pin",
    keys = "keys that belong to the seat: tick them in the list. Each is 1 while it is held and someone is flying from that helm",
    linked = "1 while a ship computer is linked with this computer", pilot = "1 while someone is flying from it",
    forward = "the pilot's forward and back, -1 to 1", right = "strafe right and left, -1 to 1", up = "up and down, -1 to 1",
    pitch = "the pilot's nose up and down, -1 to 1", yaw = "turn right and left, -1 to 1", roll = "roll, -1 to 1",
    boosting = "1 while the drive is boosting",
    speed = "the ship's speed, m/s", drift = "how fast it is sliding sideways, m/s", heading = "its heading, degrees",
    altitude = "height over the nearest planet, metres",
    fuel = "fuel, 0 to 1", power = "stored power, 0 to 1", heat = "heat, 0 to 1", hull = "hull, 0 to 1", shield = "shield, 0 to 1",
    cruising = "1 while in light cruise", warping = "1 while warping", stalled = "1 while out of power",
    autopilot = "1 while the game's autopilot has the ship",
    yoke = "1 while a Flight Yoke is linked with this computer",
    fire = "the yoke's fire button, 1 while held", fire2 = "the yoke's second fire button", gear = "the yoke's landing gear button",
    hotkey1 = "the yoke's hotkey 1, 1 while held", hotkey2 = "hotkey 2", hotkey3 = "hotkey 3", hotkey4 = "hotkey 4",
    target = "1 while a target is selected", target_range = "metres to it", target_closing = "how fast the gap is closing, m/s",
  },
  run = function(i, s, state)
    local b = type(i.bundle) == "table" and i.bundle or {}
    local r = {}
    for k, v in pairs(b) do r[k] = v end
    for name in string.gmatch(string.lower(tostring(s.keys)), "[^,%s]+") do
      if name ~= "none" and r[name] == nil then
        local ok, held = pcall(function() return b.helm and helm.key(name) end)
        r[name] = ok and held or false
      end
    end
    r.out = i.bundle
    return r
  end,
}
