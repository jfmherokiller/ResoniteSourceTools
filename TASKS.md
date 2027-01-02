# Tasks

**Goal (owner):** a full add-on that lets users drag and drop Source maps or models into Resonite. The mod is `src/SourceImporter.Mod`, explained in docs/mod.md.

How this file is sorted. Move an entry when its state changes, and don't list it twice:

1. **Guests**: what goes wrong for players other than the one who dropped the map.
2. **Fixed**: seen working in Resonite, by the owner or in his logs. Nothing gets here on tests alone.
3. **Written, not confirmed**: done and tested outside Resonite. TESTING.md says how to check each one.
4. **Known problems**: seen in Resonite, cause or cure still open.
5. **Not started**, by area.
6. **Parked** by the owner.

The older plan by phases follows after that. `coverage.md` in each report (docs/mod.md "Coverage list") has the current counts of what maps ask for.

## 1. Guests (2026-12-31)

**No guest has ever joined a test:** every report up to 2026-12-31 has one player. The problems below were found by reading the code. A guest needs no mod; the logic runs on the
computer of whoever dropped the map (the importer), and Resonite syncs the rest.

Would break a session together:
- [ ] **Guests aren't put at the player start** (`SourceDrop.PlaceAtSpawn` moves only the importer). They stay where they were, and whoever joins later appears at the world's own spawn, which may be under or outside the map.
- [ ] **Guests don't come along on a level change** (`MapLogicRunner.Start`, "arriving at"). They only end up right where both maps line up and they stood on something that exists in the next map; else they fall.
- [ ] **When a guest reaches the exit first, the importer is moved to the guest's place** (`MapLogic.Next` takes the position of whoever touched it, `Start` applies it to the importer). One player at the exit also takes everybody along, wherever they are.
- [ ] **Teleports skip guests** (log: "the map wanted to teleport another player"): Xen in Black Mesa's disaster, `trigger_teleport`, `point_teleport`.
      Common cause of these four: everyone positions their own avatar. To look into: a stock component that moves the user it belongs to, or moving the world's spawn (`CommonSpawnArea`), which would also give respawning inside the map.
- [ ] **Everything stops when the importer leaves**: doors, lifts, people, physics. A saved world keeps the look only. Needs ProtoFlux (section 6).

Smaller:
- [ ] Guests on a desktop can't climb ladders; in a headset they can, by hand. Idea: a steep invisible ramp with `ConstantCharacterControllerModifier` on `MaximumTractionSlope`, stock and for everyone.
- [ ] A press counts for the player nearest to the button, not for who pressed it (`MapLogicRunner.Nearest`). Matters only where the map asks who it was.
- [ ] `!player` means the first player only: scenes look at and wait for that one.
- [ ] Letting go of people who walked off a lift moves a guest's slot by hand (`LetGo`); whether Resonite accepts that from another user isn't known.

Not known until somebody joins:
- [ ] How long a guest waits for the map, which comes from the importer's computer (textures, meshes, sounds, animations).
- [ ] Network load: INFRA's office moves 390-610 parts a second, and its server room switches sprites one message each.
- [ ] Do guests ride trams and lifts, and push loose things, without jitter? Do they hear voices and the sounds of where they stand?
- [ ] The co-op test itself: two clients, one without the mod: doors, buttons, a lift, a level change (TESTING.md "With a guest").

## 2. Fixed (seen working in Resonite)

"Owner" = he said so; "log" = his logs show it.
- [x] **Blue stripes on KAYF-LIFE's big screen** (owner, 2027-01-02, `d1_trainstation_01`). The camera's picture was right (kept in `logs/cameras`), but the map has 0 x 0 as the size of that material, so the picture was repeated 256 times. Such sizes now come from the texture (`GltfMaterials.MappingSize`), in all maps: 868 entries in KAYF-LIFE, a few in other mods and Portal 2, also water and walls. Works (owner, same day: "the screen and subtitles work").
- [x] **Shiny grey rocks outside in `bm_c0a0b`** (owner, 2027-01-02: "the shine on the rocks is gone"). Reflections under 4% are left out (`LeastShine`; Unity adds the smoothness at flat angles, so 1.5% became up to 47%), and maps with only black cubemaps have no reflecting layer.
      Open: masked-out parts and everything that does reflect still catch the world's own sun at flat angles (`Maps.WorldSunOff` helps).
- [x] `d1_trainstation_04` (owner, 2027-01-01: "that seems to have fixed the map"): the floor under walls that was missing (`BspCollision.IsBuried`), the white panes in the windows (`IsClear`), and the metrocops whose hits bring Alyx (`Batons.cs`).
- [x] Maps import and stay stable: no crash reported since 2026-12-30. Walkable collision, player start, sky, baked light, prop light, see-through surfaces on Half-Life 2 (owner).
- [x] **Imports that hung** at "Importing Item ...": the mod sets up the failing material itself and restarts an import that stops. The owner thinks it is fixed; no import stopped in the runs of 2026-12-31 since (log). Reported to Resonite.
- [x] Riding: Half-Life 2's intro train and INFRA's elevator, its doors, the red car, idle animated props (owner).
- [x] **Black Mesa's tram**: rides, announcer (owner); no longer throws you out or gets stuck on `bm_c0a0b`: whole ride `bm_c0a0a` to `bm_c0a0c` without stepping off once (log).
- [x] **Level changes** load the next map in place: `d1_trainstation_01` to `_04`, and `bm_c0a0a` to `bm_c1a1a`, six maps over two sessions (log). Alone only, see section 1.
- [x] Black Mesa's lift to the test chamber goes down with you aboard (log). Its inside button is in section 3.
- [x] Black Mesa's disaster starts, plays to the end and goes on to `bm_c1a1a` (log, version of 01:54; the owner saw flaws, whose fixes are in section 3).
- [x] People look right sitting and walking (owner). Scenes start and speak throughout Black Mesa's first six maps (log).
- [x] Sounds, voices and soundscapes on `bm_c0a0a` (owner), stored once for all maps.
- [x] `d1_trainstation_01` past Barney (he ended it before): the owner went on to the next three maps (log).
- [x] The can on `d1_trainstation_02`: the cop knocks it down, it can be picked up and binned (owner, "with minor issues").
- [x] Cameras take the view over on a monitor: the G-Man's cuts in Half-Life 2's opening, with his face lit (owner, 2026-12-31: "the d1 intro works").
- [x] Buttons in general take a press (log); flat ones inside panels are in section 3.

## 3. Written, not confirmed

