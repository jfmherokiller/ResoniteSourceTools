# Changelog

## Unreleased

- You no longer stay attached to a lift after walking off it.
- Dead bodies that maps leave to fall lie on the floor instead of hanging stiffly in the air.
- People in long scenes keep their pose while the scene repeats, such as the guard being revived after Black Mesa's disaster, who used to stand up.
- Black Mesa's test chamber no longer gets stuck when the cart isn't pushed in time, and the cart rolls smoothly instead of in tiny steps.
- Ladders work. Walk into one to climb: forward goes up, or down when you look down; jump lets go. In a headset you can also grab them with your hands. Guests without a headset can't climb yet.
- Buttons are easier to hit: you can point a little beside them, as in the games. This is meant to fix buttons that sit flat on something else, such as the panel inside Black Mesa's lift to the test chamber.
- Characters whose model starts with an empty head now get one of its other heads.
- Fires burn: Black Mesa's halls after the disaster and Half-Life 2's burning streets. They spread to each other and go out as in the games. They don't hurt.
- Black Mesa's Dr. Kleiner uses his own model with the gestures of his scenes, and zombies and more items show up.
- Turnstiles, such as the one in Half-Life 2's train station, let you through even when you walk nearly straight at the post or stop between the arms, and the post stays where it is. Brush-built things have the weight the map gives them.
- When a map can't be imported, its logic crashes, or Resonite dies while loading it, a packed copy of the map is kept with the test report (the last two; `Debug.KeepFailedMaps` turns it off). It stays on your computer.
- The sun stands in the sky on maps that have one, such as Half-Life 2's canals.
- People and loose things take the light of where they are, instead of keeping the one from where the map put them: no more black figures in lit halls.
- INFRA: buttons and wheels that have to be held down work, such as the raft's in the reserve; switches do what they should. Ropes tied to things that move follow them.
- INFRA begins where it should: at the table in the meeting. The boss, Carla, Amit and Steve come in, sit down and talk, the meeting goes on by itself, and at its end you stand in the corridor. The office has people at their desks and in the corridors. The slides aren't shown yet.
- INFRA's office lifts work from start to end: the floor numbers count, buttons and arrows light up, and when the lift to the lobby breaks down you get out by switching the two fuses.
- Looking at things works where a map asks for it, in all games: the company car in INFRA's garage beeps and flashes when you look at it.
- Clocks keep time. They ran fast or slow depending on your frame rate.
- Things change their look when the map says so, in all games: screens, signal lamps, control panels, buttons.
- Small things lying on a switch no longer keep your laser from it.
- People walk where a map sends them (`aiscripted_schedule`), in all games.
- Maps that ask for a brighter picture get one, such as INFRA's reserve.
- The can in a soda machine can be taken out: invisible blocks that only stop people no longer stop your laser, on any map. The machine gives a can for every press until it is empty, not just one.
- Water mirrors the world around it, with moving ripples, such as the lake of INFRA's reserve. Near water everything is drawn twice; `Maps.WaterReflections` makes the picture smaller or turns it off (0).
- Things built from brushes have the colour the map gives them, such as the grey mist over INFRA's river, which stood there as a white wall.
- People ride along with the lift or platform they stand on, in all games. The two scientists on Black Mesa's tram ride no longer stay behind in the empty shaft.
- Polished floors and mirrors reflect, such as the lobby of Black Mesa's labs and the washroom mirrors in INFRA's office. The same setting as for water (`Maps.WaterReflections`).
- Things that react differently each time do so, in all games: the red alarm button under Black Mesa's reception desk gets six different answers from the guard, and the queue at the customs desk in Half-Life 2's station moves up.
- Screens show what cameras on the map film, in all games: Dr. Breen speaks on the big screens in Half-Life 2's station, and his voice comes from them. While you are near such a screen that small part of the map is drawn once more; `Maps.Screens` turns it off.
- People keep the pose a scene gives them while they gesture, in all games: Dr. Breen sits through his speech instead of standing up out of the picture.
- Faces and lips move while people talk in scenes, in all games: expressions, blinking, and mouths that follow the words. Guests see it too. `Maps.Faces` turns it off.
- People in scenes do several things at once, in all games: gestures lie on top of each other, go on while they walk, and heads turn and nod as the scene says. Before, one gesture played at a time and none while walking.
- Things that wait until you are near and look at them happen (`ai_script_conditions`), in all games: the officer in Half-Life 2's station who shoves the man at the suitcases, the voices at the playground in the next map.
- Maps should load much faster, above all those you have loaded before: they are built directly, on all processors, instead of through Resonite's model importer, which was most of the wait. Converting a new map is quicker too. If a map looks wrong, turn `Import.FastImport` off and please report it.
- You are only put into a map once its floor is solid, so you no longer fall through at the start.
- INFRA's people no longer wear bright red. Their own colours aren't done yet; until then their clothes are plain.
- Textures are cut out, scaled and turned as their material says, in all games: name plates in INFRA's office show one name instead of the whole list, and some of Black Mesa's concrete and cinder blocks have the right size.
- Textures move, in all games: monitors play their pictures and scroll, force fields and glowing fences flow, dust drifts through light shafts, lamps and shields flicker. Guests see it too. `Maps.MovingTextures` turns it off.
- Things can be put into slots: carry a fuse to INFRA's elevator panel and it goes in (`trigger_remove`), in all games. With both fuses in and the lever down, the elevator in the reserve runs and takes you to the next map.
- Lamps that maps switch on and off now light their rooms, such as those in the plant of INFRA's reserve once the generators run, and the flickering ones in its hall.
- INFRA: dark rooms are shown brighter, as the game does, and small lamps in their housings no longer fill the place with coloured haze.
- Metal, glass, polished floors, eyes and skin reflect their surroundings (`Maps.Reflections` turns it off, if your frame rate suffers).
- Concrete, metal and plaster have their fine grain and relief instead of looking smooth up close.
- Glowing strips and other flowing lights on props glow.
- Black Mesa: you can take the HEV suit from its container, which starts the second half of the level: music, new conversations, and guards who let you pass.
- People walk along the paths maps give them, such as in the corridors of INFRA's office, and Half-Life 2's scanners fly theirs.
- Crows and pigeons fly off when you come near or the map says so. Half-Life 2's scanners patrol, take your picture with a flash, and escort the strider, which walks through the plaza.
- People find their way with the game's own map of paths, where it has one, which should mean fewer of them stuck or walking through things.
- Black Mesa: people use the game's own list of ways through a map.
- People walk around desks, crates and machines instead of through them where there is a way round.
- Maps without a list of ways for their people get one made from their floors, so people no longer walk through walls there.
- INFRA: things you can use light up when you are near, and more when you look at them, such as card readers, doors, notes and batteries. `Maps.UseHighlights` turns it off.
- Fog: far things fade into the map's fog, in all games, and it changes as the map says. `Maps.Fog` turns it off.
- Colour correction: the picture gets the tint the map asks for, such as Black Mesa's warm tram ride. `Maps.ColorCorrection` turns it off.
- Rain and snow fall around you where the map has them, and lean with the wind.
- Lights with a picture in front of them (`env_projectedtexture`) shine and are switched, such as in INFRA's meeting room. Those on moving things aren't done yet.
- Places that push you along do so, and the glare around lamps fades with the distance as in the games.
- Floors, walls and metal reflect much less: the sun of your Resonite world made white streaks on them. With `Maps.WorldSunOff` that sun goes off while a map is there, and reflections are clear.
- The guard who meets you at Black Mesa's tram comes along into the next map again, like everyone else who should.
- Maps that run on the game's own scripts (VScript) work: INFRA's reactor puzzles and the voices of Portal 2's opening. Scripts can't touch your files, the network or Resonite; one that fails is noted in the log and the map goes on.
- INFRA's people look different from each other: clothes, hair, faces, eyes and colours are picked by the game's own rules.
- Portal 2's cubes can be carried, hold buttons down and are taken away by fizzlers, and its lifts lead to the next map.
- Fixed maps with colour correction, such as all of Black Mesa, being nearly black. The mod now checks that the colours come out right before it changes them.
- Fog is as thin as in the games; it was up to ten times too strong.
- Fixed the map after Black Mesa's tram ride not loading. When a map's logic can't start, the map itself stays now.
- Models bring all their animations along by default (`Models.Animations` is `*`), up to about 60 MB a model, and take up about a third of the space.
- The log says how large each import's textures are in the game, how many `Import.MaxTextureSize` made smaller.
- The log says what Resonite's own graphics settings are (texture size, lights, shadows, bloom, ambient occlusion), notes when they change, and warns when Resonite shows textures smaller than they are. The mod never changes them. With `Maps.Lighting = Atlas` the textures that hold the light ask to stay at full size.
- People sent to a seat or a place to lean sit on it instead of beside it, in all games, such as the man at the table in Half-Life 2's train station.
- Chapter titles, hints, credits and other texts of the maps appear in front of your eyes, in all games. Guests see them too. Hints name Resonite's keys. `Maps.Texts` turns them off.
- The picture fades to and from black or white when the map says so, such as at the beginning of a map. It never stays dark for longer than about 15 seconds. `Maps.Fades` turns it off.
- The picture shakes near explosions and heavy machines, and loose things rattle where the map asks for it. Only for you, not for guests, and never in a headset. `Maps.ScreenShake` turns it off.
- Black Mesa: the names of the makers appear one by one during the tram ride, down on the left.
- Black Mesa: bright lamps leave flares in the picture that move as you turn your head, and that walls hide. Only for you, not for guests. `Maps.LensFlares` turns them off.
- Announcements over the loudspeakers, such as in Black Mesa's labs, and people who get impatient, such as Barney in Half-Life 2's station.
- You walk slower or faster when the map says so. Only you, not guests. `Maps.WalkingSpeed` turns it off.
- People can lead you somewhere: they walk ahead, wait when you fall behind and fetch you if the map wants it.
- Windows break when the map breaks them, with the sound of glass, and breakable things of wood, metal and stone have their sounds too.
- The lift that falls with the scientists in Black Mesa's "Unforeseen Consequences" falls.
- Smaller things maps use to watch, count and compare work, and some older names for ordinary doors, props and lamps are known.
- Openings are shown the way the games show them: cameras take your view on a monitor, and in a headset they are on a screen that floats in front of you. Half-Life 2's G-Man, INFRA's and Portal 2's openings, and the blackout in Black Mesa. `Maps.Views` changes it or turns it off.
- Things that happen at the same moment happen in the order the games do them in, which was the wrong way round.
- Cars in INFRA get the colours the map picks for them.
- Scorch marks appear when something blows up, machines throw pieces about, and there is smoke and floating dust.
- Lamps that follow somebody's face light it, and the older kind of train runs.
- Half-Life 2's opening shows the old places behind the G-Man: the test chamber, the Citadel and the train, mixed with his face as in the game, with its slow zooms, fades and flashes.
- Valves turn for as long as you hold them, conveyors carry you and loose things, and more of the rarer parts of maps work: lasers, splashes, bubbles, embers, muzzle flashes, older lifts.
- Floors and walls that couldn't be felt are solid again: on every map some were left out where a narrow room stood on a large slab, so you fell through, such as at the stairs in Half-Life 2's `d1_trainstation_04`.
- Half-Life 2's `d1_trainstation_04` goes on: the metrocops burst in and hit you with their batons, you black out, and Alyx comes to help. Cops only hit where a map needs it to go on.
- Kleiner's lab in Half-Life 2 (`d1_trainstation_05`): chargers work while you hold them, the teleporter's plug can be carried into its socket, electric arcs and smoke show up, and people that a map makes while it runs appear.
- Maps can move people and things elsewhere, not only players.
- Windows are no longer filled with white where the map only put a pane there to light the room.
- Lens flares are no longer twice as bright as they should be.
- Rooms that are meant to be black are black. Their walls were left out, so the sky showed.

