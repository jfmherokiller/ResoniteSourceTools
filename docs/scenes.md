# Choreographed scenes (`.vcd`)

`logic_choreographed_scene` plays them: speech, gestures and walks of several people on one clock. Written 2026-12-30 from SDK 2013 (`sceneentity.cpp`, `choreoscene.cpp`, `choreoevent.cpp`,
`SceneImageFile.h`, `bone_setup.cpp`) and one file of the owner's Black Mesa (`sci3132_inbound_conversation.vcd`; not in the repo, it's game content). **Not seen in Resonite yet.** Checked on
made-up text and compiled files, by playing that one real file in `bm_c0a0a` (with made-up clip lengths), and by rendering two of Alyx's gestures over her idle. No real `scenes.image` has been read: `InstalledMapsHaveTheirScenes` does that on
the owner's machine.

| Part | Where |
|---|---|
| Files: text, or compiled in `scenes/scenes.image` (entries by CRC-32 of the lower-case path with `\`, maybe LZMA) | `SourceFormats/Choreo/ChoreoScene.cs` (`SceneFiles`) |
| Which scenes a map names; saved in the logic data | `SourceImport/MapScenes.cs`, `MapLogicData.Scenes`, `LogicOptions.Scene` |
| Playing | `SourcePack.HalfLife2/Scenes.cs` (`SceneLogic`) |
| Gestures: additive or weighted sequences and their auto layers, baked over another sequence as clips named `ACT_IDLE+g_wave` | `SourceFormats/Models/GestureLayers.cs`, `ModelAnimations.SampleNamed` |
| Which clips a map needs: every gesture over every sequence its actor may be in | `MapSequences.Read` |

Keys: `SceneFile`, `target1`-`target8` (the scene calls them `!target1`...); inputs `Start`, `Cancel`, `Pause`, `Resume`; outputs `OnStart`, `OnCompletion`, `OnCanceled`, `OnTrigger1`-`16`.

Text format: `actor "<targetname>" { channel "<label>" { event <type> "<label>" { ... } } }`, then editor settings. Tokens like KeyValues, but an event's `time <start> <end>` (seconds, end -1 = no
end) and `event_ramp { <time> <0-1> ... }` (strength over the event's own time) hold bare number pairs, so the KeyValues reader can't take it.

An event, channel or actor with `active "0"` is left out.

| Event | `param` | Done |
|---|---|---|
| `speak` | soundscript entry | yes, from 64 units above the feet; the player's own lines (INFRA) without a place; no subtitles or lips |
| `moveto` | target, `param2` = "Walk", "Run" or a sequence ("Walk_All_Moderate"), `distancetotarget` | yes, also up to the player (48 units if the scene names no distance); with `resumecondition` the scene waits for the arrival. Not for characters a `scripted_sequence` holds |
| `face` | who or what | the whole body turns once; one that comes up on the way is done on arrival |
| `sequence` | sequence name | yes, then back to what they did before |
| `gesture` | sequence name or activity | yes, one at a time (the newest wins), stretched evenly to its length (`absolutetags` ignored), not while walking |
| `firetrigger` | output number | yes |
| `loop` | time to go back to, `loopcount` (-1 = for ever) | yes |
| `lookat`, `expression`, `flexanimation` | who; curves per flex controller | no: needs heads and faces on skinned characters |
| `section` | "automate resume/cancel <seconds>": pause that long; everything else ("noaction", no delay): only wait for events with "resume condition" that are under way, then go on | yes (moves only). The input `Pause` is what holds a scene until `Resume` |
| `interrupt`, `subscene`, `generic`, ramps, `busyactor` | | no |

## The owner's Black Mesa files (2026-12-30: 2,605 scenes, scanned once, not in the repo)

All read. Events: expression 5,313; gesture 4,007 (361 different with `sequence`; the ten most used make up half); speak 3,629 (115 name sounds that aren't in Black Mesa's scripts); lookat 3,337; flexanimation 2,458; face 846; firetrigger 439; moveto 394 (38 to the player); interrupt 117; section 82; loop 58; sequence 32; generic 13 ("AI_DISABLEAI" and the like).
So faces and heads are what's missing most. With its real scenes, `bm_c0a0b` runs to its end: the guard's scene opens the last gate and the level changes after 187 s.

The log says which scenes start, how long they are, who is missing from the map, each line spoken, and gestures that had no clip.
