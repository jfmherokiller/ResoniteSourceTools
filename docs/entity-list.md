# The engine's entity list, sorted

The 295 classes of the Valve wiki's "All games" list (owner's screenshot, 2026-12-31), against Source SDK 2013's code and the sample maps. Numbers in brackets: how often the 13 sample maps use one; none = not at all.

| | Classes |
|---|---|
| Work, as far as Resonite can show them | 120 |
| Nothing to do in Resonite (saved games, console commands, weapons, ...) | 38 |
| **Easy: what they need is there** | 38 |
| Harder, or needs a decision | 55 |
| Made by the game's code while it runs, or a base class: maps hardly ever place them | 44 |

## Easy, by how much they are used

| Class | What it needs |
|---|---|
| `info_projecteddecal` (14) | a decal shot along its direction; `bm_c1a0b` shows scorch marks with it when things blow up |
| `env_shooter` (9), `env_rotorshooter`, `gibshooter` | throws pieces of a model |
| `func_dustmotes` (6) | particles in a brush, as rain is done |
| `env_smokestack` (6) | a steady stream of particles, as `env_steam` |
| `light_dynamic` (4) | on, off, colour: like the lamps that switch |
| `func_train` (3) | the older kind of train; walks `path_corner`s (sparks along the fence in d1_trainstation_01) |
| `env_funnel` (2) | one burst of particles |
| `env_muzzleflash` (1) | one flash |
| `env_texturetoggle` (1) | switches between the pictures of a texture, as skins do |
| `logic_collision_pair` (1) | two things that go through each other (the seesaw in d1_trainstation_02) |
| `env_laser` | `env_beam` with one end that follows something |
| `env_viewpunch` | a nudge to the view: `env_shake` has all it takes |
| `env_dustpuff`, `env_splash` | a burst of particles |
| `env_bubbles`, `env_embers`, `func_dustcloud` | particles in a brush |
| `func_plat` | a lift from older games |
| `momentary_rot_button` | a valve you turn |
| `func_conveyor` | a moving floor |
| `game_zone_player` | counts who is inside |
| `logic_measure_movement` | one thing copies how another moves |
| `trigger_soundscape` | a soundscape inside a brush |
| `trigger_gravity` | gravity inside a brush |
| `target_changegravity` | gravity |
| `env_screenoverlay` | a picture over the view, as fades are |
| `entityflame`, `env_entity_igniter` | sets things on fire |
| `env_beverage`, `item_sodacan` | a can to drink |
| `func_pushable` | a box to push |
| `tanktrain_aitarget` | gives a train another target |
| `prop_sphere` | a prop that rolls |
| `ai_changetarget` | gives a person another place to go |
| `env_spritetrail` | a ribbon behind something |
| `func_water` | a door made of water |

Not classes but inputs, and used more than any of these: **`Color` on `prop_dynamic` and `prop_dynamic_override`** (152, two INFRA maps: the cars all keep one colour), `RunScriptCode` on things without a script of their own (35), `SetParentAttachment` on `info_target`, ropes and props whose parent is no character.

## Harder

| Class | Why |
|---|---|
| `point_viewcontrol` (15) | takes your view over: unpleasant in VR, and INFRA opens with it. Needs a decision |
| `env_zoom` (8) | Resonite has no zoom in VR |
| `env_particlescript` (6) | a model whose bones carry particles (the citadel, d1_canals_01) |
| `phys_lengthconstraint` (4) | ropes that hold |
| `phys_constraintsystem` (2), `phys_ragdollconstraint` (2), `phys_constraint`, `phys_pulleyconstraint`, `phys_slideconstraint` | joints |
| `point_hurt` (3) | there is no health |
| `trigger_wind` (3) | wind on loose things |
| `vgui_screen` (2), `vgui_screen_team` | pictures drawn by the game's code |
| `env_screeneffect` (2) | needs a filter over the view |
| `material_modify_control` (2) | changes one value of a material while the map runs |
| `phys_spring` (2) | Resonite has no springs |
| `game_ui` (1) | takes your keys over |
| `func_smokevolume` (1) | smoke that fills a room |
| `func_water_analog` (1) | INFRA's water levels |
| `phys_thruster` (1), `phys_keepupright`, `phys_magnet`, `phys_motor`, `phys_torque` | forces |
| `ai_changehintgroup` (1) | fights |
| `env_effectscript` | the same |
| `phys_convert` | turns a brush into a loose thing |
| `physics_cannister` | a gas bottle that flies off |
| `trigger_vphysics_motion` | slows loose things |
| `trigger_impact` | shoves loose things |
| `point_playermoveconstraint`, `trigger_playermovement` | how you walk |
| `env_player_surface_trigger` | what you stand on |
| `env_entity_dissolver`, `env_ragdoll_boogie` | the dissolve effect |
| `prop_vehicle`, `prop_vehicle_driveable` | vehicles |
| `func_trackautochange`, `func_trackchange` | switches for trains |
| `func_traincontrols` | driving a train |
| `env_blood`, `env_gunfire`, `env_tracer`, `func_guntarget` | needs shooting |
| `tanktrain_ai` | a train that drives by itself |
| `env_firesensor`, `env_firesource` | fire that spreads |
| `env_quadraticbeam` | a bent beam |
| `env_physwire` | a wire |
| `ai_sound` | noises for people to notice |
| `point_message` | text for developers |
| `fish`, `func_fish_pool` | fish |
| `keyframe_track`, `move_keyframed` | paths with curves |

## Work

