# The engine's entity list, sorted

The 295 classes of the Valve wiki's "All games" list (owner's screenshot, 2026-12-31), against Source SDK 2013's code and the sample maps. Numbers in brackets: how often the 13 sample maps use one; none = not at all.

| | Classes |
|---|---|
| Work, as far as Resonite can show them | 170 |
| Nothing to do in Resonite (saved games, console commands, weapons, ...) | 39 |
| **Easy: what they need is there** | 7 |
| Harder, or needs a decision | 35 |
| Made by the game's code while it runs, or a base class: maps hardly ever place them | 44 |

## Easy, by how much they are used

| Class | What it needs |
|---|---|
| `trigger_gravity`, `target_changegravity` | gravity |
| `entityflame` | sets its parent on fire |
| `env_beverage`, `item_sodacan` | a can to drink |
| `env_spritetrail` | a ribbon behind something |
| `func_water` | a door made of water |

Not classes but inputs: `RunScriptCode` on things without a script of their own (35), `SetParentAttachment` on `info_target`, ropes and props whose parent is no character.

## Harder

| Class | Why |
|---|---|
| `env_screeneffect` (2) | needs a filter over the view |
| `game_ui` (1) | takes your keys over |
| `func_water_analog` (1) | INFRA's water levels |
| `phys_thruster` (1), `phys_keepupright`, `phys_magnet`, `phys_motor`, `phys_torque` | forces |
| `env_effectscript` | the same |
| `physics_cannister` | a gas bottle that flies off |
| `trigger_vphysics_motion` | slows loose things |
| `trigger_impact` | shoves loose things |
| `trigger_playermovement` | how you walk |
| `env_player_surface_trigger` | what you stand on |
| `env_entity_dissolver`, `env_ragdoll_boogie` | the dissolve effect |
| `func_trackautochange`, `func_trackchange` | switches for trains |
| `func_traincontrols` | driving a train |
| `env_blood`, `env_gunfire`, `env_tracer`, `func_guntarget` | needs shooting |
| `tanktrain_ai` | a train that drives by itself |
| `env_firesensor`, `env_firesource` | fire that spreads |
| `env_quadraticbeam` | a bent beam |
| `env_physwire` | a wire |
| `point_message` | text for developers |
| `fish`, `func_fish_pool` | fish |
| `keyframe_track`, `move_keyframed` | paths with curves |

## What the owner's maps ask for and don't get

