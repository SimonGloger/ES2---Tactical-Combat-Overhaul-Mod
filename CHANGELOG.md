# Tactical Combat 1.0.0: what it changes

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

- **Deployment:** before turn 1 you place your ships inside your deployment zones.
  - Each tactic card has its own zones (front, flanks, rear, reinforcements).
  - Drag a box to select several ships; right-click places them in the formation they were picked up in; hold and drag to turn it.
- **Battle replay:** the end-of-battle report has a **Replay** button that plays the whole battle again (free and tactical camera, unit cards, mottos).
- **Battle end:** the battle ends as soon as one side has no ships left.

### Movement in 3D
- Ships fly true 3D courses, set in the **heading box** above the clock: turn, pitch, tilt and speed.
- **Move range per turn:** a base by size (small 100, medium 80, large 60, huge 40), plus 3 × the ship's speed, so engines matter.
- **Turn, pitch and tilt limit per turn:** small 30°, medium 20°, large 10°, huge 0°. Plus bonuses from slower speeds (Slow Ahead +15°, Half Ahead +5°), modules, escorts and officers.
- **Spacing:** ships keep a minimum distance from one another, a sphere of 50 / 70 / 90 / 110 by size.
- Orders are drafts until you confirm the heading.

### Weapons and targeting
| | Vanilla | With the mod |
|---|---|---|
| Targeting | Lanes between flotillas, no real distance check | Real 3D distance, firing arcs and line of sight |
| Range bands | Short 0–200, Medium 200–400, Long 400–1200 | Short 0–300, Medium 300–600, Long 600–900 |
| Firing arcs | Mostly ignored | Side to side by slot (core and prow 70°, stern 90°, sides 100°, heavy 270°). Up and down ±30° (±35° in strategic slots) |
| Long-range slots | – | Core, prow and heavy slots reach 50 % further |
| Target choice | Automatic | Up to 3 priority targets per weapon, or per selected group; hold fire for one turn |
| Where hits land | Side by angle | The hull face that is hit: front, back, sides, **top** or **bottom** |

- **Sector defences:** every hull has six defence sectors: front, right, back, left, top and bottom.
  - Each sector has its own slots for plating and shields. They soak hits from that direction before the ship's own shields.
  - Rings and numbers show them in the tactical view.
- **Flak:** flak is its own module and goes in support slots. Kinetic weapons no longer double as flak.
  - It fires all around the ship to 100.
  - It shoots first at missiles and boarding pods aimed at its own ship, then at anything else flying through its sphere, so ships protect one another.
  - Its damage is halved.
- **Blast Effect Battery:** it is fired at a ship instead of a whole flotilla. On impact it damages every ship within 100 of that ship, your own included, and it fires every other battle turn.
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

- **Attack run:** a bomber that reaches its target is "under the guns" for 2 battle turns. The target's own flak can't hit it, but other ships' flak still can. Afterwards the bombers fly home.
- **Dogfights:** click an enemy squadron with your fighters or repair bots selected to attack it.
  - They fly to it, circle it and shoot every 2 seconds from within 40.
  - Enemy fighters shoot back; bombers and repair bots don't.
- **Guarding fighters and repair bots:**
  - They hold a spot 10–25° above or below the guarded ship and intercept enemy squadrons nearby.
  - Guarding fighters also shoot down incoming missiles.
  - Guard limit per ship: small 2, medium 4, large 6, huge 8.
- **Display:**
  - Every squadron is drawn with 6 craft per unit.
  - The tactical view shows an icon for every launched squadron.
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
  - Heading box.
  - Order confirmations.
- **Unit cards:**
  - One card per ship, own ships on the right and enemies on the left.
  - Each card shows shield and hull bars, the honorific and the escorts.
  - Double-click a card to fly the camera to that ship.
- **Tactical view:**
  - Planned end positions show as ghost icons.
  - Firing zones and sector rings are drawn.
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
  - **AI empires** build Escort-class ships and fit escort modules.
- **Enemy AI in battle:**
  - It plans its own 3D courses at its best weapon band.
  - It goes for top and bottom hits.
  - It pairs its escorts within each flotilla.
  - It uses stealth: it never targets your hidden ships, and its hidden ships open fire once in range.

## 5. Vanilla fixes included
- A curiosity reward that pointed at a removed battle card could freeze the turn. Such cards are now skipped.
- Large hulls ran out of squadron formation places, which caused an error every frame. Formations now have extra places.
- AI empires no longer re-save an unchanged design every turn.
- Mod-side causes of multi-GB diagnostics files (AI role warnings, squadron formation errors) are gone.

## 6. Removed or replaced
- **Penumbra cloaks and detection in battle:** replaced by Stealth. They still work on the galaxy map.
- **Kinetic weapons as flak:** replaced by the Flak module.
- **Combat Turn Angle:** replaced by Support Thrusters (existing designs keep it).
- **Squadron Range Boosters:** removed. Use Squadron Relay Array or the squadron-range escort modules.
