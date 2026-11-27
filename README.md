# Endless Mode for Slay the Spire 2

Keep climbing after the Architect. You go back to Act 1 with your deck, relics, gold and potions. The acts, maps
and encounters are re-rolled, and enemies get stronger with every loop. Works solo and in co-op.

This is a rewrite of [Endless Mode by Natsuki](https://steamcommunity.com/sharedfiles/filedetails/?id=3747729740)
([MIT source](https://github.com/s1f102500012/sts2mod)) for game version **0.114**. The rules are unchanged. It
loads saves from the original mod, and its mod ID, Harmony ID and public API are the same, so mods that integrate
with Endless Mode (HextechRunes, CustomDifficulty) keep working.

## How it plays

When you beat the final boss, the Architect offers **Enter Endless Mode** next to the usual *Proceed*:

| Loop | Every player receives |
|---|---|
| each loop | **Plague Spear**: enemies deal +50% attack damage per stack. **Plague Shield**: enemies get +75% max HP, block and healing per stack. |
| 1 | **Mimic Infestation**: treasure rooms become elites, and elites drop no relics. A Treasure Map site is spared. |
| 2 | **Time Maze**: at most 15 cards per turn. |
| 3 | **Muzzle**: max HP can't increase, and healing is halved. |
| 4+ | **Horrible Trophy**: one more Enthralled curse each loop. |

You set the percentages and turn the curse relics on or off in the **Endless Mode Config** panel on the character
select screen. In co-op the host's settings apply, and the game continues only once **every** player has voted for
it. If anyone picks *Proceed* instead, the vote is cancelled and the run ends normally.

Later loops open with the ancient **Darv** if you have unlocked him. Otherwise they open on a normal first floor,
because a second Neow would reset your HP and replay the run start.

## What was broken in the original, and what changed

| Problem | Fix |
|---|---|
| Co-op: if the host died, enemies stopped scaling. | Scaling lives in a run modifier that is saved with the run and works whoever is alive. The Plague relics only display it. |
| Co-op: one player choosing Endless and another Proceed desynced or crashed the game. Each client builds its own Architect dialogue, so the event choice indexes differed. | The choice is never sent as an event option. It is a vote in the host-ordered action queue, like the vanilla act-change vote, and the host starts the loop for everyone. |
| Co-op: after a loop, a teammate's shop purchases, rest choices and Neow picks were applied too early (lost purchases, desyncs). | The message buffer forgets old locations from the previous loop. |
| Treasure relics changed after a reload or rejoin. | The run RNG is re-seeded in place, so every synchronizer keeps working on the same RNG. |
| After a few loops every relic reward was a Circlet, and unbought shop relics were gone for good. | Relic pools are refilled each loop with every relic you don't own. |
| Ancients offered relics you already had. A second Pael's Wing (or Driftwood plus Pael's Wing) soft-locked card rewards. | Owned relics are filtered from ancients in loops, and card rewards never get more alternatives than the screen supports. |
| Act 1 replayed Neow. | Darv, or a normal first floor (see above). |
| Test Subject revives, Tough Egg hatchlings and Decimillipede segments were unscaled or scaled twice. | Each enemy is scaled once, including mid-fight max-HP changes. |
| Dread mode lost its dominion in loops, and the run timer stayed frozen. | Loops use the game's own act entry, so every act-entry hook runs, and the timer is restarted. |
| Mimic Infestation ate the 600 gold from the Treasure Map. | The marked site stays a treasure room. |
| Lag late in long runs. | No per-creature bookkeeping that grows with the run. |

Endless is not offered in Blitz, the same as the original mod.

**Run history.** Map history and score restart with each loop. The total floor count across loops is kept and
exposed to other mods.

**Victory.** Continuing means the run hasn't been won yet. Choosing *Proceed* at a later Architect records the win.

## Install

Copy `EndlessMode.dll`, `EndlessMode.pck` and `EndlessMode.json` into
`Slay the Spire 2.app/Contents/MacOS/mods/EndlessMode/` (on Windows, `Slay the Spire 2/mods/EndlessMode/`), then
enable mods in the game. Its version is higher than the Workshop "Endless Mode", so if both are installed the game
uses this one. In co-op every player needs the same version.

## Build

```sh
tools/build.sh            # dist/EndlessMode/{dll,pck,json}
tools/build.sh --deploy   # also copies into the game's mods folder
```

This needs the .NET 9 SDK and the game installed. The game's own binary packs the `.pck`, and nothing from the game
is copied into the output.

## Automated test

```sh
tools/lab/run_lab.sh --max-loops 2                  # full climbs through the Architect, twice
tools/lab/run_lab.sh --start-loop 3 --max-loops 4   # start as loop 3 (all curse relics), then loop into 4
```

```sh
tools/lab/run_mplab.sh                              # co-op: two local clients vote, loop twice, fight a Test Subject
```

The co-op test runs a host and a client on 127.0.0.1. It checks that both peers start every loop in identical state
and go through identical enemy HP values. In the solo tests, the game's AutoSlay bot plays the run headless. The test-only driver in `tools/lab/EndlessLab` picks Endless at the
Architect and logs every loop and every combat's enemy HP. The game runs with Steam disabled and a throwaway HOME,
so your saves, settings and Steam Cloud are never touched. The driver is removed from the mods folder afterwards.

## License

MIT. See [LICENSE](LICENSE). Relic art is from the original mod.