Counted on 2027-01-01 by sending every input of his 16 maps once to its target. Scripts aside (they run when the game's scripts are there), what is left: `InterjectResponse` (21), portals (4), turrets (`func_tank`, 8), `env_screeneffect` (4), `point_viewproxy` (2), `SetBodyGroup` on Kleiner (2), noises for people to notice (`ai_sound`, 3).

## Work

New on 2027-01-01, the eighth, from `ep1_citadel_00`: `prop_vehicle_choreo_generic` takes you along when it hangs on something (the same view as a pod's; `Use` gets you in, `Unlock` lets you out after a second), `cycler`, `$warpparam` of `material_modify_control` (somebody is there or gone, without the bending). Quiet: `env_screeneffect`, its other values, what `npc_dog` is told about throwing.

New on 2027-01-01, the seventh, from Lost Coast and the episodes: `ai_goal_follow`, `env_headcrabcanister` (no trail of smoke, no headcrabs), `phys_convert` (things with a model; brushes and trains aren't done), `env_entity_dissolver` (gone after a second, without the glow), `logic_playerproxy`, `item_item_crate` (a loose box), `weapon_*`, `npc_rollermine`, `npc_puppet`, `Alpha` on anything (seen or not, nothing in between). Quiet: `npc_enemyfinder`, `ai_sound`, `ai_npc_eventresponsesystem`, `point_combine_ball_launcher`, `info_target_gunshipcrash`, `trigger_weapon_dissolve`, `trigger_waterydeath`, `item_dynamic_resupply`, `item_ammo_crate`.

Left on those three maps: `phys_ragdollmagnet` of the energy field, `func_tank`, `phys_thruster`, `phys_torque`, a rope on somebody's eyes.

New on 2027-01-01, the sixth: `vgui_screen` with a layout file (INFRA's; pictures and boxes, no text or buttons; Portal 2's progress signs are drawn by its code), `env_particlescript`, and of Half-Life 2's own: `prop_vehicle*` with `npc_vehicledriver` (they drive; nobody can get in), `prop_vehicle_prisoner_pod` (a view from its seat; you can't look around in it), `npc_furniture`, `env_citadel_energy_core`, `env_alyxemp` (without its beam), `env_starfield` (only while a camera of the map has the view). Quiet: `info_teleporter_countdown`, `trigger_vphysics_motion`, `func_combine_ball_spawner`, `info_camera_link`, `npc_heli_avoidsphere`, `trigger_weapon_strip`.

New on 2027-01-01, the fifth: `env_texturetoggle` (1; brushes and overlays whose material has the `ToggleTexture` proxy; each picture is a look like a skin), `info_overlay_accessor` (the signs it switches), `ai_changehintgroup` (1), ropes that break (they hang straight down, without swinging), `JetLength`, `Rate`, `Speed` and `SpreadSpeed` of `env_steam` (to the last values the map gives; steps between are not shown), `ForceThisNPCToLeave`. Quiet: `infra_phone_signal`, `infra_camera_target`, what `npc_combine_camera` is told, a prop's `SetLightingOrigin`.

New on 2027-01-01, the fourth: `npc_helicopter` (7), `npc_combinegunship`, `npc_combinedropship` (fly along `path_track`s; no hunting, shooting or leaning), `env_flare` (2), `env_instructor_hint` (5, with the other hints instead of in the room), `phys_constraint`, `phys_ragdollconstraint`, `phys_slideconstraint`, `phys_pulleyconstraint` (hold things still until they are broken; `phys_hinge`, `phys_ballsocket` and `phys_lengthconstraint` let go too now), `LightColor` of `env_projectedtexture`, `Ignite` on props and people, `BecomeRagdoll` on people, hints that are switched. Quiet, as there is nothing to do: `point_hurt`, `info_game_event_proxy`, `ai_speechfilter`, `info_node_link`.

New on 2027-01-01, for `d1_trainstation_05`: `point_tesla` (13), `npc_maker` (19), `item_suitcharger` and `item_healthcharger`, `func_smokevolume` (10), `phys_spring` (3), `env_screenoverlay` (3), `point_playermoveconstraint` (only tells when somebody went too far), `trigger_physics_trap` (things are gone at once), `logic_achievement` (nothing to do). Triggers and `point_teleport` now send people and things elsewhere too, not only players; `ForceDrop` takes something out of a hand.

New on 2027-01-01, the third: `phys_lengthconstraint` (4), `phys_constraintsystem` (2), `trigger_wind` (3). Not on the wiki's list, as they belong to one game: `env_xen_portal`, `env_xen_portal_template`, `newLight_Point`, `newLight_Spot`, `newLight_Dir`, `music_track`, `prop_scalable`, `item_crate`, `npc_alien_slave_dummy` (Black Mesa), `infra_music`, `filter_activator_model` (INFRA), `env_ar2explosion`.

New on 2026-12-31, the second batch: `env_funnel` (2), `env_muzzleflash` (1), `logic_collision_pair` (1), and, on none of the sample maps: `momentary_rot_button`, `func_plat`, `func_conveyor`, `logic_measure_movement`, `env_laser`, `env_viewpunch`, `env_dustpuff`, `env_splash`, `env_bubbles`, `env_embers`, `env_rotorshooter`, `gibshooter`, `env_entity_igniter`, `game_zone_player`, `trigger_soundscape`, `ai_changetarget`, `tanktrain_aitarget`; `prop_sphere` and `func_pushable` are loose things like any other. What they leave out: a conveyor's texture doesn't scroll; `env_viewpunch` is a short shake; `env_splash` doesn't look for the water; an `env_laser` has no sprite at its end and throws no sparks; bubbles and embers keep the density of the map.

New on 2026-12-31: `env_zoom` (8, while a camera has the view), `func_breakable_surf` (31), `point_viewcontrol` (15), `info_projecteddecal` (14), `env_shooter` (9), `env_smokestack` (6), `func_dustmotes` (6), `light_dynamic` (4), `func_train` (3), `filter_damage_type` (1), `filter_enemy` (1), `func_tanktrain` (1), `logic_scene_list_manager` (1), `filter_activator_team`, `func_dustcloud`, `logic_lineto`, `logic_multicompare`, `point_anglesensor`, `point_proximity_sensor`, `trigger_brush`, `trigger_proximity`. Also other names for the same code (`Entity.ClassName` gives the usual one): `dynamic_prop`, `physics_prop`, `prop_physics_multiplayer`, `prop_physics_respawnable`, `physics_prop_ragdoll`, `func_physbox_multiplayer`, `env_steamjet`, `light_glspot`, `scripted_scene`, `momentary_door`, `vgui_screen_team`.

`point_viewcontrol` is a view on a monitor and a floating screen in a headset (`Maps.Views`). `light_dynamic` lights people and loose things, not walls. `Color` tints a whole prop, windows and tyres too (the game tints only what the texture's alpha says).

`trigger_hurt` fires its outputs and hurts nobody: there is no health.

`env_sprite` (2542), `prop_dynamic` (2222), `light_spot` (1692), `infodecal` (1390), `light` (1207), `prop_physics` (1087), `ambient_generic` (698), `info_target` (567), `logic_relay` (526), `prop_dynamic_override` (518), `env_lightglow` (444), `path_track` (392), `prop_physics_override` (351), `keyframe_rope` (312), `logic_choreographed_scene` (286), `env_soundscape` (276), `trigger_once` (251), `trigger_multiple` (218), `func_brush` (215), `env_spark` (179), `prop_door_rotating` (167), `move_rope` (157), `path_corner` (149), `env_beam` (148), `func_button` (128), `func_areaportal` (120), `func_door` (112), `logic_timer` (109), `logic_auto` (77), `logic_case` (68), `logic_branch` (66), `point_spotlight` (66), `func_rotating` (65), `func_illusionary` (61), `env_shake` (60), `func_tracktrain` (60), `func_door_rotating` (57), `info_player_start` (56), `info_ladder_dismount` (45), `env_fire` (44), `func_breakable` (43), `point_template` (40), `math_counter` (39), `env_explosion` (33), `env_hudhint` (31), `filter_activator_name` (29), `env_physexplosion` (28), `env_soundscape_proxy` (27), `env_fog_controller` (26), `env_steam` (26), `func_clip_vphysics` (26), `func_wall` (23), `trigger_changelevel` (21), `info_landmark` (20), `env_fade` (18), `env_global` (18), `light_environment` (18), `trigger_hurt` (16), `func_areaportalwindow` (15), `trigger_transition` (15), `env_microphone` (14), `filter_activator_class` (14), `trigger_look` (14), `phys_hinge` (13), `worldspawn` (13), `point_teleport` (12), `func_physbox` (11), `logic_branch_listener` (11), `game_text` (10), `phys_ragdollmagnet` (9), `prop_ragdoll` (8), `trigger_remove` (8), `sky_camera` (7), `env_message` (6), `func_ladderendpoint` (6), `func_useableladder` (6), `trigger_push` (6), `trigger_teleport` (6), `env_entity_maker` (4), `env_physimpact` (4), `env_wind` (4), `info_teleport_destination` (4), `env_credits` (3), `env_sun` (3), `filter_multi` (3), `func_movelinear` (3), `func_precipitation` (3), `player_speedmod` (3), `func_platrot` (2), `math_remap` (1), `phys_ballsocket` (1), `dynamic_prop`, `env_soundscape_triggerable`, `env_steamjet`, `func_physbox_multiplayer`, `func_rot_button`, `func_wall_toggle`, `light_glspot`, `logic_compare`, `math_colorblend`, `momentary_door`, `multisource`, `path_corner_crash`, `physics_prop`, `physics_prop_ragdoll`, `prop_physics_multiplayer`, `prop_physics_respawnable`, `scripted_scene`

## Nothing to do

`src/SourcePack.Base/Silent.cs` has the reasons. `func_lod`, `logic_navigation` and the `info_` ones need nothing at run time.

`func_occluder` (24), `trigger_autosave` (22), `shadow_control` (12), `logic_autosave` (10), `water_lod_control` (6), `point_clientcommand` (5), `func_lod` (4), `logic_navigation` (4), `player_weaponstrip` (1), `point_servercommand` (1), `commentary_auto`, `func_vehicleclip`, `game_end`, `game_gib_manager`, `game_player_equip`, `game_player_team`, `game_ragdoll_manager`, `game_score`, `game_weapon_manager`, `handle_dummy`, `handle_test`, `info_constraint_anchor`, `info_intermission`, `info_mass_center`, `info_null`, `info_player_deathmatch`, `player_loadsaved`, `point_commentary_node`, `point_devshot_camera`, `point_enable_motion_fixup`, `target_cdaudio`, `te_tester`, `team_manager`, `test_effect`, `test_proxytoggle`, `test_traceline`, `trigger_cdaudio`, `trigger_togglesave`

## Made by the game's code

`env_particlelight` (3), `_firesmoke`, `_plasma`, `beam`, `cycler_flex`, `entity_blocker`, `env_detail_controller`, `env_fire_trail`, `env_glow`, `env_movieexplosion`, `env_particle_trail`, `env_particlefire`, `env_particlesmokegrenade`, `env_rockettrail`, `env_smoketrail`, `env_sporeexplosion`, `env_sporetrail`, `event_queue_saveload_proxy`, `filter_base`, `funcbaseflex`, `gib`, `grenade`, `instanced_scripted_scene`, `logic_proximity`, `phys_bone_follower`, `physics_entity_solver`, `physics_npc_solver`, `player`, `player_manager`, `prop_dynamic_ornament`, `prop_ragdoll_attached`, `raggib`, `scene_manager`, `simple_physics_brush`, `simple_physics_prop`, `soundent`, `spark_shower`, `spotlight_end`, `trigger`, `trigger_serverragdoll`, `viewmodel`, `waterbullet`, `window_pane`, `world_items`