New on 2026-12-31: `func_breakable_surf` (31), `filter_damage_type` (1), `filter_enemy` (1), `func_tanktrain` (1), `logic_scene_list_manager` (1), `filter_activator_team`, `logic_lineto`, `logic_multicompare`, `point_anglesensor`, `point_proximity_sensor`, `trigger_brush`, `trigger_proximity`. Also other names for the same code (`Entity.ClassName` gives the usual one): `dynamic_prop`, `physics_prop`, `prop_physics_multiplayer`, `prop_physics_respawnable`, `physics_prop_ragdoll`, `func_physbox_multiplayer`, `env_steamjet`, `light_glspot`, `scripted_scene`, `momentary_door`, `vgui_screen_team`.

`trigger_hurt` fires its outputs and hurts nobody: there is no health.

`env_sprite` (2542), `prop_dynamic` (2222), `light_spot` (1692), `infodecal` (1390), `light` (1207), `prop_physics` (1087), `ambient_generic` (698), `info_target` (567), `logic_relay` (526), `prop_dynamic_override` (518), `env_lightglow` (444), `path_track` (392), `prop_physics_override` (351), `keyframe_rope` (312), `logic_choreographed_scene` (286), `env_soundscape` (276), `trigger_once` (251), `trigger_multiple` (218), `func_brush` (215), `env_spark` (179), `prop_door_rotating` (167), `move_rope` (157), `path_corner` (149), `env_beam` (148), `func_button` (128), `func_areaportal` (120), `func_door` (112), `logic_timer` (109), `logic_auto` (77), `logic_case` (68), `logic_branch` (66), `point_spotlight` (66), `func_rotating` (65), `func_illusionary` (61), `env_shake` (60), `func_tracktrain` (60), `func_door_rotating` (57), `info_player_start` (56), `info_ladder_dismount` (45), `env_fire` (44), `func_breakable` (43), `point_template` (40), `math_counter` (39), `env_explosion` (33), `env_hudhint` (31), `filter_activator_name` (29), `env_physexplosion` (28), `env_soundscape_proxy` (27), `env_fog_controller` (26), `env_steam` (26), `func_clip_vphysics` (26), `func_wall` (23), `trigger_changelevel` (21), `info_landmark` (20), `env_fade` (18), `env_global` (18), `light_environment` (18), `trigger_hurt` (16), `func_areaportalwindow` (15), `trigger_transition` (15), `env_microphone` (14), `filter_activator_class` (14), `trigger_look` (14), `phys_hinge` (13), `worldspawn` (13), `point_teleport` (12), `func_physbox` (11), `logic_branch_listener` (11), `game_text` (10), `phys_ragdollmagnet` (9), `prop_ragdoll` (8), `trigger_remove` (8), `sky_camera` (7), `env_message` (6), `func_ladderendpoint` (6), `func_useableladder` (6), `trigger_push` (6), `trigger_teleport` (6), `env_entity_maker` (4), `env_physimpact` (4), `env_wind` (4), `info_teleport_destination` (4), `env_credits` (3), `env_sun` (3), `filter_multi` (3), `func_movelinear` (3), `func_precipitation` (3), `player_speedmod` (3), `func_platrot` (2), `math_remap` (1), `phys_ballsocket` (1), `dynamic_prop`, `env_soundscape_triggerable`, `env_steamjet`, `func_physbox_multiplayer`, `func_rot_button`, `func_wall_toggle`, `light_glspot`, `logic_compare`, `math_colorblend`, `momentary_door`, `multisource`, `path_corner_crash`, `physics_prop`, `physics_prop_ragdoll`, `prop_physics_multiplayer`, `prop_physics_respawnable`, `scripted_scene`

## Nothing to do

`src/SourcePack.Base/Silent.cs` has the reasons. `func_lod`, `logic_navigation` and the `info_` ones need nothing at run time.

`func_occluder` (24), `trigger_autosave` (22), `shadow_control` (12), `logic_autosave` (10), `water_lod_control` (6), `point_clientcommand` (5), `func_lod` (4), `logic_navigation` (4), `player_weaponstrip` (1), `point_servercommand` (1), `commentary_auto`, `func_vehicleclip`, `game_end`, `game_gib_manager`, `game_player_equip`, `game_player_team`, `game_ragdoll_manager`, `game_score`, `game_weapon_manager`, `handle_dummy`, `handle_test`, `info_constraint_anchor`, `info_intermission`, `info_mass_center`, `info_null`, `info_player_deathmatch`, `player_loadsaved`, `point_commentary_node`, `point_devshot_camera`, `point_enable_motion_fixup`, `target_cdaudio`, `te_tester`, `team_manager`, `test_effect`, `test_proxytoggle`, `test_traceline`, `trigger_cdaudio`, `trigger_togglesave`

## Made by the game's code

`env_particlelight` (3), `_firesmoke`, `_plasma`, `beam`, `cycler_flex`, `entity_blocker`, `env_detail_controller`, `env_fire_trail`, `env_glow`, `env_movieexplosion`, `env_particle_trail`, `env_particlefire`, `env_particlesmokegrenade`, `env_rockettrail`, `env_smoketrail`, `env_sporeexplosion`, `env_sporetrail`, `event_queue_saveload_proxy`, `filter_base`, `funcbaseflex`, `gib`, `grenade`, `instanced_scripted_scene`, `logic_proximity`, `phys_bone_follower`, `physics_entity_solver`, `physics_npc_solver`, `player`, `player_manager`, `prop_dynamic_ornament`, `prop_ragdoll_attached`, `raggib`, `scene_manager`, `simple_physics_brush`, `simple_physics_prop`, `soundent`, `spark_shower`, `spotlight_end`, `trigger`, `trigger_serverragdoll`, `viewmodel`, `waterbullet`, `window_pane`, `world_items`
