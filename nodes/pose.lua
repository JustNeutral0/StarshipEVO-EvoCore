-- pose.lua: a stock node (EvoCore; delete it to get the stock one back).
-- Moves the joints to one of this computer's poses (captured on its Anim tab), from wherever they are. With a second
-- pose to go back to, one switch works a door, a ramp or folding wings.
return {
  help = "moves the joints to a pose from this computer's Anim tab, from wherever they are. Pick a second pose to go back to when the signal goes off: one switch for a door or folding wings",
  category = "Joints",
  ins = { "go" },
  outs = { "moving" },
  settings = { pose = "", back = "none", seconds = 1, ease = "smooth" },
  choices = { ease = { "smooth", "linear", "in", "out", "step" } },
  kinds = { go = "onoff", moving = "onoff" },
  docs = {
    go = "on: the joints move to the pose",
    pose = "which pose, from this computer's Anim tab",
    back = "the pose to move to when go turns off; none leaves the joints where they are",
    seconds = "how long the move takes",
    ease = "smooth starts and stops gently, linear is an even speed, in starts slow, out ends slow, step jumps at the end",
    moving = "on while the joints are on their way",
  },
  run = function(i, s, state)
    local on = i.go > 0.5
    local was = state.on
    state.on = on
    if not anim or s.pose == "" then return false end
    local to
    if on and not was then to = s.pose
    elseif was and not on and s.back ~= "none" and s.back ~= "" then to = s.back end
    if to then
      state.to = to
      pcall(anim.pose, to, tonumber(s.seconds) or 1, s.ease)
    end
    return state.to ~= nil and anim.playing("@pose " .. state.to)
  end,
}