**Black Mesa**
- [ ] **Portal 1** (`testchmb_a_00`, sent by the owner 2027-01-01; `PortalPack.cs`, `MapLogicPortals.cs`, the mod's `Portals.cs`). Pairs of `prop_portal`: the logic finds which belong together, Resonite's `CameraPortal` (mode Portal) shows the other side and its `CharacterTeleporter`
      takes people through, for guests too. The target is the other portal turned half round: read from the renderer's source (github.com/Yellow-Dog-Man/Renderite, `Rendering/CameraPortal.cs`: worldToCamera * PortalTransform, clip normal = -PortalPlaneNormal). Loose things go through in the logic.
      His log (2027-01-01, 17:39 to 17:44): 13 walks through portals in both rooms, both ways; the cube pressed the button and the door opened. Not known: whether the picture in them fits, cubes thrown through, the fizzler, guests. The pickup hint came back every 12 s, as props never sent `OnPlayerPickup`: fixed after Build 66.
      Owner, 2027-01-01, screenshot ("the blue portal isnt against the wall and you can lose the cube outside of the map if the portal closes"): `portal_blue_2` looks along its wall in the map's own data; `OnWall` turns such ones to lie on it and lifts them out of the floor. What is let go behind a portal comes out of the other one, or back in front if it closed; let go inside a wall, it returns to where it was last free (`Rescue`, all games); what falls out of the map fires `OnOutOfWorld`, so the map sends another cube. Owner, same day: works, and so does the hint, as far as he can tell. His log shows one cube put through a portal, and none let go behind one that had closed.
      Owner, 2027-01-01: the cube stays in the tube. It fell out before the hatch opened, since animated props were no part of what loose things bump into. Their solid parts follow their bones now (`MapLogicFollowers.cs`, `Solids.Follower`, as `CBoneFollower`), in all games. Replayed: it waits on the hatch, falls when that opens, and the next one waits. Not seen in Resonite.
      Also solid that way: Portal 2's chamber doors, floor buttons (a cube on one still presses it, tried once on `sp_a1_intro1`) and lift, the door in `d3_breen_01`. Not done: animated models with a single solid, which in the engine stays where it is.
- [ ] **Held things stop at walls** (owner, 2027-01-01: "when you hold a box the box will go through the wall"). Resonite puts a held slot at the hand; the physics now pulls the body after the hand (`MapLogicHands.cs`, `PhysicsWorld.Pull`) and the host moves the slot inside the hand to where it got (`Output.Holds`, `LooseProps.Show`). Open portals let it in. Blocked for a while it jumps to the hand if nothing is in between, or is dropped when more than 80 units away. All games.
      Owner, same day: "loose objects in the chamber no longer pass through walls". Not known: whether it trembles in the hand at a wall, turning and pulling things closer while held, laser grabs, guests.
- [ ] **Colour correction**: runs since 2027-01-01, 20:54 (log: "colour filter tested: looks colours up with gamma, gives linear light"; used in `testchmb_a_00`, `testchmb_a_01`, `ez2_intro`). Owner: "the colors i think work". Two faults: tables never loaded (`AssetLoader`), and the exam in `Air.FindWay` took a background for brighter than Resonite shows it. Not compared with the game.
- [ ] **Resonite crashed in `ez2_intro`** (owner, 2027-01-01, 21:02): stack overflow in `TrackTrainLogic`, a ring of track points in one place. Same place in a replay with the old code (85 s), none with the new. Owner, 21:35: no crash any more.
- [ ] **`ez2_intro` stayed on the snow at its end** (owner, 2027-01-01). Its `point_clientcommand` sends "map ez2_c1_1" at 122 s. `CommandLogic` obeys "map x" and "changelevel x" and nothing else; the next map starts as a new game (`NextMap.Fresh`). Not seen in Resonite. Its last fade should have left the screen black before that; he saw snow, not looked into.
- [ ] **`bm_c1a1a`: the screen stays white "for a good bit"** (owner, 2027-01-01; where isn't known). Maybe the grey screen of `infra_c2_m1_reserve1` (its own entry). Two other things fill the view there, by his log and a replay of his way:
      `crash_explosion`, dust in the lift shaft (26 m across, new puffs for 40 s, up to 60 s each); he climbed down into it 15 s after the crash. The material's `$alpha` 0.27 was ignored, so it was 3.7 times too thick; fixed for all plain shaders (`ParticleTexture.Opacity`), not seen. It's grey, not white.
      `cc_c1a1a_crabDlight` at the headcrab's portal: a colour table that makes everything white (128 becomes 250), 0.7 s with its fade. The map asks for that, and it only shows since colour correction works.
      Also missing: particles fade out near the eyes in the game (`$startfadesize`, `$endfadesize`, in the coverage list now); nothing in PhotonDust does that.
- [ ] **The crates on the catwalk of `bm_c1a1d` only burned** (owner, 2027-01-01: "NEED to explode and destroy the catwalk"). The map takes 100 health from them; they have 40, but only in their model's `prop_data`, which wasn't read, so they never broke. `MapProps.cs` reads it (with `scripts/propdata.txt`), `BreakingProp` does OnBreak, the explosion and its shove. Tested on the real map without Resonite (`CatwalkTests`): all three go, the floor goes, the bridge plays its collapse.
      Left out: the pieces a prop breaks into (`break` in the .phy), explosions hurting people or setting off other props, damage by being hit or thrown.
- [ ] **Physics could end Resonite** (found in the same test, not reported by the owner): two props touching each other in `bm_c1a1d` (#267, #268) get a place that isn't a number, and Bepu's next step is a stack overflow. `PhysicsWorld.Mend` puts such things back where they were, asleep, and after the third time for good; the log says "CHECK: physics lost". Why those two do it isn't known.
- [ ] **High energy pellets** (owner, 2027-01-01: "testchmb_a_03 needs the high envergy pellet"). `point_energy_ball_launcher`, `filter_combineball_type` and the ball (`SourcePack.Portal2/Pellets.cs`), which `MapLogicPellets.cs` moves itself: straight, at one speed, off walls and loose things, through portals. Both rooms of `testchmb_a_03` are solved in `PelletTests`, without Resonite; the launchers of seven later chambers are only started.
      Guesses, as Portal's code isn't public: the first ball after 0.5 s, and that it bounces off everything solid. Left out: it hurts nobody, its trail and sparks, the launcher opening before a shot, fizzlers, Half-Life 2's own balls (`point_combine_ball_launcher`, `func_combine_ball_spawner`).
- [ ] **KAYF-LIFE's opening and its language** (owner, 2027-01-02: "starts with russian subtitles when it should start with english", "its version of d1 trainstation doesnt complete"). The story at the start of `d1_trainstation_01` is six `vgui_text_display`s, which weren't drawn: his log shows him leaving after 50 and 70 s, the opening takes 152. `WorldTextLogic`, `MapLogicSigns.cs` and the mod's `Signs.cs` show them; `General.Language` picks the words, as the game's `-language`, and what isn't translated stays English. The Russian he noticed was the voices (he, later that day); the game has no others, and its English `.bat` only puts subtitles under them. The rest of the map, up to the change to `d1_trainstation_02`, plays in `scripts/replay.sh`, which doesn't know about walls that block the way.
      Left out: the game's own font, `point_message`.
- [ ] **The storage room's window in `d1_trainstation_01`** (owner, 2027-01-02, KAYF-LIFE: "you need a prop to break this window"). Glass went by the table for everything else; it has its own in the SDK (`glassLinearTable`, by `propdata` 16, 20, 24 and the models' `damage_table`), which starts at a sixth of the speed. Our own addition: something held breaks glass too, from 90 units/s on, as nobody can throw with a click here as in the game. Tested in the real room, not seen in Resonite.
- [ ] **Subtitles** (for KAYF-LIFE's Russian voices, 2027-01-02). `MapSubtitles` reads `closecaption_*.dat` of all the game's folders, `MapLogicSubtitles.cs` shows a line to whoever is in hearing range, `Maps.Subtitles` is on by default in all games. Played in the replay of `d1_trainstation_01`, and seen by the owner ("the screen and subtitles work but sometimes they can be insanely tiny"). The tiny ones: Resonite's `AutoSizeLayout` stops after 12 tries, and from a start far too large it may end at a third of the size. The size is now worked out in `Overlays.Write` and `Signs.cs`; run through Resonite's own text code with Poppins, every line he got has the same size. Not seen again yet; a headset neither.
      Left out: noises (`<sfx>`), italics, and stopping a line when its scene is cancelled.
- [ ] **HDR surroundings for Black Mesa and INFRA** (owner, 2027-01-02: "work on the hdr"). The pictures now go with the light that's used (`MapLighting.IsHdr`), and these maps only have HDR light. Same scale, so nothing is converted: where a map has both, pictures and light differ by the same factor (about 0.5). A side with values over 16 or not numbers is leftover memory (the one facing down in 16 of 57 in `bm_c0a0b`) and gets the mean of the others. Smoothness is at most 0.1 + 5 x colour, against bright edges. Checked on two maps of each game without Resonite; strength not seen.
- [ ] **A white door in a dark corridor** (owner, 2027-01-02, "overly shiny", `infra_c2_m1_reserve1` #1142). Not a reflection: the use highlight, which added a fixed light chosen by eye. INFRA's own way, read from its client.dll and shaders: surface x (1 + tint {255 255 200} x strength x (1 + sin(3.75 t)) / 2 x mask), the mask being the base texture's alpha when there is none. `Highlights.cs` does that with a second `UnlitMaterial`. Not seen in Resonite.
      Left out: the 0.8 s fade, more at the edges on materials with a bump map (`$usehighlightfresnelminmaxexp`), the outline of what is looked at (steady at its brightest instead). From how far the game shows it still isn't known.
- [ ] **Whole screen grey in `infra_c2_m1_reserve1`** (owner, 2027-01-02). The colour filter was on before Resonite had loaded its tables; the shader takes a missing one for mid-grey. His logs: filter on at 00:56:53, tables processed at 00:57:30; the load before, only one was processed in 95 s. `Air.OnlyWhenLoaded` switches it with stock parts on everyone's own computer. Not seen in Resonite. Why the tables take that long isn't known (the next map was being converted during the first load); the log now says "colour tables loaded after".
- [ ] **Material list of `ml05_*`** (owner, 2027-01-02: `$dudvmap`, `$bumpmask`, `$detail`, `$parallaxmap`, `$blendmodulatetexture`, `$refracttinttexture`). `GltfBlends.cs`: Refract gets its tint (texture) and, as a stock `RefractMaterial` over it, its bending; terrain patterns are four layers that give the shader's blend at quarters; `$detail` larger than its texture goes into the vertex light. Tested on the real materials, not seen in Resonite. Least sure: which way glass bends, and whether the strength is right.
      `$dudvmap` and `$parallaxmap` aren't read by Valve's DirectX 9 shaders in the SDK, `$bumpmask` only mixes two normal maps of moving slime: off the list, nothing to draw.
      Left out: glass and fields don't move (`$bumptransform`, `$bumpframe`), `$bluramount`; on large flat brushes a large `$detail` only shows at their corners; particles that refract.
- [ ] **Crowbar and gravity gun** (owner, 2027-01-01: "a lot of hl2 maps have things like boards that you need to break to progress"). `MapLogicWeapons.cs` decides what a hit does, `Damage.cs` how much (the SDK's numbers, `damagefilter`, `minhealthdmg`, `forcetoenablemotion`), `PortalGuns.cs` has the tools and the context menu. `WeaponTests` uses the real `d1_canals_01` and `d1_town_01`. Not seen in Resonite: how both lie in the hand, the menu, swinging by hand in VR, guests (it lies before them).
      Left out: hurting people and monsters, buttons and triggers that wait for damage, pieces, explosions breaking things, the gravity gun's beams and its blue form in the Citadel, its energy balls, `player_weaponstrip`, impact damage from things nobody touched, all other weapons.
- [ ] **Portals on moving surfaces** (owner, 2027-01-01: "movable surfaces need to allow portals testchmb_a_06"). The gun refused all that isn't the fixed wall. Brushes that can move have their surfaces without SURF_NOPORTAL and glass in `MapLogicData.TakesPortal`; a portal on one rides along (`Gate.On`) and closes when it's gone. The spots his log shows as refused work in `PortalGunTests`. Not seen in Resonite.
      Not known: the game may close a portal when its surface moves; here it stays open.
- [ ] **Portal gun** (owner, 2027-01-01: "in terms of portal we are stopped here", `testchmb_a_01` before the pedestal). `MapLogicGuns.cs` decides who has one and where a portal fits, `PortalGuns.cs` is the tool (`RawDataTool`). It moves the map's first portal of its colour (`FindPortal`), or one added at the end of the map's entities. Tested on the real `a_01`, `a_02` and `a_09` without Resonite; His log of 22:24: taken, dozens of blue portals made, and he went on through the chamber. Not known: how it lies in the hand, floor portals, guests (it lies before them).
      Left out: the shot's trail, `func_portal_bumper`, shots through grates (they stop there), the gun carrying cubes, turning people over by floor portals (they stay upright, speed is kept by `Portals.Fall`).
- [ ] **Standing on Portal's button sometimes didn't press it** (owner, 2027-01-01, screenshot). `UserRoot.FeetPosition` is the middle of the avatar's ankles (7 to 17 units above the floor in his log, more with each step); the button's sensor ends 1 unit above its top. The mod uses `GroundProjectedHeadPosition` everywhere now, and `Inside` reaches 2 units below the feet. Changes where people are for every trigger, lift, portal and arrival.
      His log of 20:56: feet at 145-146 on the pressed button, as they should be; but each step onto it let go again after 0.1 s (at 154), and the sensor waits up to a second before it opens again. Whoever is in a trigger already stays in until 6 units above it now. That part isn't seen in Resonite.
- [ ] **Portal's clocks stood at 01:59:50:00** (owner, 2027-01-01, screenshot of `testchmb_a_00`). Seconds have 60 pictures and only 8 were made; the hundredths use `StartFloatLerp` on a brush, which wasn't done. Every picture is made now, and after the last one it begins again as the engine does (`MapLogicData.PictureCounts`; Portal's `toggleTextureShouldWrap` isn't a key the engine reads).
      What goes faster than 20 pictures a second and repeats is a film each Resonite plays by itself (`MaterialControlLogic.Run`, `GltfMaterials.Film`), so hundredths aren't in step with the seconds. Owner, 21:40: counts down now. At 20:58 it still stood. What shines (`$selfillum`) is drawn a second time over the surface, and that layer kept the first picture (`BrushFaces` → `Shining(Dress(..))`); so did every other lit sign with a toggle. The test looks at all layers and their pictures now. Same for brush screens of ep1 and ep2 (`ep2_outland_12a`), not tried.
- [ ] `bm_c0a0a`: "CHECK: 2 moving materials weren't found" (his log, 2027-01-01). Not looked into.
      Missing: security cameras that turn and fall off, turrets, energy pellets, portal sounds,
      holes in the wall's collider (people are taken through at the wall, some 30 cm early, so the view jumps a little), a portal seen through a portal (Resonite doesn't draw that).
- [ ] **Episode Two's boulders** (`ep2_outland_01`, owner's screenshot 2027-01-01; he didn't say what is wrong in it). The two rocks above the tunnel are `physbox.rock.01a/b`. Measured from the picture, both are where the map puts them, with a middle about 100 units off their origin, so they hadn't fallen when it was taken. Before `relay.rockslide` that's right; after the bridge fell it's a bug. Replayed with the real model (2027-01-01): both are let go and lie still on the ground by the tunnel after about 6 s. Whether the fence breaks wasn't looked at. `TellFreed` writes to the report where such things end, or that the model has no shape.
- [ ] **Its own lamps** (`newLight_Point`, `newLight_Spot`; owner 2026-12-31: "black mesa is now insanely dark"; 2027-01-01, `GltfOwnLamps.cs`, `NewLightLogic`). 108 of 137 in the five maps: additive layers on the world and its brushes, and lights for props, people and loose things. Switched ones go on and off. **How bright is a guess**: `Intensity` / distance², gone at `Range`. Needs a comparison with the original: if it's too much or too little, `FindOwnLamps` has one place for it
- [ ] **Portals** (`env_xen_portal`, `Portals.cs`): the storm in the test chamber (`portal_storm`, 20 of them, four leave a vortigaunt), the headcrab's in `bm_c1a1a`. Length (1.5 s) is from a map; which effect goes with which size is a guess
- [ ] **The teleport stops at Eli's** (owner 2027-01-01, screenshot: "the teleporter broke here"). Cause found with his `scenes.image`: parts a scene marks as not active were left out here, and the engine never looks at that mark. `teleport03.vcd`'s first trigger, which sends the player on to Breen, belongs to such an actor. 10 of Half-Life 2's scenes lost triggers that way. With the real scenes the whole trip now runs, from start to outside by the window.
      Also: whoever a teleport has set down in the box of the next one counts as being in it while within 200 units (`setDown`); the log says where players are sent and whom a scene waits for after 5 s ("waits"). The white air there is the map's own: fully white at 460 units
- [ ] **Constraints that break, and a crash** (`Constraints.cs`, `PhysicsWorld.Rejoin`; found 2027-01-01 by replaying `d1_canals_01a`). Setting free something on a joint brought the whole process down: the joint had been solved between two things that can't move. Joints are now with the solver only while one side can move. `Break`, `TurnOff` and removing a constraint let go of what it held; the mud bridge falls. Not done: constraints that break by force (`forcelimit`).
- [ ] **The start of Episode One** (`ep1_citadel_00`, sent by the owner 2027-01-01: "check this map as well"). Replayed here with its own `scenes.image` and nothing set off by hand: Breen's speech (12 s), Alyx and the vortigaunts (30 s), the G-Man (69 s), waking up under the rubble (104 s), then Alyx talks. When you are let out comes from an animation that isn't here
      Not done: Dog throwing things by himself, the blur of the picture
- [ ] **Scenes of the episodes and Lost Coast**: with his three `scenes.image` files every scene was started once on the four maps. All start except three that the games' files don't have (`al_gravguncharge_leave01`, `razortrain_alyx_traininghack_wasteroller`, `fisherman_playerdeath`). Gestures and sequences need the models
- [ ] **A freeze** (found 2027-01-01 by a test that hung): `Teleports` was filled again while it was emptied when nobody was in the map. Fixed; it may have been behind some of his hangs
- [ ] **Models of bones only** as `npc_furniture` (`blackout.mdl`, `ghostanim_van.mdl`): left out in Builds 61 to 63, so pods and vans on them stood still. Fixed in `AddCharacter`
- [ ] **Lost Coast, Episode One, Episode Two** (`d2_lostcoast`, `ep1_citadel_01`, `ep2_outland_01`, sent by the owner 2027-01-01; `Episodes.cs`, `Converted.cs`). All three convert and run. Replayed here: six canisters are shot from the gun and land, the monastery's doors become loose, Alyx follows over hundreds of units on both episode maps. Their scenes, models, sounds and particles weren't there, so nothing about looks or talk is checked.
      Not done: enemies, weapons in hands, rollermines that roll, the energy balls, the smoke behind canisters
- [ ] **The finale** (`d3_breen_01`, sent by the owner 2027-01-01: "this map also has a lot of hl2 entities"; `Citadel.cs`). Replayed here with his `scenes.image`: the pod takes you through the trigger that starts Breen's scene, all five scenes follow each other, you are let out after 268 s, and Alyx and Eli go on. `PodLogic` is a view whose place the host tells the logic (`Input.Riders`), because only it knows where the arm's bones are.
      Not done: **everything that needs the gravity gun and its balls** (`func_combine_ball_spawner`, `weapon_physcannon`), so the fight with the machine can't be won; looking around in the pod; the prop that shows another place (`info_camera_link`); the countdown
- [ ] **Vehicles** (`Vehicles.cs`, `MapVehicles.cs`): the two police cars of `d1_trainstation_04` drive their routes. Speed, steering and sounds come from the vehicle's script; its wheels don't turn, and it drives through people
- [ ] **Slides** (`MapPanels.cs`, `GltfPanels.cs`, `PanelScreenLogic`): INFRA's `infra_office_slides`. INFRA's computers use the same files, but their text and buttons aren't shown
- [ ] **Stars and scanners** (`StarfieldLogic`, `ParticleScriptLogic`): how many stars there are is taken for 60 frames a second. The scanners (`models/Ambient_citadel_paths.mdl`) were only tested with a made-up model
- [ ] **Fourth batch of easy entities** (owner 2027-01-01: "keep going on the easy targets"; `Toggles.cs`, `GltfLooks.cs`): signs that change their picture (`env_texturetoggle`), breaking ropes, steam whose numbers change, `ai_changehintgroup`. On his maps only replayed here, with stand-in pictures for Portal 2's signs. Details under "Work" in `docs/entity-list.md`.
- [ ] **Third batch of easy entities** (owner 2027-01-01: "keep going on the simple entities"; `Helicopters.cs`, `Burning.cs`, `Nodes.cs`, `ProjectorLogic`, `InstructorHintLogic`): see the newest entry under "Work" in `docs/entity-list.md`, and there too the list of what his maps ask for and still don't get.
      Not done: explosive barrels don't explode from fire; fire doesn't spread from things; helicopters don't lean and have no wind under them
- [ ] **The view got stuck in Portal 2's opening** (`sp_a1_intro1`, owner 2027-01-01: "your view gets stuck in one place"). `camera_intro` is never disabled; its last input is `TeleportToView` after 12 s, which now also ends the view and puts the player where the camera is, as the host sees it on the model's bone (`Jump.From`). That the input ends the view is concluded from the map: nothing else could. Replayed on the real map, without Resonite. Not done: `point_viewproxy` (the shaking room).
- [ ] **Chargers could not be pressed** (`d1_trainstation_05`, owner 2027-01-01, screenshot: "i cant interact with this charger"). Only `prop_*` got collision, so `item_suitcharger`, `item_healthcharger` and `item_item_crate` had nothing a pointer could hit, in all games (`IsBody` in `GltfMapExtras.cs`). The log now says why a charger gives nothing.
      Not done: its moving arm, the bar that shows what is left
- [ ] **The small teleporter** (`d1_trainstation_05`, owner 2027-01-01, screenshot with the cactus: "can you get this thing to work"; `MaterialControl.cs`, `GltfSkins.cs`, `RotatingLogic`). Its button is the long front panel. Replayed on the real map with a stand-in cactus: ten presses, nine trips there and back, then it blows up. Fixed: the cactus sometimes came out like a shot (a blast in the hidden room behind it still got it at its old place); its screen and the eye scanner's show their frames (`material_modify_control`, `$frame` only, as looks like skins from 1000 on; also Black Mesa's `StartAnimSequence`); the rings speed up, slow down and stop where they began (`func_rotating` with flag 16 everywhere).
      Not done: what Kleiner, Alyx and Barney say when it breaks or things get knocked over (`InterjectResponse`, needs the game's response rules)
- [ ] **The men in the pipe** (`d1_canals_01a`, owner 2027-01-01: "this npc cant run his next scene unless he can see the player"; `Mortals.cs`, `GltfCollapse.cs`). The looking worked (his scene starts after a second of it); what came next was missing: the policeman who runs in and shoots him. New: `ai_goal_assault` with its rally and assault points, `npc_bullseye`, people who die (`SetHealth`, `SetDamageFilter`, `OnDeath`), policemen with pistols who shoot people the map made frail (health up to 10). Nobody shoots players. The fall is a clip worked out from the model's ragdoll; the body is gone after 30 s. Replayed on the real map with the real scenes, without Resonite
      Not done: pistols in hands, flashes and tracers, blood, `SetHealth` on props and on `!activator`, soldiers' assaults with cover and waves
- [ ] **Kleiner's lab** (`d1_trainstation_05`, owner's map, 2027-01-01; `Chargers.cs`, `Makers.cs`, `MapPictures.cs`, `MapLogicPhysics.Pull` and `Send`). Played by hand without its scenes: suit, charger to empty, plug out, carried, into its socket, Barney and Kleiner made for the last scene. To see in Resonite: whether the scenes lead from one step to the next, the cord's pull, the pictures over the view while teleporting, and the arcs. Not done: the trails of `env_effectscript`.
- [ ] Left over from `d1_trainstation_04`:
  Not done: a `renderamt` in between, such as the beams of light in `d1_trainstation_01` (`vol_light*.mdl`, 10 to 30 of 255).
  Not done: the loose boards in those stairs should break when somebody stands on them (`func_physbox` with "break on pressure", 4).
- [ ] **Second batch of easy entities** (owner 2026-12-31: "do more of the easy entities"; `Valves.cs`, `Smaller.cs`, 22 classes, listed in `docs/entity-list.md`). Valves (`momentary_rot_button`) turn while held, by the same way INFRA's held buttons use (`IHeldLogic`). Conveyors are boxes with `CharacterForceField`, like `trigger_push`. The sample maps have only three of these classes, so nearly all of it is checked by tests alone.
- [ ] **The second picture of Half-Life 2's opening** (`script_intro`, `env_zoom`; owner 2026-12-31: "the camera doesnt do the sweeping intro where you see the old set pieces"; `Intro.cs`, `ZoomLogic`, `MapLogicViews.cs`, `Sheets` in the mod's `Views.cs`). Two cameras film into textures, mixed on sheets before the eyes: a monitor's window is filled, a headset has the floating screen. The modes of `IntroScreenSpaceEffect` are approximated by adding pictures up. Checked on the map without Resonite: test chamber from 22.6 s, Citadel from 36.8 s, train from 50.7 s, end at 61.3 s. Zooms work only while a camera has the view. Owner on Build 46: "pretty close to the original", but the G-Man was doubled (two-sided sheets, fixed) and **the Citadel wasn't seen**. Traced on the exported map: that camera does look at its walls, and they are lit, so if it is still missing, read the "second camera at" lines of the log.
- [ ] **Black walls** (`tools/toolsblack*`, `tools/toolswhite` are drawn; owner 2026-12-31: "in the original game you would not see the sky"): `GltfMaterials.IsToolMaterial`. Nearly all sample maps have some: watch for black faces where there should be none.
- [ ] **Camera views** (`point_viewcontrol`; owner 2026-12-31: "show it on a floating screen if vr is detected"; `Views.cs` in `SourcePack.Base` and the mod, `MapLogicViews.cs`). On a monitor by `UserRoot.OverrideView`; if Resonite doesn't follow that within 1.5 s it logs a CHECK and uses the screen. You can't walk meanwhile on a monitor; after 5 minutes you get your view back whatever the map says. Guests keep their own view.
- [ ] **Outputs fire last first** (`LogicWorld.FireOutput`, as `AddEventAction`): on the sample maps only random choices came out differently.
- [ ] `Color` on props, `func_train`, `light_dynamic` (people and loose things only), `info_projecteddecal` and named `infodecal`s, `env_shooter` (one hidden loose prop per shooter, `SourceEntities.Gibs`), `func_dustmotes`, `func_dustcloud`, `env_smokestack`.
- [ ] **The easy ones of the engine's entity list** (owner asked 2026-12-31; all 295 sorted in `docs/entity-list.md`, `Sensors.cs`, `Silent.cs`, `SceneLists.cs`): `func_breakable_surf` breaks as a whole, not pane by pane; `func_tanktrain` runs (the falling lift of `bm_c1a1a`); `CancelAtNextInterrupt`; health inputs of props; 30 classes that have nothing to do here stay quiet in the report.
- [ ] **`env_speaker`, `player_speedmod`, `ai_goal_lead`, `ai_ally_manager`, `env_cascade_light`** (owner's coverage.md, 2026-12-31; `Speakers.cs`, `ResponseRules.cs`, `MapResponses.cs`, mod `Pace.cs`). `bm_c1a0b` names `scripts/talker/announcements.txt`, which isn't among the game's scripts: silent there. Nothing on that map activates `Kleiner_Lead`. `env_cascade_light` has nothing to show: its light is baked in, and Resonite has no shadows on baked light.
  Not done: what leaders say on the way, and **`DispatchResponse` for people**: with `ResponseRules` they could answer when spoken to (`scripts/talker/npc_*.txt`, INFRA's `infra_person_*.txt`), which needs the facts those rules ask for and their scenes at conversion.
- [ ] **`env_introcredits`, `env_lensflare`** (owner's coverage.md, 2026-12-31; `BlackMesaScreen.cs`, `MapLenses.cs`, `MapLogicLenses.cs`, mod `Lenses.cs`). No source for either; from the Valve Developer Community's pages. Guesses: sizes are units at the lamp's distance, RAY's first number goes sideways, BOW is only turned to the middle instead of bent. Not done: the sun's flare (`FlareType` 1), `FlareFile`, props and doors in between don't hide flares, guests don't have them.
- [ ] **`env_message`, `env_hudhint`, `env_credits`, `env_fade`, `env_shake`, `game_text`** (owner's coverage.md, 2026-12-31; `OnScreen.cs`, `MapTexts.cs`, `MapLogicScreen.cs`, mod `Overlays.cs`, `ScreenShaker.cs`). Not done: flag 16 of `env_shake` (ropes), "modulate" fades (shown as plain ones), the rolling of the last credits (pages instead), other languages than English, `env_instructor_hint`.
- [ ] **People sit beside their seat** (owner's screenshot, 2026-12-31, `watchclock` in d1_trainstation_01): act busy entries and exits now move people as in the engine (`Busy.cs` `Once` -> `Moved`).
- [ ] **`bm_c1a0a` didn't load after the tram ride** (owner's log, 20:26): the guard who comes along since Build 29 has the number of his template, which was counted twice when the faces were listed (`MapLogic.Faced`); the old map was already gone, so only the base plate was left. Fixed and replayed on the real map; and when a map's logic fails to start now, the map stays, without it.
- [ ] **Fog up to ten times too strong** (owner, 20:22, Black Mesa's tram ride, screenshot): the engine mixes by the square of the fog's amount; now done (`ShellsOf`). Same picture, brightness: right again with Build 34's colour test. Also in it: glows of the floor lamps show hard edges on the wall behind them.
- [ ] **Black Mesa nearly black since Build 29** (owner, 20:06, `bm_c0a0a`, screenshot): colour correction put one gamma (2.2) too many on the whole picture, avatar included; undoing it in the screenshot gives the right picture. Which side does it (the filter's lookup or the texture's profile) can't be told from here, so the mod now tests the filter with small pictures
      of plain greys through a table that turns colours upside down (`Air.FindWay`), uses the way that comes out right, and does no colour correction when none does. The log says "colour filter tested: ..." or "CHECK: no colour correction: ..." with the numbers. Same for every map with `color_correction` (all of Black Mesa, INFRA).
- [ ] **Portal 2: cubes, fizzlers, the way to the next map** (owner's coverage.md, 19:53; `Portal2Pack.cs`): `prop_weighted_cube` is a loose thing that can be carried, holds floor buttons down, lights up on them and is dissolved by `trigger_portal_cleanser` or an input, so its dropper sends another; `point_changelevel` goes to the map the game's own script names.
      With the real scripts, `sp_a1_intro1`'s exit asks for `sp_a1_intro2`. Not known for sure: the order of the looks in `metal_box.mdl` (0 clean, 1 companion, 2 clean lit, 3 rusted, 4 companion lit, 5 rusted lit). Open: dissolving isn't shown (the cube is just gone), lasers, gels, and the exit room without portals may be out of reach.
- [ ] **Scripts** (VScript, docs/vscript.md): INFRA `infra_c10_m2_reactor`'s rods, pumps, radiation and generators; Portal 2 `sp_a1_intro1`'s voices. Run here with both games' real scripts and no errors (docs/vscript.md); INFRA's raft (`tunnel3`), metro tram, cash machine, safe and drawbridge never on their maps, which aren't here. Integer division as in the game: `rods_out/37` is 0 until all rods are out.
- [ ] **INFRA's fuse puzzle** (`infra_c2_m1_reserve1`, owner 15:56): `trigger_remove` had no behaviour, so slots took nothing. Now it removes what passes its filter (`RemoveTriggerLogic`), out of the hand too. Replayed on the real map: both fuses, lever, elevator down, next map.
      Not seen in Resonite: a held thing vanishing (also from a guest's hand), reach of the slot (8 units around what you hold). The fuses are meant to be red with a bright outline (owner's screenshots of the original, 16:12); only the red haze round them was ours, see below.
- [ ] **The suit in `bm_c1a0a`** (owner's screenshot, 17:08): it appeared but nobody could take it. Now walking up to it takes it. Its outputs start the level's second half: about 45 inputs, among them the music, new conversations, guards who let you pass, `networkroom_phase2_argument`.
      Replayed on the real map from the button to the suit. Not seen in Resonite: whether the container's collision lets you near enough (72 units), and all the scenes of the second half.
- [ ] **`path_corner`** (owner, 17:08; docs/mod.md): the one in `bm_c1a0a`, `sci06_pc_06`, is a leftover nothing refers to, so Sci06's walk doesn't change. New elsewhere: INFRA's office people walk the corridors, Half-Life 2's scanners in `d1_canals_01` fly their routes (they crept over the ground before). Replayed; not seen in Resonite.
- [ ] **Crows and Half-Life 2's scanners** (owner, 17:23; docs/mod.md "Flying"). Replayed on the real maps: the scanner at the station's platform photographs you when you leave the train and then patrols; in `d1_trainstation_02` two scanners photograph citizens, the pigeon flies its path, the strider walks past with its scanner;
      INFRA's three crows at the lake and Black Mesa's two by the tram take off when you come near. Not seen in Resonite: wings, sounds, the flash, whether the strider's feet reach the street, scanners through things that aren't walls (props).
- [ ] **The game's node graph** (owner, 17:24, "read the navmesh"): `.ain` files are read now. Black Mesa's own 109 files (from the owner) are version 38 with 15 body sizes and one more number in front; Build 25 refused them all, Build 26 reads them all (17 have no nodes). In the five maps we have, every node and the revision match the map. 76 of 77 scripted walks find a way, with and without the graph; `Sci44_TCHallway` in `bm_c0a0a` finds none either way: so missing ways aren't why people there stand wrong. Files of Half-Life 2 and INFRA not seen yet; the next report's log says "node graph version ..." or why not.
- [ ] **Too reflective, guard gone** (owner, 19:00, four screenshots; Build 29): (1) the white streak on `bm_c1a0a`'s floor was the Resonite world's own sun on the reflecting layer (stock `PBS_Specular` takes every light, walls don't stop it, and there is no stock material that reflects without lights). Everything is half as bright now and blurred until that sun can add no more than a faint sheen (`ShineLook.Bounded`); `Maps.WorldSunOff` switches the sun off instead. (2) `GRD00_Door`: the mod's copy of `NextMap` had no `People`, so nobody ever came along into the next map. Unknown fields are passed on now.
- [ ] **Fog, colour correction, wind, rain, projected lights, pushes, flares** (owner, 18:48; Build 29; docs/mod.md "Weather"). Not seen in Resonite: whether fog shows rings, the tables' strength, `CharacterForceField`, whether two users each see their own. Open: projected lights that are carried along (9 in the office, 1 in Portal 2), `color_correction_volume`, ropes and trees in the wind, people aren't pushed, far flares are for the nearest player only. Colour tables aren't in the maps, so no real one was tried here.
- [ ] **INFRA's use highlight** (owner, 18:37; Build 28): things that can be used light up within 160 units and more while you look at them from within 100, with the material's mask; `infra_use_highlight_control` and `_hint` work; `Maps.UseHighlights` turns it off. On the real maps it picks 42 keycard readers, doors, notes, switches, batteries. Colour and pulse are the game's since 2027-01-02; distance and outline aren't known.
- [ ] **Ways for maps without a graph** (owner, 18:03; Build 27): `MapLogicWays.cs` lays points over all saved floors while converting and links them, as the SDK's `nav_generate.cpp` does for bots (the engine never makes nodes for its people). Used where the game's graph and the map's nodes give no way, and around furniture. Against Black Mesa's own graphs: 1132 of 1134 links on foot found again, none by a detour. Still none for scanners and birds without air nodes, and nobody jumps or climbs. Doors that stay shut aren't known to it.
- [ ] **People walk around furniture** (Build 26): ways also avoid what loose things bump into (desks, machines), except within 40 units of either end. In `bm_c0a0b`, `bm_c1a0b` and `bm_c1a1a` 3 of 39 scripted walks went through something, now none. Only on maps with loose things, since others have no such shapes saved. The first search can take some 80 ms.
- [ ] **Materials** (owner's list from coverage.md, 16:52; docs/mod.md "Surfaces"): reflections, highlights, rim light, detail textures, self-shadowing bumps, glowing flows, shaded and wet eyes. Tested with made-up textures and the real maps' cubemaps (sides join, sky is up).
      Never seen in Resonite: whether `PBS_Specular` with alpha 0 adds only its reflection, whether probes take cubemaps we make (RGBAHalf), which probe a mesh gets, flicker between the two parts, strength, **FPS** (shiny things are drawn twice), loading time.
      Still open: four-way terrain (4 materials, needs a map that has it, such as a Xen one), bump maps in reflections, dropped models.
- [ ] **Material proxies** (owner's list from coverage.md, 15:38; docs/mod.md "Material proxies"): done are texturescroll, animatedtexture, texturetransform, linearramp, sine, gaussiannoise, uniformnoise, add, subtract, multiply, divide, abs, equals, clamp, lessorequal, frac, int, wrapminmax,
      exponential, selectfirstifnonzero, currenttime, playerproximity (fixed distance), waterlod (nothing to see). Checked against every sampled material. Never seen in Resonite: right direction and speed, `AssetMultiplexer<ITexture2D>`, FPS, loading time and memory for the frames.
      Still open: **toggletexture** (Black Mesa's lamps and buttons whose picture changes with their state; `env_texturetoggle` itself is done, `GltfLooks.cs`),
      **materialmodify** for other values than `$frame`, turning textures (Xen's healing pools), force fields that react to how near you are, scan lines on opaque monitors.
- [ ] **Name plates showed the whole sheet of names** (owner, INFRA's office, 15:33): `$basetexturetransform` (and `...2` on terrain) is applied to the texture coordinates now (`GltfMaterials.Uv`), on brushes, terrain, decals, props and people. Scrolling and other proxies that move textures aren't.
- [ ] **Falling through the floor at the start** (owner, INFRA's office, Build 15, 15:25): the direct import is done before Resonite has made the collision, and the meeting puts the player at its table 0.15 s after the logic starts. The floor itself is there (replayed on the real map).
      `SourceDrop.Solid` now waits for the physics engine and a floor under the start before anyone is moved or the logic starts. The log says "collision ready after".
- [ ] **INFRA's people are dressed by the game's rules** (`Wardrobe.cs`; owner's scripts, 19:30): clothes, hair, face, eyes, skin and colours from `scripts/npc_appearances`, with the map's "no_suits" and such. Every choice was checked against the real models' parts (300 people each of the men and women, no name missing).
      Never seen in Resonite. Colours go to whole pieces (trousers, shirt, jacket, tie, shoes) because the game's shader isn't known: it picks one of five per texel by the alpha of `male_formal.vtf` and its normal map (`$morecolormasks`). So a shirt under an open jacket has the jacket's colour. The next report brings both textures ("clothes" in coverage.md); then it can be done per texel.
      The game rolls anew each time; here people keep what they get. Copies of one person (walkers) look the same.
- [ ] **Faster imports** (`FastImport.cs`, `GlbFile.cs`, `Pictures.cs`; owner's wish, 2026-12-31): maps are built directly instead of through Resonite's importer, which took 39 to 386 s. The reader is checked against SharpGLTF on four real maps; the Resonite side
      has never run. To see: the times ("built directly in", "conversion:"); the owner says it works (15:25), no report yet, whether everything looks as before (inside out, mirrored, tints, people's bones and faces), FPS while it loads. Off: `Import.FastImport`. The old way stays as fallback and for models.
- [ ] Haze from oversized glows; soft light on props; glowing screens and lamps; light shafts; reflective floors; green slime (`bm_c0a0a` to `bm_c1a0a`).
- [ ] The two scientists on the way to the second lift in `bm_c0a0b` stayed in the empty shaft (owner's screenshot, 12:53). People go with what they stand on now (`MapLogicPassengers.cs`); played through on the real map outside Resonite: both go up 705 units and get off there.
- [ ] Same seat in the tram from `bm_c0a0c` to `bm_c1a0a`. The last log has no "boards" after that arrival: look at this one first.
- [ ] The shiny lobby floor of `bm_c1a0a` (owner's screenshot of the original, 13:05): a mirror like the water's (`func_reflective_glass`, `$maxreflectivity .1`). Is 0.1 strong enough? Its `$envmapmask` (which tiles shine) isn't used, and it's as strong looking down as at a flat angle.
- [ ] The red button under the lobby desk (`bm_c1a0a`, owner 13:24): only the alarm sounded and it stayed locked, because a counter's number was refused by the `logic_case` that picks one of six scenes. Played through on the real map: presses 1 and 2 start their scenes. The same fault stopped `customs_queue_case` in `d1_trainstation_01`, `sci02_angry_case` and `SCI23_Bathroom_case`.
- [ ] The scientist at that desk (`Sci01_Lobby`) seems to stand in the floor up to his ankles (same screenshot). His place is right (512, like the floor), so it's his pose or the shoes' material; the engine puts feet on the ground with IK.
- [x] The lobby floor mirrors (same screenshot). Whether it's as strong as in the game: next line.
- [ ] The guard at the tram and other people the map brings in later (`npc_template_maker`, one at a time per template).
- [ ] The microwave: pressing it runs its whole scene (log); splash, glow and turning still need eyes.
- [ ] The black doorway in `bm_c1a0b` (`func_areaportalwindow`).
- [ ] The button with the arrows inside the lift (6 units of margin to point at).
- [ ] People stay attached to a lift after walking off (log of 08:23): let go once a second now.
- [ ] The scientist without a head next to Eli; Dr. Kleiner's own model (`scientist_kliener`, misspelt in the game); zombie and item models.
- [ ] Test chamber: cart rolls steadily, the time limit no longer ends the map, beams, sparks, steam, explosions, the trips to Xen (one landing has 309 units to the nearest floor found).
- [ ] `bm_c1a1a`: the guard being revived stays down, bodies lie on the floor (`prop_ragdoll`), fires (`Fires.cs`: at full size at once, hurt nobody).

**Half-Life 2's station, the Breencast** (`d1_trainstation_01`, asked for by the owner 2026-12-31 13:29)
- [ ] The officer and the man at the suitcases never did anything (owner's screenshot, 14:55): `luggage_script_condition`, an `ai_script_conditions`, had no logic. It waits for a player within 500 units who looks at him (50 degree cone, no wall between). Played on the real map outside Resonite:
      shove, dialogue, then the man walks off to the break room. Not seen in Resonite. The same class runs the playground's voices (`d1_trainstation_02`) and the barrel push (`d1_canals_01`).
- [ ] Dr. Breen on the big screens (`MapLogicScreens.cs`, `Screens.cs`): `point_camera` films into a `RenderTextureProvider`, `func_monitor` shows it, `env_microphone` carries his voice there. Run on the real map outside Resonite:
      12 jumbotron pieces get `camera_tv_breen`, which films only while somebody is within 3000 units. Not seen in Resonite: right way up, not mirrored, colour and brightness, lip movement, FPS.
- [x] First try showed an even blue instead of him (owner's screenshot, 13:47). The logic did everything (camera filmed from 13:46:09, card in front of it gone 13:46:28 to 13:47:08, seven lines spoken). Most likely the picture isn't repeated: the map puts
      each strip on another tile (u 0.6 to 9.3, v about -4 to -3), so all of them took the colour of one corner. Strips are on the first tile now. Reports bring what the cameras see (`logs/cameras/*.png`), which tells a bad picture from one shown wrongly.
      Confirmed by the owner (14:02): the picture is there, the right way up, and his voice comes from the screens.
- [ ] Only his chest was in the picture: the scene's `sitpose` lasts 42 s, but the first gesture put him back on his feet. Gestures go over the scene's sequence now (`CharacterLogic.Under`), as in the engine. Not seen in Resonite.
- [ ] Barney's monitor shows Kleiner's lab the same way (`kleiner_security_camera_1`). Not done: the scan lines (`$texture2`) and the flicker of the originals; they are a steady tint.

**INFRA's reserve** (`infra_c2_m1_reserve1`, owner's screenshot 2026-12-31)
- [ ] The raft: hold the wheel and it crosses, ropes and wheels go along. Switches (generators, train).
- [ ] **The dam's inside is too dark** (owner's five screenshots of the original, 16:12: floor 1.4 times, cabinets 3 to 4 times as bright as ours). INFRA's rooms are now shown as bright as the map allows (2.5 there; outdoors 1.58 as before; docs/mod.md "Exposure"),
      and the lamps in the fuses' housings glow only as far as you could see them (docs/mod.md "Glows"). Not seen in Resonite: the change of brightness at doors, whether 2.5 is right for the darkest rooms.
      Still different: the map's colour filters (`color_correction`, 4 areas: `scripts/colorcorrection/cc_reserve1_dam.raw` ...; Resonite has `LUT_Material` to try, the files aren't in any report) and fog (`173 194 203`, up to 70% at 6000 units). See section 5.
- [ ] **Lamps that are switched** (owner, 16:14: "infra makes heavy use of lights that can be turned on and off"; docs/mod.md "Lamps that are switched"): the plant's 8 lamps come on with the generators, the office's 6 with their switch, two in the hall flicker. HL2's station has them too.
      Replayed on the real map; not seen in Resonite: black or doubled spots, flickering where both copies lie in the same place, FPS. Not done: decals and animated props that stay in place don't take their light.
- [x] The mirror itself is right (owner's screenshot, 2026-12-31 11:41): right way up, trees and clouds in place.
- [x] Its checkerboard is gone (owner's screenshot, 12:34). FPS about the same with and without the mirror (90 to 100, owner).
- [ ] A white wall across the river (owner's screenshot, 12:46): sheets of mist (`card1`, `Patosumu`, `CARD/GRADIENT_001`), white brushes with `rendercolor 158 169 169`, which brush models never got. They have it now. Going through the dam's door hides `card1` (checked in the logic); `Patosumu` stays. If they still look like walls, the material is needed (`materials/card/gradient_001.vmt`).
- [ ] Ripples never arrived (log: `ripples none`): the import for baked light drops normal maps, so the ripples come as an ordinary texture now.
- [ ] A pale sheet in the reflection beside the sheet piles (same screenshot): most likely the surface facing down, exactly where the mirror cuts the world off. It lies 5 cm lower now.
- [ ] Water that mirrors (`GltfWater.cs`, `Waters.cs`): one Resonite mirror per water height, on for the water nearest to somebody above it. To look at: ripples, strength (0.6 everywhere; the games go from little below your feet to nearly all at the horizon), FPS, a headset. Still on behind walls, such as in the tunnels: the map knows what sees what (visibility lump), not read yet.

**Everywhere**
- [ ] The sun (`env_sun`), and light that follows people and loose things (docs/mod.md "Light that follows"). If wanted later: self-lit parts that don't dim, the tram and its riders' surroundings.
- [ ] Failed maps are kept for the report: nothing to do unless one fails; then look for "kept ... for the report" in the log.
- [ ] Ladders (docs/mod.md "Ladders").
- [ ] Particle files, `env_beam`, `env_spark`, `env_steam`, `env_explosion`, light sprites with `Color` and `SetScale`.
- [ ] INFRA's company car: looking at it unlocks it (`trigger_look`, `MapLogicLooks.cs`: the mod sends everyone's eyes), the door button, and on to `infra_c2_m1_reserve1`. Replayed on the real map.
      Not done: sitting in it for the ride (you stand beside it), its headlights (`env_projectedtexture`), the fade to black, the glowing outline of things you can use.
- [ ] INFRA's lifts (`infra_c1_m1_office`, unparked by the owner 2026-12-31): props change skins while the map runs (`GltfSkins.cs`, `source skin N`), `logic_coop_manager` compares the two fuses at the bottom, small props over a button let pointers through.
      Replayed on the real map outside Resonite with a rider: 7 to 8, 7 to 3 and 8 to 3, floor numbers, blackout, both fuses, doors open.
      Not done: the cabin's own lamps (`env_projectedtexture`), the shake (`env_shake`), `trigger_push` that nudges you inside.
- [ ] INFRA's opening (`infra_c1_m1_office`, owner's screenshots of the original 2026-12-31): start in the meeting's chair (`prop_vehicle_choreo_generic`), `infra_person`, `infra_boss`, `infra_walter`, `infra_crow`, seats that start scenes (`OnNPCStartedUsing`), let out by the camera's end (`teleportplayertoend`), passers-by (`aiscripted_schedule`).
      Replayed on the real map outside Resonite with made-up animations and scenes: everybody sits, all five scenes run, the player ends up in the corridor.
- [ ] The soda machine of `d1_trainstation_01` (owner 2026-12-31: "the can kept getting stuck"). The can lies in a tray inside a player clip, which stopped Resonite's laser: such blocks now have their own colliders (`source clip`) with `IgnoreRaycasts`.
      Later cans were never shown: loose things can now have copies (`MapLogic.Output.Copies`). Replayed on the real map outside Resonite with a made-up can of about the right size.
- [ ] Physics props (docs/mod.md "Physics"). The turnstile of `d1_trainstation_01`: checked on the real map outside Resonite; the owner last played that map before physics went in.
- [ ] Irises, gestures, walks in scenes; busy people; people who leave the train by its door on `d1_trainstation_01`.
- [ ] Source mods from `sourcemods` (Half-Life 2 Alone); Portal 2's test chamber doors and buttons; `prop_dynamic` animations of `sp_a1_intro1`.

**Look**
- [ ] **Decals on moving brushes** (owner 2027-01-01, `d1_trainstation_04`: "this wall is missing a decal"; the Breen poster on the secret door; `AddCarriedDecals`). They hang on the door's node and go with it. Also cracks and dirt in the intro train and the signs on Black Mesa's doors. Not done: decals on displacements (fallen leaves in `d1_trainstation_02`)

**Third batch of entities** (owner 2027-01-01: "keep going with the entities")
- [ ] INFRA: fuse boxes take only fuses (`filter_activator_model`; unknown filters let everything in), music (`infra_music`; `OnFinishedPlaying` isn't sent). Half-Life 2: the swings of `d1_trainstation_02` hang on their chains (`phys_lengthconstraint`), rubbish blows about in the station (`trigger_wind`, without its gusts). Portal 2: smoke of `env_ar2explosion`. Black Mesa: blinds with their width (`prop_scalable`), crates that fall and can be pushed (`item_crate`), `music_track`

## 4. Known problems

- [ ] Perhaps: the front of the soda machine in `d1_trainstation_01` is darker than in the game (static prop `VendingMachineSoda01a_door.mdl`; is its material `$selfillum`?). The owner didn't ask about it; the CLI's `look` would tell.
- [ ] **Loading gets very slow, nearly all of it Resonite's own import** (log of 2026-12-31, map already converted): `bm_c0a0b` 52 s, `bm_c1a0a` 131 s, `bm_c1a0b` 155 and 258 s, `bm_c1a1a` **389 s**. Fewer and smaller textures and meshes would help,
      and textures shared between maps; is it slower the longer Resonite runs? Not looked into.
- [ ] **Thunderstore lists the package as rejected** (`review_status` of `NoahsMods-ResoniteSourceImporter`): uploads succeed but the page is a 404. The reason isn't in the API; the owner has to ask. Link it in README.md once it is approved.
- [ ] GitHub's release page for 0.1.2 is missing (GitHub answered HTTP 500; it's on Thunderstore's side only). Pressing the wrong one of two workflows gave no 0.1.3 either; both lead to a release now. Done when 0.1.3 or later shows up under Releases.
- [ ] The repository has no topics and an old description; sessions here can't change them, the owner can.
- [ ] People walk through each other and you.
- [ ] "animation ... is wrong" in the log was mostly a frame of lag; it now takes two bad looks. What is left in the next report is real.
- [ ] INFRA: 390-610 parts move per second; sprites in the server room were switched 100,000 times. Switch them on this side, not one message each.
- [ ] The model of `item_ammo_glock` isn't known. `uc.ele.*` and `bang_on_window.hit1/hit2` (23 sounds in `bm_c1a1a`) aren't in the game's own scripts, nor in its own sound list for that map (`bm_c1a1a.manifest`, from the owner): leftovers, silent in the game too. Nothing to do.

## 5. Not started

**From the entity list** (`docs/entity-list.md` has the rest, with how often each is used)
- [ ] Next: `env_spritetrail`, `env_beverage`.
- [ ] `Color` only where a material says (`$blendtintbybasealpha`): a dark INFRA car has dark windows now. Needs the alpha as a mask in the material.
- [ ] `env_starfield`: the streaks of light that rush past in Half-Life 2's opening (`c_env_starfield.cpp`; `effects/spark_noz`, from 256 units ahead outward).

**Look**
- [ ] Fog (`env_fog_controller`, 10 of the last 10 maps; Resonite has a stock `FogBoxVolumeMaterial` with start, end and density to try), `color_correction` (30), bloom (`env_tonemap_controller`; exposure is in, as a middle value), `env_cascade_light`, `newxog_settings`.
- [ ] Black Mesa's own lights that are carried along (29: the tram's, the alarm lights that turn), and its rays of light (`TurnOnGodRays`). The others are in section 3.
      Also there: rooms as bright as the map allows (`LookRound`) is INFRA only; it would make nearly all of `bm_c1a0a` 1.7 times as bright. Needs a screenshot of the original from the same place.
- [ ] Lights that switch elsewhere: `env_projectedtexture` (28, INFRA).
- [ ] `env_lensflare` (86), `env_lightglow` (48 there, 402 in INFRA; seen only from the front and within 200-250 units), `renderfx`.
- [ ] `env_flare`, `env_dispenser` (Black Mesa's cans), models of `npc_protozoan` and `npc_plantlight` (names unknown; a report names candidates under "model not known" only for people and items).
- [ ] Particle parts left out ("particle part" in `coverage.md`): `render_rope`, forces (pull, twist, random), oscillating, flat sprites, moving control points.
- [ ] Runtime `Color` of props (cars), `SetBodyGroup`, body groups that animations switch; runtime skins of characters (props have them, see section 3).
- [ ] Materials: `$flowmap` water, `$selfillum` and reflections on dropped models and characters, four-way blends, Black Mesa's own shaders.
- [ ] Screens: `vgui_screen`, `env_tram_screen`; films.
- [ ] On the player's view: `env_fade` (19), `env_shake` (36), `env_message`, `game_text`, `env_credits`, `env_introcredits`, `env_hudhint`, `env_screeneffect`, `point_viewcontrol` cameras.

**INFRA's office** (`infra_c1_m1_office`; what it should look like: owner's screenshots, 2026-12-31)
- [ ] The slides on the wall: `vgui_screen` panel `infra_office_slides`, `ShowPanel`/`HidePanel` slide1-slide5. Which files they are isn't in the map; the next report brings names and a sample ("panel not shown").
- [ ] Clicking to go on to the next slide (`game_ui` `PressedAttack` -> `slide_change`). Without it the boss waits 43 s before the first slide, then goes on.
- [ ] Light from the laptops and the projector (`env_projectedtexture`), the fade at the start.
- [ ] Clothes, hair and eye colours (`shirtcolorfile`, `haircolorfile`, `eyecolorfile`, `customization`); subtitles.

**People**
- [ ] Faces and lips in scenes (`MapFaces.cs`, `MapLogicFaces.cs`, `Faces.cs`; asked for by the owner 2026-12-31 14:29): `flexanimation`, `expression`, blinking and phonemes through the model's flex rules to blend shapes. Outside Resonite: Breen's real scene moves
      INFRA's own expression files checked 2026-12-31 (owner's `expressions/`): all 54 settings read the same from .vfe as from .txt, every slider is on both office models, and a person's own face (`Wardrobe`) doesn't change how far the lips move. Lips still need the speech's .wav with lip sync, never seen for INFRA.
      29 shapes of the owner's Alyx; her blink, smile and brows look right in a rendering. Lip sync is only tested on a made-up `.wav` and `.vfe`. Not seen in Resonite: whether the importer keeps blend shapes and their names, timing against the voice, FPS.
      Not done: speech outside scenes, wrinkles, eyes that turn, faces of people a script makes later.
- [ ] Heads and eyes turn to what they look at (3,337 `lookat` in Black Mesa's scenes).
- [ ] Partial animations in scenes (`SceneBody.cs`, `GestureLayers.Bake`, `SceneLogic.Body`; the owner's idea, 2026-12-31 14:45): sequences, gestures and `head_*` curves of a scene are baked into one clip per role, standing and walking. Breen's speech has up to six gestures at once.
      Checked on the owner's Alyx: a gesture moves her upper body only, the head turns by the angles asked for. Not seen in Resonite. Not done: gestures on top of what a script or act busy has someone do (one at a time, as before), `body_*`/`chest_*`/`neck` curves, layers by pose parameter, IK.
- [ ] Blending between animations (scenes begin and end with a jump if a pose differs); weapons in hands; the glint on eyes.
- [ ] Several copies of one person from a template (loose things have them).
- [ ] `ai_goal_police` (the cop at the bin should stand in the way), `ai_goal_lead`, `ai_goal_follow`, `ai_relationship`, `assault_*`. No combat AI.
- [ ] Black Mesa's people: `StartScripting`, `GagEnable`/`GagDisable`, `EnableSpeakWhileScripting`, `AddContext`, `EnableHint`; `npc_alien_slave_dummy`.
- [ ] Scenes: `interrupt` (117 in Black Mesa), `subscene`, `generic`, `logic_scene_list_manager`, subtitles.
- [ ] `BecomeRagdoll` and animations that end in a fall (`ae_npc_ragdoll`); bodies hang loose only from the start of a map now.

**World**
- [ ] Respawning inside the map; swimming; `trigger_hurt`, `trigger_push`.
- [ ] Breaking: `Break`, health, gibs, `func_breakable_surf`, ropes, constraints that snap; other constraints; `prop_scalable` changed while the map runs.
- [ ] Items and chargers do something (they are only shown); `weapon_*`.
- [ ] `point_clientcommand`, `prop_vehicle_*` (INFRA's drive at the start, pods in the citadel), `trigger_lift`, `func_train`, `logic_coop_manager`.
- [ ] Carry over between maps: `env_global`, doors, people out of reach, held things.
- [ ] After each Resonite update: is there a rigid body component? The owner prefers the built-in physics (docs/mod.md "Physics").

**Sound**
- [ ] Triggerable soundscapes, `env_speaker`, footsteps and other sounds in animations (events 1004, 1008, 6004-6007), impacts, step sounds on ladders, Portal 2 doors and buttons.

**Whole features**
- [ ] Portal 2: portals (scripts open them now: `prop_portal.SetActivatedState`), Wheatley (`npc_personality_core`), `point_viewproxy` (the shaking room of the intro), hints.
- [ ] INFRA's reactor: `logic_autosave`, `UpgradeFlashlight`, `env_shake`, the pool's water going up and down (`func_water_analog` on a mover), particles `infra_machine_steam_leak_1`, `infra_turbine_steam_hatch`.
- [ ] Owner's full test run with the games installed (2026-12-31, 679 tests, 20 min): 5 failed, 3 causes, answered since: an old count for INFRA; the character test took another model's idle clip; Portal 2's `container_ride/lowres` and `container_ride_360` name the `.ani` of the original, now the one beside them is read. Done when `DecodesInstalledFrameMajorAnimations`, `InstalledMapsHaveTheirCharacters` and `UnhandledReportShrinksToGameClasses` pass there.
- [ ] `anim --scan` on L4D2/Portal 2/P2CE/SFM and refresh the census in docs/animation.md (Portal 2 has a debris animation with NaN positions, now held at the previous pose).

## 6. Parked by the owner

- Logic without the importer (ProtoFlux, 2026-12-30): only a compatibility idea, for later. It would also solve the last of the big guest problems. Notes for then:
  convert the simple things (relays, timers, triggers, buttons, sounds, on/off) and doors; keep trains, people and scenes in `LogicWorld`. Gain: saved worlds work and logic outlives the importer; no speed
  gain expected (0.1-0.35 ms now). Watch for: triggers firing once and not per player, cancelling delayed events (a third of all connections have a delay), import time with thousands of nodes.
  Start with a trial: button -> relay -> delay -> door + sound, then save and reload the world without the mod. Untested: creating the nodes from the mod.

---

# Older plan, by phases

Each task should land with installed-game tests (they skip when the game isn't installed). Kept for its details; where it disagrees with the sections above, those are right.
The HL2/episodic/SDK rows of `UnhandledReportShrinksToGameClasses` skip without Source SDK Base 2013 Multiplayer's `bin/halflife2.fgd`; their +1 for `env_global` is inferred.

## Queued Kanban work

Create and manage this project’s cards only on board `resonite-source` (Resonite Source Tools); pass the board explicitly. All cards below were created blocked for manual release; no workers start automatically. Commit completed, verified code/tests/docs on `main` with explicit task-owned paths and record commit SHAs in card handoffs. Do not push unless separately authorized.

| Card | Scope |
|---|---|
| `t_d35f32dc` | Stabilize stale-companion model regression tests against changing installed assets. |
| `t_39765a5e` | Validate installed SFM mounts, profile detection and per-file format variants (done locally). |
| `t_d5b42091` | Orient Y-up bind-pose models (SFM TF2 players) in glTF export (done locally). |
| `t_5fd49be9` | Investigate brush normal/face-side mismatch and verify GLB winding (done locally: exporter no longer flips by `side`). |
| `t_d298e8b9` | Prototype baked BSP lighting in GLB (done locally: `--lighting vertex` / `atlas`, docs/lighting.md). |
| `t_a0b32ff8` | Decode a bounded MDL skeletal-animation slice and export glTF tracks (done locally; docs/animation.md). |
| `t_7f50187d` | Implement numbered instance I/O proxy relays with runtime tests (done: relays 1-16, `MiscHandlers.cs`). |
| `t_1e99de09` | Resolve mount directories and VPK names case-insensitively on Linux (done locally: `PhysicalPath`). |
| `t_39608f64` | Sample one animation frame for default orientation instead of decoding the whole sequence (done: `ModelAnimations.SampleFrame`). |
| `t_689f63e1` | Decode frame-major animations; follows the shared frame-sampling work (done, incl. L4D2's Quaternion48S flags; re-scan installed games). |
| `t_eadd832b` | Export supported flex vertex deltas as named morph targets; follows lighting to serialize exporter edits (done: `--flexes`, on by default in the mod). |

## 0. Mount system (SourceFs)
- [x] Path normalization, ordered mounts with path IDs, first match wins, `AddFirst` for pakfiles.
- [x] Loose dir + VPK v1/v2 providers (ValvePak).
- [x] gameinfo.txt parsing (SteamAppId, ToolsAppId, SearchPaths with `+` path IDs).
- [x] Sdk2013 expansion: `|gameinfo_path|`, `|all_source_engine_paths|`, `custom/*`, `x.vpk` → `x_dir.vpk`.
- [x] Steam library + appmanifest discovery.
- [x] Explicit per-game dialect/profile (replace the CLI heuristic), with user override. `GameProfiles` (SourceFs) + `EngineProfile.For`; CLI `--profile`/`--dialect`/`profiles`.
- [x] Modern dialect: implicit `pakNN_dir.vpk` (all of them; INFRA maps are in pak02). Duplicate dirs mount once with merged path IDs.
- [x] Modern dialect: implicit `<mod>_dlcN`, `<mod>_<language>`, `update/`, `addons/` (L4D2 addon VPKs) rules. Check that Portal 2's and INFRA's DLC folders load.
  `GameProfile.Implicit`/`ContentName` + `MountOptions` (language, addons); VPKs before loose dirs on the Portal 2 branch; CLI `--language`, `--no-addons`, `ls`, `find --all`.
- [ ] L4D2 addon order: check `show_addon_load_order` in game against the resolver's alphabetical order (needs an installed addon).
- [ ] INFRA `COMPAT:` path ID (`infra/compatibility/<x>/`, `pakxv_*.vpk` in FileSystem_Stdio.dll): find what uses it.
- [x] SteamAppId-based cross-game mounting resolved through `SteamLibrary.FindApp` (`GameMounter.MountApp`; no installed gameinfo uses `|appid_N|`-style tokens).
- [x] User mount config (which games to mount, order, enable flags), a GMod `mount.cfg` equivalent. `MountConfig` (also reads GMod's
  mount.cfg/mountdepots.txt), CLI `--mounts`/`--no-mounts`/`--steam-root`; docs/mount-config.md.
- [x] BSP pakfile provider (zip lump 40) pushed with `AddFirst` while a map is loaded (`BspPakfileProvider.MountMap`, dispose to unmount).
- [x] Case-insensitive lookup for Linux installs (`LooseDirectoryProvider` per-directory index, `Refresh()` to rebuild).
- [x] Case-insensitive resolution of gameinfo search-path dirs and VPK names in `SearchPathResolver` (`t_1e99de09`): `PhysicalPath`
  resolves listed dirs, explicit VPKs (`x.vpk` → `x_dir.vpk`), `custom/*` roots, `pakNN_dir.vpk`, `update/`, `<mod>_dlcN[_lang]`,
  `dlc_disabled.txt`, `<dir>_<language>`, `addons/`, `addons/workshop/`, `addonlist.txt` and cross-mount `gameinfo.txt` case-insensitively
  off Windows. Exact names win; case collisions pick the ordinal-first variant and land in `MountedFileSystem.Warnings`.
  `MountOptions.CaseFolding` overrides the OS default. Not covered: numbered VPK archives (`x_000.vpk`) are opened by ValvePak by exact name.
- [x] Install SFM (app 1840): owner installed `SourceFilmmaker`; `game/usermod/gameinfo.txt` confirms AppId 1840.
- [x] Probe installed SFM mounts and formats (`t_39765a5e`): profile `sfm` (AppId 1840 in all five gameinfos, Modern, no implicit mounts),
  `GameMounter.ContentDirs[1840] = "game/usermod"`, `SfmTests`; census of 81 BSP / 8385 MDL / 19,643 VTF with 0 failures in docs/engine-branches.md.
  No VPKs installed and the listed `workshop` dir is absent. DMX sessions/animation sets stay out of scope.
- [x] Orient Y-up bind-pose models in glTF export (`t_d5b42091`, done locally): `ModelOrientation` measures sequence 0 frame 0 per file and the export
  applies it when it tips +Z over 45° (3615 SFM files, mostly TF2; 19 HL2 props); `--bind-pose` opts out. Census in docs/engine-branches.md (MDL).

## 1. Textures and materials
- [x] VTF decode via sourcepp `vtfpp` (7.0-7.6, DXT/BC, mips, cubemaps, HDR). `SourceFormats.Textures.VtfTexture`; native loads on
      linux-x64 and on win-x64 under Wine (real Windows needs the VC++ 2015-2022 redist, unverified). A managed header check stops
      truncated files from aborting the process (vtfpp throws C++ exceptions through its C API). CLI `vtf`.
- [x] VMT parsing: `patch` (`include`, `insert`, `replace`), `$`-params, shader fallbacks (`_DX9`, `_HDR_DX9`), conditional blocks
      (`<dx90`, `GPU>=1`, `hdr`) and `cond?$param`; textures resolved through the mounted VFS (`SourceFormats.Materials`). CLI `material`.
- [x] Managed fallback (`ManagedVtf`: DXT1/3/5, 8-bit formats) when vtfpp's native library doesn't load, so missing textures never stop an import.
- [ ] Real-Windows check of the sourcepp native libs (VC++ redist present in a stock Resonite install?). The mod works either way; the fallback adds one warning.
- [ ] Shader map: LightmappedGeneric/VertexLitGeneric → PBS, UnlitGeneric → Unlit, translucent/alphatest, `$bumpmap`
      (check the green channel), `$envmap`. Portal 2/Strata shader names differ, so map them per name, not per game.
- [ ] Spike: push one texture and one material onto a quad through ResoniteLink.

## 2. BSP geometry
- [x] Header probe: version, lump layout (L4D2 version-first), sprp version.
- [x] Versioned lump readers v19-v25 (find what v22/INFRA changes vs v21): planes, vertices, edges, surfedges, faces, texinfo, texdata, models.
      `BspFile` (lumps with LZMA + lump files, per-lump versions) + `BspGeometry` (also FACES_HDR/original faces, brushes/brush sides, primitives,
      LDR/HDR lighting lumps; `Validate()` cross-checks, `TriangulateFace` uses vbsp's t-junction primitives, spot-check `WriteObj`). CLI `bsp`/`bsp --scan`:
      every installed map of 11 games reads with no problems (docs/engine-branches.md "BSP geometry lumps"). v22 = 16-byte primitives only.
- [x] Brush faces → per-material submeshes, skip tools/nodraw, brush entities as separate slots.
- [ ] Coordinates/scale (`CoordinateConversion`) and winding flip, checked on `background01`.
- [ ] First map into Resonite through ResoniteLink.

## 3. Lighting (spike, then implement)
- [x] Compare baked albedo×lightmap atlases and lightmap → vertex colour (`t_d298e8b9`, docs/lighting.md): opt-in `export --lighting vertex|atlas`
      (default none, output unchanged). Vertex colours are the supported mode (full albedo detail, mapped by Resonite's importer when "Vertex Colors"
      is on); atlases have luxel-accurate light but blurry albedo. Rendered in Blender on HL2 background01 and d2_coast_08; Resonite in-client behaviour
      pending owner review (static decompile notes in the doc).
- [x] Light entities → `KHR_lights_punctual` (`--lights`, `SourceLights`; Resonite's intensity scaling unverified).
- [ ] The `PBS_MultiUV` secondary layer (two-UV lightmap) is still unexplored.
- [ ] Luxel-grid subdivision of lit faces so vertex colours carry shadow detail inside large faces.
- [x] HDR vs LDR lighting lumps, per version. INFRA ships HDR only (LDR lump empty). Measured per game in docs/engine-branches.md
      "BSP geometry lumps" (most Portal 2-branch, Black Mesa and Strata maps are HDR-only too); `BspGeometry.LitFaces` picks the pair a client loads,
      `BspLightmaps` decodes RGBExp32 per face with style selection (initial/static/all) and bounds checks.

## 4. Displacements
- [x] DISPINFO/DISP_VERTS/DISP_TRIS reader and tessellation (`SourceFormats.BspDisplacements`: dispinfo v0 176 / Strata v1 232 bytes,
      `Tessellate` → `DisplacementSurface` with flat + displaced positions, 0-1 blend alpha, clockwise indices, tri tags; `Validate()`; disps in
      `WriteObj`). CLI `bsp`/`bsp --scan` report powers, vertex/triangle totals, winding and seams: every installed displacement (11 games) reads with
      no problems (docs/engine-branches.md "Displacements").
- [ ] Blend alpha → `PBS_ColorSplat`/vertex colour for WorldVertexTransition materials; per-vertex normals across sewn neighbours.
- [ ] Lump 63 multiblend (INFRA 7 maps, Revolution 1): 4-layer `Lightmapped_4WayBlend` weights per disp vertex.

## 5. Models (SourceFormats)
- [x] MDL v44-49 + VVD v4 + VTX v7 reader (`SourceFormats.Models`: `StudioModel`, `VvdFile`, `VtxFile`, `SourceModel`): bones, bodygroups, skins,
      cdmaterials, LODs, flexes (vertex deltas), attachments, pose parameters, include models, sequence/animdesc headers; triangle lists per mesh;
      spot-check OBJ (`SourceModel.WriteObj`). CLI `mdl` (summary, OBJ) and `mdl --scan` (decode every model; ~47k across 11 installs).
- [x] Deterministic stale/unreadable-companion fallback tests (in-memory checksum-flipped HL2 bytes) instead of pinning Black Mesa's shipped
      stale `.dx90.vtx`, which a later Black Mesa update fixed (asset drift, not a loader change; docs/engine-branches.md).
- [x] MDL animation data (`t_a0b32ff8`): RLE/raw per-bone tracks, sections, external `.ani` blocks, sequence → animdesc range checks and
      `$includemodel` resolution by name (`StudioAnimationDecoder`, `ModelAnimations`; CLI `anim`, `anim --scan`; docs/animation.md).
- [x] `STUDIO_FRAMEANIM` (frame-major) animations (decoder done, not yet run on installed games): 76% of L4D2's, 14% of Portal 2's, 24% of SFM's animations (docs/animation.md census).
- [x] Static prop game lump reader v4-13 (`GameLumps`, `StaticPropLump`, `DetailPropLump` dprp v4): model dictionary, leaf list, props with
      per-version layouts (4, 5, 6, 8, 9, 11, 13 seen locally; 7/10 from gamebspfile.h), stride check, `Validate`. CLI `props` and `props --scan`.
- [x] Static props → merged per grid cell, big ones as instances (`MergeTriangles`).
- [ ] Skinned: bones, ≤3 weights/vertex, bodygroups, skin families, flexes → blendshapes.
- [x] PHY → convex colliders, and hulls for loose props.

## 6. Entities and world
- [x] 2D skybox, 3D skybox (sky_camera ×16), player start, lights (`--lights`); confirmed in-client 2026-12-30 (`--lights` not tried).
- [ ] env_cubemap → reflection probes.
- [x] Level changes load the next map in place (docs/mod.md "From map to map"; owner's idea, 2026-12-30): seen in his logs. Then (sections 1 and 5): moving guests, `env_global` states,
      Portal 2's `point_changelevel`.
- [ ] Cache: sounds are stored once for all maps (2026-12-30). Textures still sit inside each `.glb`, so maps that use the same ones each have a copy. Sharing them needs `.gltf` with outside
      images; check first that Resonite's importer reads those.
- [x] Characters: idle poses, skinning, `scripted_sequence`, `logic_choreographed_scene`, `npc_template_maker`, `ai_goal_actbusy`. The rest is in section 5.
- [ ] Black Mesa pack: characters, chargers and items are in. The owner's bms.fgd (2026-12-30: 196 classes) also has `music_track`, `env_tram_screen`, `trigger_lift`, chargers look useful).
- [x] Sounds/soundscapes (docs/mod.md "Sounds"; heard on `bm_c0a0a`). Left: triggerable soundscapes, Portal 2 doors and buttons, speech.
- [x] Brush collision → MeshCollider (`BspCollision`, `GltfExporter.AddCollision`, `SourceDrop.SetupCollision`); confirmed in-client 2026-12-30.

## 7. Tooling and UX
- [ ] CLI `import <map|model>` into a live ResoniteLink session, batched binary payloads.
- [x] Converted-asset cache keyed by content hash, game, mounts and settings (`DropImporter`, least recently used files pruned).
- [ ] Content browser over the mounted VFS (external UI or in-world).

## Core entity system and packs (see docs/architecture.md)
- [x] `SourceEntities`: entity lump parser + typed I/O graph (outputs, delay, times, targets, wildcards, `!activator`/`!self`/`!caller`).
      `EntityLump` (loose/VPK BSPs, both `lump_t` layouts, LZMA, lump files), `EntityConnection`, `IoGraph`; CLI `entities <gameinfo> <map>`/`--scan`.
- [ ] Optional FGD check for output keys: connections are detected by value shape + key name, so a stray keyvalue shaped like a
      connection (Black Mesa's single `wd`) counts as an output. Validate keys against the class's FGD outputs when a schema is loaded.
- [x] FGD reader (C#; sourcepp's C# bindings lack `toolpp`) with `@include` resolution, base() flattening and a classname coverage report
      (`SourceFormats.Fgd.FgdSchema`).
- [x] Generate handler stubs, keyvalue schemas and I/O declarations per pack from the FGD chain. `SourcePacks.HandlerStubGenerator`
      (classes first defined in one FGD, flattened `EntitySchema`), CLI `packgen <gameinfo> <x.fgd> <out.cs> [--used] [--redefined]`.
- [x] Pack contract: handler registry by classname with override order, game detection (gameinfo `game`/SteamAppId/search paths), per-player state,
      gameplay prefabs. Generic fallback for unknown classes plus an unhandled-class report per map. `src/SourcePacks` (`IGamePack`, `PackSet`,
      `EntityHandler` → abstract `SceneEntity`, `MapConverter` + `ClassReport`, `PackLoader`); CLI `packs <gameinfo> <map>|--scan [--packs dir]`.
      Baseline counts in docs/engine-branches.md "Pack coverage baseline". Prefabs/player state are declarations only until SourceToResonite consumes them.
- [x] `SourcePack.Base`: the shared engine entities (logic, math, triggers, func_*, props, env_*, ambient, path, changelevel).
      205 base.fgd stubs (SDK 2013 + Portal 2-branch union) + 5 engine classes; I/O docs and runtime logic for the logic/trigger/door/mover/
      prop/env set; `SourcePacks.Logic.LogicWorld` simulates map I/O (INFRA alarm and helicopter chains in `BasePackTests`). With Base loaded the
      unhandled report of INFRA/HL2/ep2/SDK 2013 maps holds only halflife2/portal2/INFRA classes and HL2 item boxes (docs/engine-branches.md).
- [x] Base pack logic: info_particle_system, env_global, env_entity_maker, math_remap/colorblend, func_breakable, point_teleport, game_text.
- [ ] Base pack logic for the remaining stubs that maps drive by I/O: point_viewcontrol, logic_measure_movement, phys_* (motion), env_message.
- [ ] `SourcePack.HL2`: HL2 items/pickups first. Weapons, NPC AI and physics come later (see the architecture doc's HL2 baseline section).
- [ ] Pack loading in the BepisLoader host (one plugin per pack, hard dependency on core). In the CLI, load packs from a folder
      (CLI part done: `PackLoader.LoadFolder`, `--packs <dir>`, default `packs/` next to the CLI).
- [ ] Validate the generality: one SDK 2013 SP mod map plus one HL2 map convert with only Base + HL2.
- [x] Coverage pass of the whole Resonite-free pipeline (mount → geometry → displacements → props → models → materials/VTF decode → entities →
      packs → logic) over every map of HL2/ep1/ep2/Lost Coast, SDK 2013 SP and INFRA: `SourcePacks.Coverage.MapPipeline`, CLI `coverage`,
      `scripts/coverage.sh`; report in docs/coverage.md (218 maps, 0 crashes; failures are the 0-byte `d2_coast_02` and the corrupt `ep1_citadel_00_demo`).
- [x] Base (numbering confirmed in hl2sdk portal2 `func_instance_io_proxy.cpp`: 1-16, activator = the proxy): `func_instance_io_proxy` must accept the numbered `OnProxyRelay1`..`N` **inputs** compiled maps send (vbsp instance collapsing; INFRA
      sends at least 52) and fire the matching numbered output. The FGD only lists `ProxyRelay`/`OnProxyRelay`; confirm the numbering against a Portal 2-branch server.
- [x] INFRA's pack builds on the HL2 pack (2026-12-30) for the halflife2.fgd classes it shares: `logic_choreographed_scene`, `scripted_sequence`, characters. Still missing there:
      `logic_achievement`, ...
- [ ] Re-run `scripts/coverage.sh` after reader or pack changes and refresh docs/coverage.md; extend it to Portal, Portal 2, L4D2, BMS, P2CE, Revolution.

## INFRA pack (`SourcePack.Infra`; see docs/infra-port.md)
- [ ] M1: `infra_c1_m1_office` explorable (geometry, materials, props, HDR lighting, sound, sky).
- [x] Entity lump parser (C#) + I/O connection model (outputs, delays, `times`, `!activator`, wildcards). All 49 maps: 76,512 entities,
      161 classes, 39,618 connections (all ESC), 612 unresolved targets (`EntityTests.ParsesEveryInfraMap`).
- [ ] Spike: generate ProtoFlux + Dynamic Impulses over ResoniteLink for a relay → door chain.
- [ ] Entity prefab library: logic_*, math_counter, triggers, func_door/movelinear/tracktrain, buttons, prop_door_rotating, ambient_generic.
- [ ] INFRA gameplay: camera + camera targets, flashlight + batteries, documents, use highlights, stats vs mapdata.txt, geocaches, music.
- [ ] Map-to-map travel (changelevel/landmark) with persisted stats; autosave respawn.
- [x] Physics substitute for prop_physics puzzles: our own BepuPhysics world (docs/mod.md "Physics").
- [x] MDL sequence → `AnimX` → `Animator` for animated props on maps, rigid per bone (docs/mod.md "Logic"); seen in Resonite, skinned characters too.
- [x] The 25 VScript scripts: run as they are (docs/vscript.md).
- [ ] The boss, crane and boat set pieces.
- [ ] Tier 3: projected textures, particles (.pcf: format and plan in docs/particles.md), color correction, water that follows its flow map (now it drifts one way). Fog: Resonite's `FogBoxVolumeMaterial`, linear, with `BlendMode.Transparent` (colour times opacity) and `AccumulationRate` = density / length is the engine's formula. It needs the depth picture and would fog the 2D sky, which the engine doesn't: draw the sky after it.

## glTF export (works today; `export` CLI command)
- [x] Models → .glb with skeleton, skin weights, materials and textures.
- [x] Maps → .glb with world, displacements, brush entities, static props, model entities.
- [x] Basic GLB geometry import into Resonite: owner reports exported GLBs loaded and geometry appeared.
- [x] Brush normals and winding (`t_5fd49be9`): `dface_t.planenum` is already the front plane, so the exporter no longer negates it for `side` 1
      (29-40% of HL2 brush triangles had backward normals). `GltfNormalTests`: synthetic quads with side 0/1 (v20, v25), a synthetic displacement,
      and HL2 background01/d1_trainstation_01/d2_coast_08 checked through SharpGLTF against each triangle's counter-clockwise normal
      (docs/engine-branches.md "Winding"). Not re-imported into Resonite after the fix.
- [ ] Verify remaining in-Resonite behavior: import dialog settings, scale, material mapping, skeletons and performance of big maps (INFRA office = 9.4k nodes). Geometry loading alone does not verify these.
- [x] Lighting: lightmap → vertex colours or baked atlases (`--lighting vertex|atlas`, docs/lighting.md; not imported into Resonite yet).
- [x] Light entities as KHR_lights_punctual (`--lights`).
- [x] Animations (MDL sequences) in the .glb: `export --sequence <label>|'*'` [--blend x,y], sampled per source frame, loop/fps in extras;
      checked with SharpGLTF and Blender frame renders, not yet imported into Resonite. Delta, blend sweeps, root motion and IK are gaps (docs/animation.md).
- [x] Flexes (morph targets) in the .glb (`--flexes`): left/right pairs split, odd ramps named `name [t0 t1 t2 t3]`. Flex rules/controllers aren't exported.
- [x] WorldVertexTransition blend (second texture by displacement alpha), overlays/decals, ropes (2026-12-30, `GltfDecals`).
- [x] Split the world mesh on a grid so Resonite can cull it (`SplitUnits`, `--split`).

## Mod (primary import path; see docs/reference-mod-notes.md)
- [x] `src/SourceImporter.Mod` builds and stages (docs/mod.md); Thunderstore pack and an in-client run are done. Original plan: BepisLoader plugin following ResoniteMario64's csproj (modding NuGet feed, publicizer, GameLibs fallback,
      GamePath for `/mnt/steamdrive/...` and `E:\...` Resonite installs, post-build copy, Thunderstore pack). Fatal-load panel.
- [ ] Tag/component vocabulary for converted entities (interactables, triggers, ladders, water) shared by converted maps, dropped models and user-built prefabs.
- [ ] Co-op test: section 1.

## Physics (research)
- [x] (Done 2026-12-30, docs/mod.md "Physics"; kept for the reasoning.) Research: emulate Source/Havok rigid bodies with a mod-side physics engine. Resonite **already ships BepuPhysics 2.4** (`BepuPhysics.dll`,
      used for its colliders). BEPU v2 is a full 3D rigid-body engine, so a mod could run its own BEPU simulation for converted props instead of pulling in another engine.
      Box2D is 2D only, so it wouldn't fit. Jolt (via bindings) is the alternative if BEPU falls short. Questions:
      - one authority simulates and writes synced transforms (the ResoniteMario64 model);
      - interaction with Resonite grabbing and colliders;
      - PHY → convex hulls, constraints (`phys_*`);
      - cost with ~1k props;
      - non-modded guests see synced results only.

## Testing on Linux (see docs/testing-linux.md)
- [x] Linux client runs with mods (owner, 2026-12-30).
- [x] Enable BepisLoader on Linux (hookfxr) and load our plugin (`scripts/install-mod.sh`, confirmed 2026-12-30).
- [ ] Decide on headless: install the headless branch to a second dir for co-op tests, or test with the desktop client.

## 8. Later
- [x] **Drag-and-drop import (wanted by the user)**, works (docs/mod.md). Original plan: a BepisLoader mod so dropping a Source `.bsp` or `.mdl` (or a `.vpk`) into Resonite imports it like any supported file. Hook `UniversalImporter` with a Harmony prefix (same hook as the installed ZipImporter/MTLImporter mods) and reuse SourceFs/SourceFormats/SourceToResonite in-process. Dropped loose files need their game mounted to resolve materials/models: auto-detect the owning game from the path (walk up to `gameinfo.txt`), else fall back to the user mount config.
- [ ] Per-client `source://` mount (each client resolves from its own install; see the research doc's caveats).
- [ ] Animations of dropped models (maps have them) and SFM DMX. This is a stated goal: needed for playable levels and for animated dropped models.