## 0.1.2

- People the game brings in while you play are there now, such as Black Mesa's guard who meets you at the tram.
- Smoke, steam, sparks, dust and splashes from the game's particle files show up, made with Resonite's own particles. They can be switched off (`Maps.Particles`).
- Animated machines start their own effects and sounds, such as Black Mesa's microwave.
- Black Mesa's test chamber: the disaster starts when the sample reaches the beam, and plays on to the next map. Carts, trains and lifts set off a map's triggers as in the game.
- Beams, lightning, sparks, steam jets and explosions are drawn, and lamps change colour and size.
- Black Mesa: Dr. Kleiner and the wall chargers are there.
- Doorways that were covered by a black panel are open, such as the one to the laser lab in Black Mesa.

## 0.1.1

- Big maps no longer get stuck at "Importing Item ...": the mod works around the error in Resonite's importer that caused it, and starts over by itself if an import stops for another reason.
- Black Mesa's intro: you keep your seat when the tram changes trains at the bottom of the lift.
- Black Mesa: pipes, desks and other props have the shadows and light of the game instead of one flat brightness.
- Black Mesa: the lift down to the test chamber works.
- Screens, lamp panels and other glowing parts stay bright in dark rooms.
- Light shafts, polished floors and the colour of water look closer to the game.
- Medkits, batteries, ammo and chargers lie in Half-Life 2's maps.
- Black Mesa's rooms are lit by all their lamps, not only by those baked into the map. They flicker and switch as in the game.
- Black Mesa's portals open, and leave whoever comes through them.
- INFRA's fuse boxes take only fuses, and its music plays.
- Half-Life 2's swings swing.
- Posters, signs, cracks and dirt on doors, trains and other moving parts show up and move along, such as the poster on the secret door to Kleiner's lab.
- A teleport that moves you on after a moment, such as Dr. Kleiner's, still finds you when you have taken a few steps.
- The trip through Dr. Kleiner's teleporter goes on after Eli's lab instead of stopping there, and other scenes that stood still go on too.
- The men in the pipe at the start of Half-Life 2's canals: look at them and their scene plays to its end, with the policeman who comes for them.

## 0.1.0

- First public release: maps, models and VPK addons by drag and drop, with collision, light, logic, characters, sounds and physics.
