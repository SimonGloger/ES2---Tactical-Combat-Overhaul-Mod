# Tactical Combat 1.5.0: what it changes

Endless Space 2's battles normally play out by themselves. This mod turns space battles you choose to fight
**Manual** into turn-based, fully 3D tactical battles that you command ship by ship. It also reworks ship design, adds
new modules, and gives your ships names, honorifics and officers that carry from battle to battle.

- **Requires:** BepInEx 5 (bundled). No game files are changed: the mod rewrites the game's data in memory as it loads.
- **Single player only.**
- **Saves:** a save that uses the mod's modules or ship data needs the mod to load correctly.

---

## 1. Battles

### Turn-based tactical battles
| | Vanilla | With the mod |
|---|---|---|
| Battle control | Pick a tactic card, then watch | Plan every turn yourself: courses, targets, squadrons, escorts |
| Battle length | 3 phases | 10 battle turns of 15 seconds |
| Flow | Plays through on its own | The battle stops before each turn for a **planning phase**, then plays that turn |
| "Watch" toggle in battle setup | Watch | Renamed **Manual** (you command the battle) |
| Skip phase button | Present | Hidden (end the turn with the bottom-right button) |

- **Deployment:** before turn 1 you place your ships inside your deployment zones. Each flotilla zone is 375 wide and 325 deep (was 250 × 200), so fleets of up to ~70 command points fit without stacking. The extra depth extends back, away from the centre line; front edges stay where they were (`[Deployment] ZoneWidth` / `ZoneDepth`). The zones of every card were also spread apart so the gap between your own zones is at least 75 more than before: 250 in the standard layout and most cards, 150 for the tight ones (side zones 75 further out; Team Spirit's column 75 longer front and back). Your `TacticalCombat.DeploymentZones.txt` was updated the same way. Under Inertia movement an arrow beside each of your zones points along the flotilla's starting course (a dot if it starts still), with its starting speed in R next to it. The Advanced battle screen's map shows the same for the selected card.
  - Each tactic card has its own zones (front, flanks, rear, reinforcements).
  - Drag a box to select several ships; right-click places them in the formation they were picked up in; hold and drag to turn it.
- **Stability:** a crash in the game's sound engine during long squadron battles: the extra craft drawn for every squadron were copies that kept the model's sound components alive (one more sound object per copy, and the mod could not remove them). The copies are now made without waking their scripts and carry no sound at all.
- **Stability:** a game battle effect that fails partway through a turn no longer freezes the battle on "waiting". The failing reaction is skipped and logged (`BATTLE EVENT GUARD` in the BepInEx log), and the turn plays on.
- **Camera:** the free camera can move 2.5 times as far out as before (the game's box was about ±1000 across and 100 below to 300 above the battle plane). Ships could already fly past it, the camera couldn't follow (`[Camera] ArenaBoundsScale`).
- **Retreat:** the game's old camera box (about ±1000 side to side and front to back) is now the **retreat line**. It shows as a striped yellow border wherever the camera or one of your ships comes within 400 of it (`[Retreat] LineShowDistance`).
  - A ship that starts a planning turn beyond the line gets a **Retreat** button above the heading box. It flies that turn as planned and warps out at its end, taking its escorts with it. The warp-out is the warp-in reversed: the FTL portal opens ahead of the ship, and the ship accelerates into it and vanishes.
  - A retreated ship can't be shot and no longer acts. It survives the battle: battle XP, honorifics, deeds and officers count it as a survivor, and it stays in its fleet. Its unit card reads **Retreated** instead of Lost.
  - When your last ship that can still fight has left, the battle ends.
  - Blocked where the game blocks a retreat: an enemy that prevents retreat, a fleet that can't move, an attached mothership that can't detach. A carrier must recall its squadrons first.
  - Enemies don't retreat. `[Retreat] Enabled` turns it off.
- **Battle replay:** the end-of-battle report has a **Replay** button that plays the whole battle again (free and tactical camera, unit cards, mottos).
- **Battle end:** the battle ends as soon as one side has no ships left.

### Movement in 3D
- **Two movement models** (`[Movement] MovementModel`): **Inertia**, the default since 1.5.0, and **Classic**, the movement of 1.0.0.
  - **Inertia:** ships keep their velocity from turn to turn and drift on without an order. Thrust acts along the prow and changes the velocity, up to 2 R (R = the move range below); a ship turning under thrust flies a curve. The Thrust bar runs from Retro (down to -0.3 R) through Slow, Half and Full, each with its turn bonus (Retro adds +10° to Slow's +15° while the ship is moving).
  - A drift ghost shows where the ship goes without thrust, and the reach envelope is centred on it. The selected ship's drift line runs one turn further, and in the tactical view every own ship shows a faint ghost one turn beyond its order.
  - The arena is 1.5 times larger: weapon ranges, the flak radius, missile speed, squadron range and speed and deployment distances (`[Movement] InertiaArenaScale`). Battles have 16 turns (`InertiaBattlePhases`).
  - Every tactic card gives each flotilla zone a starting speed and course (all 48 cards; a zone line in `TacticalCombat.DeploymentZones.txt` can override it).
  - The enemy AI plans thrust and Retro, looks one turn ahead so it brakes in time, and uses lateral thrust.
  - An EMP-disabled ship, and a ship that fired its Annihilator Beam, drift on for that turn.
  - **Classic:** ships have no momentum; each turn's course starts from rest.
- Ships fly true 3D courses, set in the **heading box** above the clock: turn, pitch, tilt and speed.
- **Move range per turn:** a base by size (small 100, medium 80, large 60, huge 40), plus 3 × the ship's speed, so engines matter.
- **Turn, pitch and tilt limit per turn:** small 30°, medium 20°, large 10°, huge 0°. Plus bonuses from slower speeds (Slow Ahead +15°, Half Ahead +5°), modules, escorts and officers.
- **Spacing:** ships keep a minimum distance from one another, a sphere of 50 / 70 / 90 / 110 by size.
- **Collisions (Inertia movement only):** ships whose paths bring them inside each other's envelope collide. They glance off rather than stop: only the push along the line between them is applied, softer on the front (0.35) and rear (0.6) than on the sides, a ship is never thrown backwards unless the other is at least twice as heavy, and a ship that destroys the other plows on with half the push. Headings are kept. Both take damage from their health and closing speed, more on the sides than the front. Shields don't help. Your own ships can't be ordered into each other, and drifting is always allowed. Ships merely brushing at the envelope edge (closing under 0.05 R) are eased apart without a collision. Collisions are settled during the turn they happen, and a collision kill counts for the ship that rammed. Enemies weigh the expected damage of a course, their escorts' and pack members' slots included, and see where escorts of ships that already moved will really be. The COLLISION damage label shows only in the tactical view.
- **Lateral thrust (Inertia movement only):** the Lateral Thrust slider above the Thrust bar pushes a ship up to 0.1 R to port or starboard. It shares the thrust budget with forward thrust: each point of lateral thrust takes 2 points off it (Retro is not reduced), so full lateral (0.1 R) leaves 0.8 R ahead (`[Movement] LateralCost`). The shaded ends of the Thrust bar show what is out of reach. Enemies use it too and weigh it at the same price.
- Orders are drafts until you confirm the heading.

### Weapons and targeting
| | Vanilla | With the mod |
|---|---|---|
| Targeting | Lanes between flotillas, no real distance check | Real 3D distance, firing arcs and line of sight |
| Range bands | Short 0–200, Medium 200–400, Long 400–1200 | Short 0–300, Medium 300–600, Long 600–900 |
| Firing arcs | Mostly ignored | Side to side by slot (core and prow 70°, stern 90°, sides 100°, heavy 270°). Up and down ±30° (±35° in strategic slots). In the weapons box, port and starboard zones are drawn in a pinker red than front and rear zones |
| Long-range slots | – | Core, prow and heavy slots reach 50 % further |
| Target choice | Automatic | Up to 3 priority targets per weapon, or per selected group; hold fire for one turn. Lines to the targets are 2 pixels wide |
| Where hits land | Side by angle | The hull face that is hit: front, back, sides, **top** or **bottom** |

- **Sector defences:** every hull has six defence sectors: front, right, back, left, top and bottom.
  - Each sector has its own slots for plating and shields. They soak hits from that direction before the ship's own shields.
  - Rings and numbers show them in the tactical view.
- **Flak:** flak is its own module and goes in support slots. Kinetic weapons no longer double as flak.
  - It fires all around the ship to 100.
  - It shoots first at missiles and boarding pods aimed at its own ship, then at anything else flying through its sphere, so ships protect one another.
  - Its damage is halved.
- **Blast Effect Battery:** it is fired at a ship instead of a whole flotilla. On impact it damages every ship within 100 of that ship, your own included, and it fires every other battle turn. In the turn it can't fire, the weapons box says "recharging: can fire again in 1 turn". It keeps fire at will. Fixed: a shot started late in a turn froze in the next turn and launched a whole turn late; the vanilla 40-second reload on top made it skip ordered turns (now only the every-other-turn rhythm counts); its launch and hit threw errors in the game's data (a damage bonus and the statistics read the target as a flotilla); and the missile thinning hid every second shot. Its own launch, projectile and explosion effects now show every time. The battle report's AOE damage statistic stays at 0 for it.
- **Annihilator Beam:** one shot, then 3 battle turns without, so it fires in turns 1, 5 and 9 at the earliest.
  Damage is unchanged. The ship that fired it can't move in the next battle turn: it holds its position and heading.
  This applies to enemy ships too.
- **Citadel battery:** it fires once in every battle turn at 0.3 × damage (600) instead of every third turn or so,
  about the vanilla total over a battle.
- **Missiles:** they fly calmer, flatter paths. Fewer are drawn, and each leaves a trail of two followers. This is visual only: damage and timing are unchanged.

### Squadrons
| | Vanilla | With the mod |
|---|---|---|
| Control | Fly on their own | Wait in the hangar until ordered out |
| Orders | – | Fighters: move, guard a ship, escort bombers, attack an enemy squadron, recall. Bombers: move, attack (up to 3 priorities), recall. Repair bots: repair a friendly ship, attack an enemy squadron, recall |
| Range per turn | – | Fighters 400, bombers 300 (more with range modules) |
| Against flak | Full damage | Half damage. Flak shoots them as they cross in, then **attack runs**: |
| Against shields | Shields soak squadron hits first | Squadron hits ignore shields and sector defences: the full damage goes to hull plating and the hull |

- **Attack run:** a bomber that reaches its target is "under the guns" for 2 battle turns. The target's own flak can't hit it, but other ships' flak still can. Afterwards the bombers fly home.
- **Dogfights:** click an enemy squadron with your fighters or repair bots selected to attack it.
  - They fly to it, circle it and shoot every 2 seconds from within 40.
  - Enemy fighters shoot back; bombers and repair bots don't.
- **Enemy squadrons** follow the same rules: they wait in their carrier's hangar and the enemy AI orders them out each turn. Fighters hunt your launched squadrons (bombers first), otherwise escort their own bombers or guard a ship. Bombers attack the nearest of your ships within two turns of flight. Repair bots repair the most damaged ship in reach (setting `[Squadrons] EnemySquadronsByMod`).
- A squadron hunting another one breaks off when its target docks.
- **Spacing:** launched squadrons keep 10 apart while the mod flies them (approach, move, recall, guard spots), so several squadrons from one carrier on one target no longer fly inside each other. They never collide (`[Squadrons] SquadronSpacing`).
- **Guarding fighters and repair bots:**
  - They hold a spot 10–25° above or below the guarded ship and intercept enemy squadrons nearby.
  - Guarding fighters also shoot down incoming missiles.
  - Guard limit per ship: small 2, medium 4, large 6, huge 8.
- **Display:**
  - Every squadron is drawn with 6 craft per unit, also when its model only loads at launch or fills in later. The extra craft now appear and disappear with the squadron (craft copied while it waited in the hangar stayed invisible: enemy repair bots showed one model).
  - Squadron attacks on ships are drawn as 3 volleys spread over the attack cycle, each from half the guns, instead of one short burst. Visual only (`[Squadrons] AttackVolleys`, 1 = vanilla).
  - Repair bots attacking a ship fire the bombers' missiles (same line and tier) instead of fighter guns.
  - The squadron box shows at most 6 rows and scrolls past that. The mouse wheel over any of the mod's boxes scrolls the box instead of zooming the camera.
  - The tactical view shows an icon for every launched squadron (repair bots without a backing box).
  - Ships under attack or being repaired show a badge.
- **Small hangars:** small hulls can fit one hangar. It takes a weapon slot and its twin.

### Stealth (battle only)
- **Stealth Cloak 1 / 2 / 3** (Hyperium / Antimatter / Quadrinix): the ship starts every battle hidden. It can't be seen, targeted or clicked by the enemy.
  - It needs 4 / 6 / 8 support slots on small / medium / large hulls: its own and the rest empty. Huge hulls can't be cloaked.
- **Anti-Cloak 1 / 2 / 3** (Titanium / Adamantian / Orichalcix): shows as faint green rings in the tactical view.
- **Detection:** at the start of each battle turn, enemy ships within range reveal hidden ships.

  | Cloak level ↓ / Anti-Cloak level → | none | 1 | 2 | 3 |
  |---|---|---|---|---|
  | 1 | 1000 | 1250 | 1500 | 1750 |
  | 2 | 750 | 1000 | 1250 | 1500 |
  | 3 | 500 | 750 | 1000 | 1250 |

- **Firing from stealth:** a hidden ship holds fire, flak included, until you order it to open fire. Its first shot reveals it, and every weapon scores critical hits that turn.
- **Escorts:** an escort group with a visible ship reveals its hidden members.
- **Squadrons:** launching squadrons does not reveal the carrier.
- **Revealed is final:** a revealed ship stays revealed.
- **Vanilla Penumbra cloaks and detection modules:** they still work on the galaxy map, but have no battle effect any more.

### Escorts and packs
- **Escorts:** Shift-click a small ship onto a medium or larger ship to make it an escort.
  - It flies in formation beside the capital. Its side, distance, angle and elevation can be adjusted.
  - Capacity: medium 2 escorts, large 4, huge 4.
- **Packs:** Shift-click small ships onto each other to form a pack of up to 5. Members follow the leader.
- **Escort modules** (small hulls, support slot plus its twin) boost the ship they escort, or the escort itself:
  - Effects: kinetic, energy, flotilla or squadron damage, accuracy, shield or hull recharge, movement, turn, range, squadron range.
  - **Pack Lead** versions work for the whole pack.
  - Different effect types stack.
- **Escort-class hull:** every major faction gets a small Escort-class hull, the "Support" role. It has +50 % escort module effect, and only this class can fit crew (invasion manpower) modules.

### Battle screen
- **Planning boxes:**
  - Ship stats panel.
  - Weapons box with arcs, reach and priorities.
  - Escort, pack and squadron boxes.
  - Heading box. A game tooltip that would cover it moves above it (or beside it) instead of hiding the box.
  - Order confirmations.
- **Unit cards:**
  - One card per ship, own ships on the right and enemies on the left.
  - Each card shows shield and hull bars, the honorific and the escorts.
  - Double-click a card to fly the camera to that ship.
  - Up to 12 rows fit on screen; with more ships the column scrolls instead of squeezing the cards. A scroll bar sits on the screen-edge side (right of your cards, left of the enemy's), the mouse wheel over the column scrolls it a row at a time, and the lowest row fades out while there are more below, the top row fades out upwards while there are more above (click a faded row to scroll that way). The bar's thumb can be dragged; the bar always spans the full column height. The faded rows are drawn only when the screen paints, not for every layout and input event, so the unit cards make less garbage. Selecting a ship (on its card or in the 3D view) scrolls its card into view. The columns stay clear of the buttons in the bottom corners.
- **Tactical view:**
  - Planned end positions show as ghost icons.
  - Firing zones and sector rings are drawn.
- **Battle Tactics screen** (Military Status, choosing your tactic cards): the available cards on the left, your set on the right, and in the centre the selected card's description, its zone numbers and a map of its deployment zones. Click a second card to see it as the enemy's, mirrored on the far side, with the gaps between the zones.
- **Hover:** hovering a ship's tooltip also lists its modules.
- **Mottos:** when a ship with a motto scores a kill, its motto is shown at the next planning phase and at the battle's end.
  - An Ambush Strike also shows the ambusher's motto as it decloaks (a random one if several strike at once).
  - A ship's motto then rests for 2 planning phases before it can show again.

---

## 2. Ship design

### Slots
| | Vanilla | With the mod |
|---|---|---|
| Slots | As designed | **Every slot doubled**: each slot gets a twin, both at half strength and half unlock cost |
| Defence sectors | – | 12 extra half-strength sector defence slots per hull: 2 each for front, right, back, left, top and bottom |
| Filling a ship | Every slot | **Capacity:** 70 % of all slots (80 % from level 5) |

- **Capacity:** +2 slots with a top-rank honorific, +1 / 2 / 3 with a Shipwright officer.
  - Modules over capacity are inactive. They are still built and still cost upkeep.
  - The designer shows a Capacity line and marks inactive modules with a red ring.
  - AI and minor empires are exempt.

### New modules
Tiers are shown by resource: Basic, Hyperium, Antimatter, Quadrinix. Most need a support or weapon slot plus its empty twin. The designer's Offensive Systems box shows a module as INACTIVE if its rule isn't met.

| Module | Effect |
|---|---|
| Firing Range | +5 / 10 / 15 / 20 % weapon range (weapon slot + twin) |
| Combat Movement Range | +5 / 10 / 15 / 20 % movement per battle turn |
| Support Thrusters (replaces Combat Turn Angle) | +2 / 4 / 6 / 8° turn, pitch and tilt per turn |
| Broadside Stabilizers | +5 / 10 / 15 / 20 % range of side-mounted weapons |
| Overcharge Capacitors (Antimatter, Quadrinix) | Drains shield for bonus laser and beam damage while shields are above 50 % |
| Forward Fire Control | +15 / 20 / 25 % damage of front-facing and core weapons |
| Squadron Relay Array (medium and larger) | +20 / 30 / 40 % range for the ship's own squadrons |
| Retrothrusters (Hyperium, Antimatter) | Inertia movement only: strongest Retro thrust -0.4 / -0.5 R instead of -0.3 R (no effect in Classic) |
| Lateral Thrusters (Hyperium, Antimatter) | Inertia movement only: strongest port / starboard thrust 0.2 / 0.3 R instead of 0.1 R (no effect in Classic) |
| Ram Prow (Titanium, Adamantian, Orichalcix) | Inertia collisions: front hits taken x0.2, front arc +5 / 10 / 15°, +10 / 20 / 30% collision damage dealt (weapon slot + twin, front-facing only) |
| Strengthened Superstructure (production, Titanium, Adamantian, Orichalcix) | Inertia collisions: -12.5 / 25 / 37.5 / 50% collision damage taken (defence slot + twin) |
| EMP Missiles (Antimatter, Quadrinix) | No damage. Disables the target's weapons and engines for 1 / 2 turns (front slots only) |
| Repair Bots | A squadron that repairs a friendly ship each turn, or attacks an enemy |
| Flak | See Weapons |
| Escort and Pack Lead modules | See Escorts |
| Stealth Cloak / Anti-Cloak | See Stealth |

- **Tech tree:** the new modules unlock with the Military eras, shown as one "Combat Modules" or "Escort Modules" entry per era and resource.

---

## 3. Ships and crews

- **Ship Log** (Military screen: select a built ship, the Auto Upgrade button becomes Ship Log): every ship gets its own page.
  - Its name, an honorific, a motto, a role text, its deeds, officers and level.
  - Its own per-ship refit of its design.
  - Ships from another empire (captured, stolen or boarded) can be refitted here too, though the game keeps them read-only everywhere else. The first Apply gives the ship a hidden design of its own. The other empire's design stays as it was, and nothing new appears in your design list or production.
- **Honorifics:** about 90, earned through deeds: kills by range, weapon, ship size or against pirates; damage to an enemy's front, back, top or bottom; flak, repairs, escorting, packs, ambushes from cloak, boarding captures, distance flown, being the first ship of a hull type, and more.
  - One honorific is active at a time and gives a bonus (damage, accuracy or hull).
- **Officers:** 19 kinds, from Kinetics and Flak officers to Helmsman, Shipwright, Lieutenant and Admiral.
  - They join after battles by chance and can be promoted.
  - Each gives a bonus: damage, accuracy, crits, repairs, movement, salvage, capacity and more.
  - Captains, Lieutenants and Admirals boost other officers.
- **Ship levels:** named from Recruit to Mythic. Auto-resolved battles count too.
- **Battle experience:** 3 × vanilla for a win; a draw (both sides still standing) gives half of that.

## 4. Empire and AI
- **Command points:** fleet command points are doubled (every source, including the tooltips).
- **Computer-controlled ships:**
  - **Their designs** follow the new rules: sector defences by role, and escort variants of small ships.
  - **Pirate fleets** are far more varied: Raiders, Brutes, Snipers, Pickets and Carriers, mixed fleet types, varying strength.
    - Medium pirate ships are rarer in the mod's fleet types: one per fleet, and one more for every 6 small ships.
    - Pirate small ships have Pack Lead variants (Kinetic, Energy, Accuracy). Where a fleet holds 3 or more small ships with the same main weapon, half the time one of them is a Pack Lead.
  - **AI empires** build Escort-class ships and fit escort modules.
  - **AI fleet composition:** AI empires no longer plan fleets around their biggest hull. Each large ship comes with 4 escorts and each medium ship with 2, plus as many free small ships; two medium capitals for every large one, and the rest are small attackers. A capital that does not fit with its escorts is left out (setting `[AI] FleetComposition`).
  - **AI Pack Lead ships:** AI empires get a Pack Lead design on their Protector hull, fitted with a Pack Lead module that matches their small attackers' weapons. In their fleets, one in four free small attackers becomes a Pack Lead ship; their small support slots otherwise build Escort-class ships.
  - **AI ship variants:** AI empires design several variants of each ship kind instead of one. Small attackers: Brawler, Laser Boat, Beam Boat, Missile Boat. Small Carrier (one squadron, flak). Pack leaders: one per weapon, and a Carrier Pack Leader. Medium hunters: Brawler, Laser, Beam and Missile Ships. Medium coordinators: Light Carrier and Light Fleet Support. Large hulls: Carrier, Fleet Support, and Brawler, Laser, Beam and Missile Battleships. Their own upgrades keep each variant true to its weapon, flak, squadrons and support modules. A variant appears once the empire has its weapon tech; enemy design lists show readable names (setting `[AI] FleetVariants`).
  - **AI variants by the enemy:** each AI ship is drawn among the ready variants, weighted by what its main enemy fielded in battles against it (shields or armour, speed, missiles, squadrons, flak, fleet size) and by how each variant fared against that enemy. Every variant keeps a floor share, so fleets are never one-trick. The AI learns from every battle, its own included; after loading a save it starts again from even weights.
  - **AI escorts and pack leaders** fit a squadron now and then (about one design period in three) instead of whenever the empire has squadron tech.
  - **AI fleets keep their variants together:** small attackers are built in trios of one weapon, each with its matching Pack Leader; some packs are carrier packs (a Carrier Pack Leader and Small Carriers), more often against fast, missile or squadron-heavy enemies; and a fleet with two ships of one variant gets a different variant next.
  - **Older saves:** AI designs made with an older slot layout of their hull (for example before the top and bottom sector defence slots) are upgraded to the current layout. Before, the AI never upgraded them and filled the game's diagnostics log with warnings.
- **Enemy AI in battle:**
  - It plans its own 3D courses at its best weapon band.
  - It goes for top and bottom hits.
  - It pairs its escorts within each flotilla.
  - It forms packs: a small ship with a Pack Lead module leads up to 4 small ships of the same range band, from its own flotilla first, then close by. Pack Lead ships are no longer paired as capital escorts.
  - Its packs deploy together: each member starts next to its Pack Lead ship.
  - It uses stealth: it never targets your hidden ships, and its hidden ships open fire once in range.

## 5. Vanilla fixes included
- A curiosity reward that pointed at a removed battle card could freeze the turn. Such cards are now skipped.
- Large hulls ran out of squadron formation places, which caused an error every frame. Formations now have extra places.
- AI empires no longer re-save an unchanged design every turn.
- Mod-side causes of multi-GB diagnostics files (AI role warnings, squadron formation errors) are gone.
- The game's AI no longer writes an info line with a stack trace to the diagnostics file for every diplomatic contract it considers (about 30 MB an hour, 85% of the file). Its warnings and errors are still written (`[Debug] AiInfoLog` = true brings the info lines back).
- Ending the turn while the AI was still busy could hang the end of turn forever (the game skipped its wait for the AI after an AI sync). The game now goes back to waiting for the AI.
- **Battle freezes from garbage collection:** the game's collector stops everything and scans the whole heap (over 2 GB late in a campaign, about 2 s), and during battle playback it ran every ~20 s. During a battle it is now paused; it runs once when you confirm a turn (while the game waits for the server anyway), when the battle ends, and if the heap grows more than 1.5 GB since the last run (`[Performance] PauseGcInBattle`, `GcBudgetMB`). The mod also makes less garbage itself: ship size and section tag checks no longer build a new tag object on every call.
- **Galaxy map freezes from garbage collection:** the same pause now holds while it is your turn on the galaxy map, where the collector ran every several minutes (more often in the ship designer), freezing the game for about 2 s each time. It runs once when you end the turn (the game is processing the turn then anyway), and if the heap grows more than 1 GB during your turn (`[Performance] PauseGcOnGalaxyMap`, `GalaxyGcBudgetMB`). During turn processing the collector works as normal.

## 6. Removed or replaced
- **Penumbra cloaks and detection in battle:** replaced by Stealth. They still work on the galaxy map.
- **Kinetic weapons as flak:** replaced by the Flak module.
- **Combat Turn Angle:** replaced by Support Thrusters (existing designs keep it).
- **Squadron Range Boosters:** removed. Use Squadron Relay Array or the squadron-range escort modules.
