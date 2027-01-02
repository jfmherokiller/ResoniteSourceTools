# Test commands

Run everything from the repo folder:

```
cd /mnt/steamdrive/modelStuff/AIHelpers/ResoniteSourceTools
```

## 1. Update (close Resonite first)

```
git pull && scripts/install-mod.sh
```

If something looks wrong with the install, this only checks and changes nothing:

```
scripts/install-mod.sh --check
```

## 2. Send results (after playing, before the next start of Resonite)

Packs the logs, the list of missing features and sample files into `resonite-report.tar.gz`:

```
scripts/collect-report.sh
```

If a map failed completely (it couldn't be imported, or Resonite died on it), the map itself is in the report too, which can make it 50 MB or more. Start Resonite once more before collecting: only then does the mod notice that it died. Without the maps:

```
scripts/collect-report.sh --no-maps
```

If Resonite itself hung or crashed, add its own logs (addresses and IDs are blanked, but names can still be in there):

```
scripts/collect-report.sh --resonite-log
```

Did the mod itself notice a problem?

```
grep CHECK ~/.local/share/ResoniteSourceTools/logs/latest.log
```

Watch the log live while playing, in a second terminal:

```
tail -F ~/.local/share/ResoniteSourceTools/logs/latest.log
```

Read the list of what's missing:

```
less ~/.local/share/ResoniteSourceTools/logs/coverage.md
```

## 3. Settings (close Resonite first)

```
scripts/setting.sh
scripts/setting.sh Maps.Characters false
scripts/setting.sh Maps.Characters true
```

| Setting | Turn off when |
|---|---|
| `Maps.Characters` | FPS is low with many people: they become statues |
| `Maps.PrepareNextMap` | Resonite stutters for a minute after a map has loaded |
| `Maps.NextMap` | maps shouldn't change by themselves |
| `Maps.Sounds`, `Maps.Decals`, `Maps.Glows`, `Maps.Physics` | you want to compare without them |
| `Maps.Subtitles` | you don't want what people say written at the bottom |
| `Maps.Logic` | the map should only stand there |

`scripts/setting.sh General.Language russian` shows a game's texts in another language, if it has it; `english` is the default.

## 4. Check my games (no Resonite needed)

Everything, a few minutes:

```
dotnet test --nologo
```

Only the parts that read your installed games' scenes, sounds and people. Paste me the output:

```
dotnet test --nologo --filter "InstalledMapsHaveTheirScenes|InstalledMapsHaveTheirSounds|InstalledMapsHaveTheirCharacters" --logger "console;verbosity=detailed"
```

Copy one file out of a game, to look at or send:

```
dotnet run --project src/SourceImporter.Cli -- get "/mnt/steamdrive/SteamLibrary/steamapps/common/Black Mesa/bms/gameinfo.txt" scenes/c0a0b/lockguard_inbound2_openlock.vcd
```

Why does something look wrong? Prints what the game says about a model's materials and what the converter makes of them; paste the text. For example the front of the soda machine at the station:

```
dotnet run --project src/SourceImporter.Cli -- look "/mnt/steamdrive/SteamLibrary/steamapps/common/Half-Life 2/hl2/gameinfo.txt" models/props_interiors/vendingmachinesoda01a_door.mdl models/props_interiors/vendingmachinesoda01a.mdl props/plasticpopmachine001a
```

## 5. Start fresh

Deletes the converted maps (safe, they're made again; close Resonite first):

```
rm -r ~/.local/share/ResoniteSourceTools/cache
```

## What to test now

Note the time when something odd happens ("9:15, guard walked through a wall"): every log line has one.

- [ ] **Lost Coast** (`d2_lostcoast`): you wake up on the beach, and your own view comes back after the opening. Weapons and boxes lie around. In the church the doors are blown in; from the top, canisters fly at the village.
- [ ] **The start of Episode One** (`ep1_citadel_00`): the intro should run by itself until you lie under the rubble and Dog digs you out; then your own view comes back outside. Later Dog throws the van over the gate: use the van (point at it), and you should see from its seat while he throws it, then stand next to it at the end. If the picture stays the same for more than a minute, tell me which one it was.
- [ ] **Episode One** (`ep1_citadel_01`): does Alyx follow you, run when you are far off, and stop next to you instead of inside you?
- [ ] **Episode Two** (`ep2_outland_01`): about 12 seconds of opening, then your own view in the train car; Alyx follows after she has got you out.
- [ ] **Episode Two's boulders** (`ep2_outland_01`): two big rocks sit on the cliff above the gated tunnel. They should stay there until Alyx has watched the Citadel and the bridge breaks, then roll down and break the fence. If they hang there after the bridge fell, send a report: it has a line `physbox.rock.01a … was let go`.
- [ ] **Portal's first chamber** (`testchmb_a_00`), new:
      1. You wake up in the glass room and get out of bed; then the view is your own. About a minute later two portals open, blue outside and orange inside.
      2. Look through the orange one: you should see the room outside from the blue one, as through a window, and it should fit when you move your head. **If the picture is turned round, upside down or empty, send a screenshot**: that's the part I couldn't try here.
      3. Walk through. You should come out of the blue one, facing away from it, on the floor.
      4. Put the cube on the big button: the door opens. Take the cube through the shimmering field: it disappears, and a new one drops.
      5. After the lift, in the second room, the blue portal jumps to another spot every five seconds and the orange one shows where it leads.
      6. In the second room all three blue portals lie flat on their wall, inside their frames. Hold the cube into a portal and let go: it comes out of the other one. Do it again just as the portal closes: the cube is back in front of the wall.
      7. The cube waits above the closed hatch until you come into the room behind the glass, then drops; the next one stays up there.
      8. Throw a cube into a portal. If a guest is there, let them walk through too.
- [ ] **Held things and walls** (any map with a loose box; `testchmb_a_00`): push a box into a wall, along it, into the floor and a closed door: it stops while your hand goes on, without trembling. Pull it back, turn it, pull it closer with the laser: it follows as before. Hold the cube into an open portal: it goes in. Throw it.
- [ ] **Portal's big buttons** (`testchmb_a_00`): stand still, walk about and stand at the edge: it stays down as long as you are on it. Then a lift, a portal and the way into the next map, since where your feet are counts for all of them.
- [ ] **Portal gun** (`testchmb_a_01`): the gun on its pedestal turns and makes blue portals; go through the orange one when it leads there, and walk up to the gun. It should be in your hand, pointing ahead. Shoot walls, the floor and metal (metal refuses). Go through, also through the floor. Then finish the chamber: the gun comes along to `testchmb_a_02`.
- [ ] **No grey screen** (`infra_c2_m1_reserve1`): you see the map at once, and its colours change a little when the tables are loaded.
- [ ] **KAYF-LIFE** (`d1_trainstation_01` in its `klall/maps`): the story scrolls past in English. Wait for it: after about two and a half minutes you are on the train. The voices are Russian (the game has no others), with English subtitles at the bottom. Readable, in the way, too small? In the storage room after Barney, throw the suitcase or a crate at the window, or ram it in. The big screen in the station shows the speaker, upright and once.
- [ ] **Reflections in Black Mesa and INFRA** (`bm_c1a0a`, `infra_c1_m1_office`): metal, glass and polished floors reflect the room around them. Too strong, too weak, wrong colours?
- [ ] **Glass and force fields** (`ml05_xblah_abridged`, `testchmb_a_06`): the view through them is bent a little and tinted, not white.
- [ ] **Crowbar** (`d1_canals_01`): it lies where you start. Left click swings, in VR also a real swing. Break the boards across the way.
- [ ] **Gravity gun** (`d1_town_01`): you start next to it. R takes something and drops it, left click shoots it off. Shoot a crate at boards. Change weapons in the context menu (T or middle click).
- [ ] **Portals on pillars** (`testchmb_a_06`): shoot the light fronts of the pillars that come out of the wall. The portal holds, and moves with the pillar. Go through it, also while it moves.
- [ ] **Energy pellet** (`testchmb_a_03`): a glowing ball comes out of the launcher in the ceiling and bounces up and down. Put the blue portal above the catcher, so that it comes out of there: the catcher closes and the lift goes. The second room the same way.
- [ ] **Catwalk** (`bm_c1a1d`): a few seconds after the crates catch fire all three explode, the floor under them goes and the catwalk falls.
- [ ] **White screen** (`bm_c1a1a`): at the headcrab's green portal the picture goes white for less than a second; after the lift has crashed, go down the shaft: dust, but you can see through it. If it's white anywhere else, note the time on the clock.
- [ ] **Entropy: Zero 2's intro** (`ez2_intro`): after the title, about two minutes in, `ez2_c1_1` loads by itself.
- [ ] **Portal's clock** (`testchmb_a_00`): both clocks show 01:00:00:00, start about 7 seconds after you enter the map, and count down to zero, when the portal opens.
- [ ] **Colours** (`testchmb_a_00`, `ep2_outland_01`, `bm_c0a0a`): the map should have a slight tint a few seconds after it loads, and not get much darker or brighter. Compare with `scripts/setting.sh Maps.ColorCorrection false`. What the mod found: `grep -iE "colour filter|colour correction|colour tables" ~/.local/share/ResoniteSourceTools/logs/latest.log`
- [ ] **The finale** (`d3_breen_01`): you should see from inside the pod at once, be carried up into Dr. Breen's office (about 8 seconds), and then see the whole scene, about four and a half minutes, as the arm turns you to whoever speaks. Mossman lets you out at the end. Do you see what you should, and do you stand in the office afterwards? Is the floating screen used in a headset?
- [ ] **Police cars** (`d1_trainstation_04`): when the chase reaches the windows over the street, two police cars come, one after the other. Do they face the way they drive, stand on the street, and sound like engines?
- [ ] **INFRA's slides** (`infra_c1_m1_office`): the picture on the wall of the meeting room, and whether it changes as the meeting goes on.
- [ ] **Stars and scanners**: white stars fly at you in the G-Man's opening of `d1_trainstation_01`; in `d1_canals_01` swarms circle the Citadel far away.
- [ ] **Portal 2's door sign** (`sp_a1_intro1`, the first test chamber; the map is converted anew once): put the cube on the button. The dotted line from the button and the sign by the door should turn from blue to orange when the door opens, and back when it shuts.
- [ ] **Breaking ropes** (`bm_c1a1a`): right at the start in the wrecked test chamber, look up: a cable under the ceiling should let go and hang straight down.
- [ ] **Half-Life 2's opening** (`d1_trainstation_01`; the map is converted anew once), on a monitor. Seconds after the start: 11 the G-Man's eye, very near, zooming out slowly; 15 to 17 a flash like a negative; 23 to 36 his mouth, and behind it **the old test chamber turning past**; 37 to 50 his cheek and **a flight up the Citadel**, grey at first; 51 to 61 his face and **the train from outside**, which then remains alone; a white flash, and you sit in the train. No sky anywhere, black behind him. His face was doubled and mirrored until Build 46; once is right. **Is the Citadel there between 37 and 50 seconds?** The log says "second camera at ..." for each of the three places. Is a picture too bright, too dark, upside down or only in part of the window? In a headset: the same on the floating screen. The log says "pictures of cameras fill the window" and "lays what ... sees over it". The streaks of light flying past are still missing.
- [ ] **The Breen poster** (`d1_trainstation_04`, the underground room with Alyx; the map is converted anew once): it hangs on the secret door and slides away with it. In `d1_trainstation_01` the train's windows have cracks.
- [ ] **Black Mesa's lamps** (maps are converted anew once): stand in the control room of `bm_c1a0b` and in a corridor of `bm_c1a0a`, and compare with the game from the same spot. A screenshot of each helps most: how bright these lamps should be is a guess. In `bm_c1a1a`, do lamps flicker and the alarm lights go on?
- [ ] **Black Mesa's portals** (`bm_c1a0b`): during the cascade, green flashes should go off all over the test chamber, and four vortigaunts stand on the walkways after them. In `bm_c1a1a` a headcrab comes out of one in the tube.
- [ ] **The swings** (`d1_trainstation_02`): bump into them or push them. They should swing on their chains and not fly off.
- [ ] **INFRA's fuse boxes**: only fuses go in, nothing else you hold against them. Is there music in the reactor?
- [ ] **The mud bridge** (`d1_canals_01a`): when it gives way its boards fall, and the game must not crash there.
- [ ] **Helicopters** (`d1_canals_01`, `d1_canals_01a`): one flies past overhead at some places. To see: whether the rotors turn and whether it can be heard.
- [ ] **The coloured art piece** in the hall of `infra_c1_m1_office`: its lamps fade from one colour to another every few seconds.
- [ ] **Portal 2's opening** (`sp_a1_intro1`): you get out of bed, and about 12 seconds after the map starts you see through your own eyes again and stand in the room next to the bed. Then on: the announcer's exercises, and the bed again. If the view stays stuck or you end up in the floor, send the report.
- [ ] **The suit charger** (`d1_trainstation_05`): first walk into the suit in its case, then hold the charger until it clicks. Without the suit it only makes the "no" sound. Also: chargers in `d1_canals_01` and Black Mesa, and the supply crates, which now stop you.
- [ ] **The small teleporter** (`d1_trainstation_05`, the cactus): press the front of the machine, where the yellow light and the screen are. To see: the rings start to spin, arcs, a beam between the pads, and about three seconds later the cactus is on the other pad; the picture on the screen changes. Wait about eight seconds and press again: it comes back. The tenth press breaks it. If a press does nothing, send the report: the log has a line with `mini_teleport_button_1` when a press arrives.
- [ ] **The men in the pipe** (`d1_canals_01a`, behind the grate): look at the man for a second or two. He talks, a policeman comes running and shoots, he falls over and lies still. To see: whether the fall looks right, and whether the shot can be heard. If nothing happens, stay looking for ten seconds and send the report.
- [ ] **The trip through the teleporter** (`d1_trainstation_05`): desert, lab, Eli's, Breen's office, lab, Eli's, Breen's, the swamp, outside by the window. If it stops anywhere, wait ten seconds, then send the report: the log now says where you were sent and what the scene waits for.
- [ ] **Kleiner's lab** (`d1_trainstation_05`), from start to end. The steps that wait for you: 1. the suit, after the headcrab scene: walk into its open case; 2. the charger on the wall by the door: hold it until it clicks; 3. in the teleporter room, when sparks fly and the plug has fallen out of the wall: pick it up and carry it back to its socket, where it jumps out of your hand and stays; 4. the big switch beside it, once its cover has opened; 5. step onto the teleporter. Then you are thrown from place to place, with a picture over your view, and land outside. Which step doesn't go on? Is the cord pulling too hard or too little? Are there arcs at the small teleporter with the cactus?
- [ ] **People and things that get sent elsewhere** on any map: does anybody suddenly stand in a wrong place?
- [ ] **Valves and conveyors**, on whatever map you know that has some (Half-Life 2's canals have gate wheels): hold the wheel and it turns, let go and it stays or turns back, hold again and it turns the other way. Does what it drives move along with it? Does a conveyor carry you and loose things?
- [ ] **The seesaw** (`d1_trainstation_02`): the board and what it lies on no longer block each other. Does it tip when you stand on one end?
- [ ] **Black walls**, on any map: walls that are black in the game were missing until now. Say so if something black stands where it shouldn't.
- [ ] **Other openings**: `infra_c2_m1_reserve1_1` (14 seconds of flight), `sp_a1_intro1`, `bm_c1a1a` (8 seconds of waking up on the floor).
- [ ] **Small things**: INFRA's cars in different colours (`infra_c1_m1_office`), dust in its rooms, scorch marks in `bm_c1a0b` when the disaster starts, pieces flying from the servers in `bm_c1a1a`.
- [ ] **The falling lift** (`bm_c1a1a`): go to the lift doors with the four small windows, near 3542 1284 24 in the map, and press the button or wait 25 seconds. The cabin jerks down a few times, after 11 seconds it falls, 2 seconds later it crashes and the windows break. Do you hear the glass? Does the cabin go down smoothly?
- [ ] **Announcements** (`bm_c1a0a`): 5 seconds after the guard at the lobby desk has finished talking to you, and then every 15 to 135 seconds, a voice from the loudspeakers, equally loud everywhere. Too loud, too often, cut off by something? `d1_trainstation_01`: Barney urges you on when you linger after he has shown you the way out.
- [ ] **Walking speed** (`bm_c1a0b`, during the teleports of the disaster): you get slow, and are as fast as before afterwards, also after deleting the map. The log says "you walk at ... times the usual speed".
- [ ] **Lens flares** (`bm_c1a0a`, the lamps of the lobby; `bm_c0a0b`, the lamps along the tram ride): do streaks and discs appear when you look at a lamp, move when you turn your head, and go when a wall or a distance of 4 to 10 m (150 to 400 units) is in between? Are they as large and as bright as in the original? A screenshot of the same lamp in the original would settle it: sizes are a guess.
- [ ] **Opening credits** (`bm_c0a0a`, `bm_c0a0b`): names down on the left, one every 9 and every 13 seconds, once the tram has passed the place that starts them.
- [ ] **Texts, fades, shakes** (`bm_c0a0a` from the start, without touching anything): about 2 seconds in, the game's name; at 12 seconds black for a second, then the picture comes back over 4; at 15 seconds BLACK MESA INBOUND, letter by letter in orange, then grey. Can it be read, is it the right way round, is it too large or too small? `bm_c1a0a`: a hint when you get near somebody to talk to. `bm_c1a1a`: starts black, and the picture shakes now and then (on the desktop). The log says "text for user" for each text; "CHECK" if something failed.
- [ ] **People on seats** (`d1_trainstation_01`): the man at the table in the break room sits on the bench. Also the two on the benches by the wall there, and INFRA's meeting: everyone on their chair, nobody beside or inside one.
- [ ] **Resonite's graphics settings**: drop any map and look for `Resonite's graphics settings:` in the log. Then change the texture size in Resonite's graphics settings: the log should say `graphics settings changed`. Does the map get darker, or only blurrier?
- [ ] **Models with all animations**: `scripts/setting.sh Models.Animations '*'` once (an existing settings file keeps its old value), then drop Alyx and another person. How long does it take, does Resonite stay smooth, which pose do they stand in?
- [ ] **Fog**: on Black Mesa's tram ride you should see the far side of big caves with their colours, only a little paler. INFRA's reserve has more of it. Compare with the originals.
- [ ] **Brightness in Black Mesa**, `bm_c0a0a` from the start: as bright as before Build 29, with a slight tint. Compare with `scripts/setting.sh Maps.ColorCorrection false` (map dropped again): about the same brightness. If it's still wrong, the line "colour filter" in `latest.log` says why.
- [ ] **INFRA `infra_c10_m2_reactor`**, whose puzzles run on the game's own scripts:
      - the three generators: start one, speed it up and down, and connect it when the needle is at the top;
      - the pumps: start and stop, more and less power; do the needles follow?
      - the rod room: pick a position, move the rod; do the panel's lights change?
      - the radiation meter and the reactor's temperature: do they change by themselves?
      - whatever does nothing: note which button, then `scripts/collect-report.sh`. The log says which script failed and on which line, and the report brings the scripts along.
- [ ] **INFRA `infra_c1_m1_office`**: people differ now. Do the clothes fit together (no holes at the waist or wrists), do faces and hair look right, are the colours believable and not too dark? Screenshots of Carla, Steve and Amit in the original would help.
- [ ] **Portal 2 `sp_a1_intro1`**: the announcer says good morning and goes on by himself, one line after the other.
- [ ] **Portal 2's cube**, same map: is it the rusty kind? Pick it up, put it on the button: the button goes down, the cube lights up, the door opens. Take it off: the door shuts. Carry it through the blue grid at the exit: it's gone.
- [ ] Then take the lift at the end: `sp_a1_intro2` should load and you stand in its lift.
- [ ] **Reflections**: the floor of `bm_c1a0a` after the lock: no white streak, about as dull as the game. Too dull now? Try `scripts/setting.sh Maps.WorldSunOff true`.
- [ ] **The guard at the tram**: ride from `bm_c0a0c` into `bm_c1a0a`; he should still be there and open the doors.
- [ ] **Fog and colours**: `bm_c0a0b` (warm haze in the distance), `d1_canals_01`, INFRA's reserve. Do you see rings or steps in the fog on floors? Is the frame rate the same as with `Maps.Fog false`? Is the tint right?
      `grep -E "first fog|colour tables|colour correction|places that push|suns of its own" ~/.local/share/ResoniteSourceTools/logs/latest.log`
- [ ] **INFRA's highlights**: drop `infra_c1_m1_office` and walk up to a card reader, a door, a note. Each should pulse gently when you are near and stay at its brightest when you look at it, and never be white in a dark room (the door in `infra_c2_m1_reserve1`). Too bright, too weak, or different from the game? A screenshot of the original helps.
- [ ] **The floor in INFRA's office**: drop `infra_c1_m1_office`. You should sit at the meeting table without falling. The clothes are plain now, not red; send a report after it, it brings the files for the real colours.
      `grep -E "collision ready|falling" ~/.local/share/ResoniteSourceTools/logs/latest.log`
- [ ] **Name plates in INFRA's office**: one name each, the right way up. In Black Mesa, do walls of cinder blocks and concrete still look right? Some have another size now.
- [ ] **Moving textures**: `d1_trainstation_01` (the big screens' scan lines, wall displays, force fields), `bm_c0a0b` (dust in the light shafts), `bm_c1a0a` and `bm_c1a0b` (monitors that change, scrolling screens). Do they go the right way and at a sensible speed? Anything black, white or
      far too bright? How are FPS compared with `scripts/setting.sh Maps.MovingTextures false`? In the log: `grep -i "moving material" ~/.local/share/ResoniteSourceTools/logs/latest.log`
- [ ] **The fuses in INFRA's reserve** (`infra_c2_m1_reserve1`): pick up a loose fuse (five lie around the elevator building), hold it to the empty slots "Engine" and "Brakes". It should leave your hand and sit in the slot, with a click. After the second, pull the power lever on the left of the
      panel, step into the elevator and press its button: gates close, it goes down and the next map loads. Log: `grep -E "fuse|elevator" ~/.local/share/ResoniteSourceTools/logs/latest.log | tail -60`
- [ ] **Faster loading** (do this first, it changes how every map is built): drop a map you had before, best `bm_c1a1a`, which took over six minutes. How long now? Then look round: nothing inside out, colours, glass and leaves as before, people whole and moving,
      floors solid. Then send a report. Times and problems: `grep -E "built directly|conversion:|building it directly|in the world after|CHECK" ~/.local/share/ResoniteSourceTools/logs/latest.log`
  If a map looks broken: `scripts/setting.sh Import.FastImport false`, drop it again, and tell me whether that one is right.
- [ ] **Black Mesa's haze is gone**: `bm_c0a0a` had walls and rooms washed out in orange and white with hard edges (oversized lamp glows). Now there should be small halos at the lamps. If haze is left, `scripts/setting.sh Maps.Glows false` tells whether it's still the glows.
- [ ] **Black Mesa's intro, `bm_c0a0c` to `bm_c1a0a`**: at the end of the lift ride the tram changes trains; in the next map you should be in the same seat (the mod placed it about 44 m off before).
- [ ] **Black Mesa's light**, any intro map: static props (pipes, desks, machines) should have soft shadows like in the game instead of one flat brightness; screens, clocks and lamp panels should glow in dark rooms;
      light shafts should look like shafts; the polished lab floor shouldn't be a white sheet; the slime in `bm_c0a0c` should be green.
- [ ] **The microwave in `bm_c1a0a`'s break room**: press it. It should turn, hum, and burst the casserole with its splash and sound; the scientists react and the scene goes on.
  The log says what its animation starts and which effects were built: `grep -E "by itself it starts|effect" ~/.local/share/ResoniteSourceTools/logs/latest.log`.
  If something is still missing, send a report: it says what the animation asked for, and brings the model along when that is something the mod doesn't know.
- [ ] **The black doorway in `bm_c1a0b`** ("Level 3", guard beside it): open now, with the lab behind it. Two windows in the same map had such a cover too.
- [ ] **Things that fly**:
      1. `d1_trainstation_01`: when the train has stopped, step onto the platform. A scanner should come down, look at you, flash with a click, and fly off to patrol the hall.
      2. `d1_trainstation_02`, the plaza: two scanners, a pigeon, and farther on the strider with a scanner beside it.
      3. `infra_c2_m1_reserve1`: walk up to the crows by the lake. Black Mesa's `bm_c0a0b`: crows beside the tram's track.
      Log: `grep -E "node graph|made from the floors|photographs|\.bird" ~/.local/share/ResoniteSourceTools/logs/latest.log | head -40`
- [ ] **The suit** (`bm_c1a0a`): press the button on the panel in front of the three containers, wait until the middle one is open, walk up to the suit. It should vanish and music start. Then:
      1. The guard in the hallway before the labs lets you through (without the suit he sends you back).
      2. People in the lobby, the network room and the labs have new things to say. Who stands in the wrong place, or does nothing?
      Log: `grep -E "item_suit|HEV|yes_hev" ~/.local/share/ResoniteSourceTools/logs/latest.log | tail -30`
- [ ] **Surfaces** (`bm_c1a0a`; converts once more):
      1. FPS in the lobby first with reflections, then without: `scripts/setting.sh Maps.Reflections false` (Resonite closed), import again, stand in the same spot.
      2. Metal and glass should mirror the room faintly, and it should shift as you walk. Wrong would be: black, white or shimmering surfaces, or a sky mirrored indoors.
      3. Concrete walls up close: fine grain. People: moist eyes, a soft edge of light.
      Log: `grep -E "reflecting materials|CHECK" ~/.local/share/ResoniteSourceTools/logs/latest.log | tail`
- [ ] **The dam's inside** (`infra_c2_m1_reserve1`, converts once more):
      1. Compare the pump hall, the elevator panel and the workbench with your screenshots of the original: brightness, and no red haze round the fuses. Colours are still a little different (the game puts a filter over them).
      2. Walk in and out: it should get brighter inside within a second or two, without jumping.
      3. Get the power running: the plant's lamps come on and light floor, walls and machines. In the hall two lamps flicker. Look for black, doubled or shimmering spots.
      Log: `grep -E "groups of lamps|light" ~/.local/share/ResoniteSourceTools/logs/latest.log | tail -40`
- [ ] **INFRA's generator panel** (`infra_c2_m1_reserve1`; the owner's levers didn't move before the button fix of 2026-12-31, 10:34; replayed on the real map before and after): each press moves the lever down or up again. Down: the red lamp above it goes out and that generator's sound fades.
      GEN1 also stops its gauges and lamps on the left; up, they come back one after the other. GEN2 is the broken one: switching it off is the repair.
- [ ] **INFRA's raft** (`infra_c2_m1_reserve1`): press the wheel and keep it pressed: the raft carries you across in about 18 seconds, the ropes go along and the wheel turns. Letting go stops it; the next hold goes the other way (the game does that too). The wheels on both shores call it.
  Is the map brighter than before, about like the game?
- [ ] **Water** (`infra_c2_m1_reserve1`, the lake with the raft): the mirror and its even surface are right. New: drifting ripples (there were none before), and no pale sheet at the rusty wall on the right. The white wall across the river should be faint grey mist.
      Is the mirror too strong or too weak, and too wavy or too still? How many FPS at the lake, compared with `scripts/setting.sh Maps.WaterReflections 0`? In a headset: does it look right in both eyes?
- [ ] **The sun**: `d1_canals_01` or `d1_trainstation_02`, look up along the shadows. Is it where the light comes from, about the right size and brightness, and hidden behind buildings? (`d1_trainstation_01` has none.)
- [ ] **Light on people and things**: in `d1_trainstation_01` nobody should stand black in a lit hall. Carry a crate from sun into shade and back: it darkens and brightens within a moment. Watch for things that flicker, or are much too bright or dark; the log has "first change of light".
- [ ] **Fires** (`bm_c1a1a`, right after the disaster): fires with smoke in the halls, and in one place a trail of small fires that lights up one after the other and burns out. Is the game still smooth there?
- [ ] **Dr. Kleiner** (`bm_c1a0b`): he has his own Black Mesa face and moves his arms while he talks. **Zombies** in `bm_c1a1a` and after are there.
- [ ] **The disaster in the test chamber** (`bm_c1a0b`): push the cart with the sample all the way into the machine. It never started before. Now: beams, sparks, explosions, alarms, the trips to
  Xen, then `bm_c1a1a` loads. Do the beams look like beams (thickness, brightness, crackle)? The lights along the rails should run in red. There is a time limit, as in the game: about 75 s after the cart comes up.
- [ ] **Particles**: steam at the airlock in `bm_c1a0a`; the helicopter's dust in `bm_c0a0b`. Look at size, speed, colour, and whether anything shows as a grid of pictures or as white squares.
  Too much? `scripts/setting.sh Maps.Particles false`.
- [ ] **The suitcases** (`d1_trainstation_01`): walk up to the officer and the man at the luggage cart and look at the man. The officer knocks a suitcase off, they talk, and the man leaves. Nothing? `grep -E "luggage|conditions" ~/.local/share/ResoniteSourceTools/logs/latest.log`
- [ ] **The playground** (`d1_trainstation_02`): go close to the swing, slide or carousel and look at it: children's voices.
- [ ] **Bodies in scenes** (`d1_trainstation_01`): Breen gestures with both hands and moves his head while he sits; Barney and Kleiner likewise. In `bm_c1a0b` Eli and Kleiner talk with their hands, also while walking. Watch for people who jump between poses, freeze, slide, or bend a neck too far.
- [ ] **Faces** (`d1_trainstation_01`): do Breen's lips and brows move on the screen, and Barney's when he talks to you after the customs desk? Do the lips fit the words? Does anyone's face tear or freeze? Then `bm_c1a0b` (Eli and Kleiner). FPS as before? Off: `scripts/setting.sh Maps.Faces false`.
      In the log: `grep -E "face" ~/.local/share/ResoniteSourceTools/logs/latest.log`
- [ ] **The Breencast** (`d1_trainstation_01`, the hall behind the platform): Dr. Breen on the big screens, bluish, moving and talking, his voice from the screens. First a Combine sign, he starts about 6 s after the train has stopped. He should sit, with his head in the picture. Not mirrored, bright enough? The report now has pictures of what the camera saw. Later Barney's monitor shows Kleiner in his lab.
      FPS near the screens, compared with `scripts/setting.sh Maps.Screens false`? In the log: `grep -E "pieces of screen|films" ~/.local/share/ResoniteSourceTools/logs/latest.log`
- [ ] **The red button under the reception desk** (`bm_c1a0a` lobby): it is locked until the guard has finished talking to you when you come in. Then each press sounds the alarm, blinks the lights and gets another answer from him, six in all; between them wait until he's done.
- [ ] **Shiny floors**: `bm_c1a0a`, the lobby behind the airlock: the floor faintly mirrors the screens, lamps and people. Too weak, too strong, too wavy? `infra_c1_m1_office` has two mirrors on a wall: do you see yourself?
- [ ] **The guard at the tram** (`bm_c1a0a`): he should be there both when you drop the map and when you arrive from `bm_c0a0c`; he greets you, walks to the panel on the wall and opens the door. `d1_trainstation_02` should have about 4 more people.
- [ ] **The lift to the test chamber** (`bm_c1a0b`): the button upstairs brings it up (it turns a quarter on the way), and the one inside takes you down. **Eli and Kleiner** at the console next to it should be visible.
- [ ] **The cart** in the test chamber should roll steadily while you walk against its handle (before: a bit per frame, over 10 s for the first third). Taking longer than 75 s no longer ends the map.
- [ ] **After the disaster** (`bm_c1a1a`): the guard being revived stays on the floor however long you watch (he stood up after about a minute), and the scientist pushes about once a second. **Bodies** lie on the floor or lean on things (`prop_ragdoll`; six scientists on this map).
- [ ] **The panel with the arrows inside that lift** (`bm_c1a0b`): never took a press (owner, 2026-12-31). It can now be pointed at up to 15 cm beside it. After pressing, the lift goes down and its upper doors close. **The scientist next to Eli** has a head; if not, a report names his model's parts.
- [ ] **Ladders**: `bm_c1a0b` (test chamber), `d1_trainstation_02`, `d1_canals_01`, INFRA's office. Walk into one: you hang on and go up; at the top you are put on the ledge. From above, walk to it looking down: you go down and let go at the floor. Look down or walk backwards to turn round on the way, stand still to hang on, jump to let go. In a headset, grabbing with a hand should climb too. The report has "takes hold of" and "first ladder" lines.
- [ ] **Imports don't hang any more**: `bm_c1a0a` stopped at "Importing Item *363" twice. When it would have, the log now says "Resonite couldn't set up material ...; done here instead" (`grep "set up material" ~/.local/share/ResoniteSourceTools/logs/latest.log`) and the map loads on.
- [ ] **Source mods**: drop a map straight from `steamapps/sourcemods/<mod>/maps/` (Half-Life 2 Alone's `d1_trainstation_01_d`). Materials, props and sounds of Half-Life 2 should be there, and the log should have no "is a mod, and the game it builds on wasn't found".
- [ ] **INFRA's opening**, `infra_c1_m1_office`: you start at the meeting table facing the wall screen. Four people come in and sit down, the boss talks. Do nothing: after about 40 s and a few reminders he starts the slides (none are drawn yet), and at the end you stand in the corridor and the door closes.
      Then look for people at desks, the receptionist downstairs and passers-by. Please send a report afterwards, it brings what the slides need.
- [ ] **INFRA's lifts**, `infra_c1_m1_office`, after the meeting on floor 7:
      1. Call a lift. Only the right-hand one comes; press the panel inside. It goes to 8, and the number changes on the way.
      2. In your office upstairs take the car keys, camera, flashlight and helmet. Now one of the other lifts comes; press the panel inside and stay in it.
      3. It counts down to 3, stops, goes dark, and the fuse box opens. Switch on the two middle fuses of the lower row: the doors open to the lobby.
      The five clocks in the lobby start at 12:30, 5:30, 7:30, 1:30 and 2:30 and then keep real time.
      The receptionist and the three people on the orange sofas start talking when you come near.
- [ ] **INFRA's company car** (garage under the office, down the stairs): first take the envelope from the reception's counter. Walk into the garage and look at the red pickup: it beeps and its indicators flash. Press the driver's door: it opens, the engine starts, the radio plays, and about 19 s after the press the next map loads (stay next to the car).
      There, about 14 s after arriving, you are put next to the car. Without the envelope the door only rattles.
- [ ] **The soda machine** in `d1_trainstation_01`: press the button, a can rolls into the opening; take it out with the laser or your hand. Press again with the first can still inside: another one comes and pushes it forward. It gives a handful, then only makes a noise.
      Then walk up some stairs and along railings on a few maps: invisible blocks must still hold you, only the laser goes through them now.
- [ ] **Loose things**, best in `d1_trainstation_01` or `d1_canals_01`:
      - walk into a crate or suitcase: it slides or tips; grab it, carry it, throw it; let go of it while standing right in it;
      - nothing should sink into the floor, jitter, or fly off when the map starts;
      - (worked for the owner 2026-12-30, "with minor issues") `d1_trainstation_02`, the cop at the bin: his baton knocks the soda can off (it needs `Maps.LooseStatics` empty). Pick it up and he says so; drop it into the bin and he lets you pass. In `d1_trainstation_01`
        the vortigaunt's broom hits a can too;
      - `d1_trainstation_01`, the turnstile: turns as you walk through, in both directions and on both sides of the post, and spins on for a moment. Also stop halfway, and walk almost straight at the post: you should slip past, and the post must not move;
      - Black Mesa's `bm_c0a0b`: the rocket part swings from its crane.
- [ ] **Lamps glow**, in any map. Three things to look at: do they always face you, are they about as big and bright as in the game, and do they show as soft circles (not squares)? HL2's station has
      beams from its ceiling spotlights and glows on the vending machines; INFRA's server room blinks; Black Mesa's first tunnel has rows of lamps.
- [ ] **`bm_c0a0a`**: faces have irises. From the tram, scientists gesture, one walks to the window, a guard knocks on a door.
- [ ] The guard behind the railing on that map walks along the platform, not over the pit; people's feet are on the floor.
- [ ] Ride it to the end: the tram stops, a progress bar shows, and it drives on in the next map with you inside.
- [ ] **`bm_c0a0b`**, in the cave after the big lift, on the left: two scientists walk onto a lift, talk, the gates close, and it goes up as your tram gets near. They should go up with it.
- [ ] **`bm_c0a0b`**: you stay in the tram on the big lift; at the bottom it turns and, a second later, drives off along the track.
- [ ] The last gate: the tram waits about 20 seconds, a guard opens it, the tram goes through and the third map loads.
- [ ] **`d1_trainstation_01`**: at the station the two passengers leave through the train's middle door and go down the steps, drop their luggage and walk on to watch Breen; faces have irises, guards point, Barney talks after he takes you aside. Walk to the end: the next map loads.
- [ ] The station has more people now: a woman holding the fence beside the turnstile, a man pacing, one watching the clock, one on a bench, a queue at the customs desk that moves up, guards.
- [ ] **Barney**: after the customs desk he takes you aside, talks, and the way on opens. He leads you into the side room, sends the officer away, talks to Kleiner on the screen (about two minutes) and opens the storage room; walk in there and he says goodbye. Leaving through the yard loads the next map.
- [ ] **INFRA `infra_c1_m1_office`** and **Portal 2 `sp_a1_intro1`**: drop each once, so their missing features get onto the list. INFRA: does the player talk to himself?
- [ ] FPS with and without `Maps.Characters`.
- [ ] Then `scripts/collect-report.sh`.

## With a guest

Never tried so far. Ask a friend without the mod to join your world, or log in on a second computer; the map can be in the world already or be dropped with them there. Note what differs from what you see.

- [ ] How long until they see the map? Where do they appear? (Expected: not at the player start. Bring them over by hand.)
- [ ] `d1_trainstation_01` or `bm_c1a0b`: they press a button, open a door, ride a lift, push and carry a crate. Do they hear people talk?
- [ ] Go through a map's exit first yourself, then on the next map let them go first. (Expected: they aren't brought along, and when they go first you land where they stood.)
- [ ] Then `scripts/collect-report.sh`: the log tells players apart by number ("player 0" is you).
