-- throttle.lua: a stock node (EvoCore; delete it to get the stock one back).
-- A throttle that stays where you put it: pushing moves it up or down, letting go leaves it there.
return {
  help = "a set-and-hold throttle: push moves it up or down and it stays where you leave it; zero drops it to nothing",
  category = "Ship",
  ins = { "push", "zero" },
  outs = { "out" },
  settings = { rate = 0.5, reverse = 0 },
  optional = { "zero" },
  kinds = { zero = "onoff" },
  labels = { push = "stick", out = "throttle" },
  choices = { reverse = { 0, 1 } },
  docs = {
    push = "-1 to 1: how hard it is being moved (the helm's forward)", zero = "on: back to 0 at once",
    out = "where the throttle stands",
    rate = "how much of its travel it moves in a second at full push",
    reverse = "1: it can go below 0, down to -1, for reverse",
  },
  run = function(i, s, state)
    local dt = math.min(nodeui.dt(state), 0.5)
    local v = (state.v or 0) + i.push * s.rate * dt
    local lo = s.reverse == 1 and -1 or 0
    if v < lo then v = lo elseif v > 1 then v = 1 end
    if i.zero > 0.5 then v = 0 end
    state.v = v
    return v
  end,
}
