# Choreographed scenes (`.vcd`), notes for later

From one file of the owner's Black Mesa (`scenes/c0a0a/sci3132_inbound_conversation.vcd`, 2026-12-30; not in the repo, it's game content) and SDK 2013 `choreoscene.cpp`/`choreoevent.cpp`.
Nothing reads these yet. `SourceImporter.Cli get <gameinfo> <path>` copies one out of a game. Black Mesa ships them as text; HL2 packs compiled ones in `scenes/scenes.image`.

`logic_choreographed_scene`: `SceneFile`, `target1`-`target8` (entities the scene calls `!target1`...), `busyactor`; inputs `Start`, `Cancel`, `Pause`, `Resume`; output `OnStart`, `OnCompletion`, `OnTrigger1`-`16`.

Text format: `actor "<targetname>" { channel "<label>" { event <type> "<label>" { ... } } }`, then editor settings. Tokens like KeyValues, but an event's `time <start> <end>` (seconds, end -1 = no
end) and `event_ramp { <time> <0-1> ... }` (strength over the event's own time) hold bare number pairs, so the KeyValues reader can't take it.

| Event | `param` | Needs |
|---|---|---|
| `speak` | soundscript entry (none in this file: these two only move their lips) | sound on the actor; `MapSounds` has to collect the names |
| `moveto` | target, `param2` = "Walk"/"Run" | `CharacterLogic.GoTo` |
| `face`, `lookat` | who or what | turning works (`Face`); heads need a bone layer |
| `sequence` | sequence name | a clip, as in `scripted_sequence` |
| `gesture` | sequence name, usually additive; `absolutetags` stretch it between "apex", "loop", "end"; `sequenceduration` = unstretched length | additive sequences baked onto the idle pose |
| `flexanimation`, `expression` | curves per flex controller | faces: flexes on skinned characters |
| `firetrigger` | output number | `OnTrigger<n>` |

Plan: `speak`, `moveto`, `face`, `sequence`, `firetrigger` first; then gestures baked over idle; heads and faces last.
