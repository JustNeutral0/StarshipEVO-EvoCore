-- walk.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Walks a legged ship: plays this computer's walk clip in step with how fast the ship is really moving over the
-- ground, so the feet don't slide (Locomotion.cs). Every clip but walk is optional; each may be a clip or a pose.
return {
  help = "walks a legged ship: plays the walk clip in step with the ground under it, so the feet don't slide. Standing, running, turning, falling and landing each take a clip or a pose of their own",
  category = "Joints",
  ins = { "stop" },
  outs = { "speed", "grounded", "phase" },
  optional = { "stop" },
  settings = {
    walk = "", idle = "none", run = "none", turn = "none", fall = "none", land = "none",
    stride = 1.5, run_stride = 3, run_at = 5, turn_step = 90, reach = 0.6, weight = 0.15,
  },
  kinds = { stop = "onoff", grounded = "onoff" },
  docs = {
    stop = "on: the walk lets go of the joints",
    walk = "one full stride, as a looping clip",
    idle = "standing still: a clip or a pose",
    run = "one full running stride; it takes over from walk around run_at",
    turn = "stepping round on the spot; walk is used when there is none",
    fall = "in the air: a clip or a pose",
    land = "the dip on touching down: a pose",
    stride = "metres covered by one loop of the walk clip",
    run_stride = "metres covered by one loop of the run clip",
    run_at = "metres a second where walking has become running",
    turn_step = "degrees turned by one loop of the turn clip",
    reach = "metres under the ship that still count as standing on the ground",
    weight = "seconds to take up a change of speed: higher for a heavy machine",
    speed = "metres a second over the ground",
    grounded = "on while it stands on something",
    phase = "how far through the stride, 0 to 1",
  },
  run = function(i, s, state)
    local on = anim ~= nil and i.stop <= 0.5 and s.walk ~= "" and s.walk ~= "none"
    if on and not state.on then
      local o = { walk = s.walk }
      for _, role in ipairs({ "idle", "run", "turn", "fall", "land" }) do
        if s[role] ~= "none" and s[role] ~= "" then o[role] = s[role] end
      end
      for _, n in ipairs({ "stride", "run_stride", "run_at", "turn_step", "reach", "weight" }) do o[n] = tonumber(s[n]) end
      on = pcall(anim.gait, o)
    elseif state.on and not on and anim then
      anim.gait(false)
    end
    state.on = on
    local g = on and anim.gait() or nil
    return { speed = g and g.speed or 0, grounded = g ~= nil and g.grounded, phase = g and g.phase or 0 }
  end,
}
