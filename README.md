# Tactical Combat for Endless Space 2

Hello lovely Endless Space Community!

Endless Space is a game near and dear to my heart, I was an early Admiral Supporter of the first Endless Space. 
The art direction, the gameplay concepts, everything about the game and universe are truely One-of-a-Kind.

Not everything about the games is how I would like it best though. 
The first thing that has always irked me has been the purely cinematic battles, that didnt allow me any real influence over how something played out. They are breathtakingly beautiful but left me frustrated more often than not. I just could not care for fights and fleets. 

I present the TACTICAL COMBAT OVERHAUL MOD - because I believe in descriptive titles. 

What it adds: 
1. Fully controllable 3D Tactical Space Battles
2. Ship Rework
3. New Space Combat Mechanics

Some of the New Stuff:

Escorts and Packs: These groupings of ships make control of them in battle more convenient but it also offers additional options for fleet design. Ships can now equip modules that allow them to buff themselves or their group mates in certain aspects while grouped. Only a single Pack Module can be active at a time, and only a single Escort Module Effect can be active at a time.

Escort Hull: there's a new Hull Type for all major factions. It gets a bonus to the effectiveness of Escort and Pack modules it carries but it has no offensive power itself. 

Honorifics: Every ship can earn Honorifics for completing various feats during your campaign. Those Honorifics give a cool title for your ship to bear and a small bonus to some stat. 

Officers: there's 20 different types of Officers that have a variety of unlock conditions (like "survive a battle"). Once a ship has earned an Officer that officer has a chance to rank up in following battles, up to Rank 3 for each Officer. 

The Battles

 All Space Battles can be fought manually now. The Autoresolve is untouched. 
 
 The mod turns the "Watch" slider at the bottom of the Battle Setup Screen to say "Manual". Checking it will let you fight the battle yourself. 
 
 The Advanced Battle Setup Screen lets you assign ships to Flotillas in advance of a battle as per usual. The Flotillas represent different Deployment Zones that are tied to the Battle Tactic you choose. Different Battle Tactics have different Deployment Zones.

 The enemies Tactics (and Deployment) are unknown in advance, only their fleet composition is known. 

All Deployment Zones are labeled with: 
1. Which Flotilla will take it over, and 
2. The distance of the leading edge of the deployment zone to the average possible deployment zone for the enemy. 

When you are happy with how your ships are assigned you can start the fight!

All manual battles follow the same structure: 
- Deployment Phase
- Warp In Phase
- 10 "Planning and Replay" Phases

A battle ends after 10 turns or when there's no enemy left .

Controls during battle follow the already known movement scheme for the camera in free 3D view. Units can be selected individually or as groups with left click. Units can be assigned control groups (ctrl + number).  Left click empty space to clear your selection. 

Every Battle starts with the Deployment Phase. 

During manual battles the Tactical Screen will offer additional information, not available in the regular view. You can access it via "Scan" in the top right corner.  

At this stage the enemy deployment is visible only by tonnage - you can see where small, medium, large, or Behemoth hulls will deploy but no ship specs yet. 
During Deployment you can freely move and orient your ships within their designated Zones. 
Depending on a ship's Hull size it has to stay more or less far away from other ships, that envelope you can see as circles (spheres) around your ships. 

Envelope distance

| Size   | Distance |
| ------ | -------- |
| Small  | 50  |
| Medium | 70  |
| Large  | 90  |
| Huge   | 110 |


When you are happy with how your ships are deployed you can commence the battle in the bottom right corner via Warp in.

The game will then start the warping in animations and you can get a first look at enemy deployment. 

With all ships warped in the battle's first of 10 Planning Phases begins. 

During planning Phases (and in Tactical View) you have access to the following: 
1. Friendly and enemy Unit Cards: They can be hidden separately, clicking a units card once will open their detailed information and double click will take you right to that ship in the 3D view. 
2. The Sector Defences of every ship with any equipped 
3. Detailed unit information for selected friendly and enemy ships, including detail for a ships equipped weaponry
4. More detailed tooltips
5. A ships Escort or Pack status
6. A ships movement controls (if it is a friendly ship)
7. Movement and attack orders (if it is a friendly ship)
8. Squadrons on a ship

**Unit Cards**

Every Unit Card will show a ship's Name, their Honorific (if they have one), and their Core Health and Shields.

Medium and Large Hulls appear under one another, Small Hulls get half the space. 

If a Small Hull is to the left of a Medium or Large Hull then it is attached to that ship as an Escort.
If multiple Small Hulls are in a Pack together then you will see a faint cyan outline around all members of a Pack. 

**Sector Defences**

Damaging taken is directional. Sector Defences are a new type of Ship Slot that allows fitting of defensive modules that block damage from a specific direction only. There's 6 possible sectors for every ship, depending on which slots are fitted with modules the current health of these defences will be displayed.

**Detailed Tooltips**

Mousing over any ship will show the actual modules equipped in a smaller attached box and sorted by category. This applies to ship tooltips everywhere. 

**Detailed Unit and Weapon Information**

The detailed ship information includes a ships Name, Honorific, and Hull details like its total Health and Shields and its movement characteristics.
The Weapons box below lists every weapons module the ship has equipped. 
Here you can select up to three priority targets for every weapon individually. Every weapons can be told individually to hold fire for a turn. Every guns firing arc can be filled individually to make it easier to see if something is in range or not. 
A weapons characteristics like its firing arc and range are determined by their position on the hull and the nature of the slot they occupy. 

Range:

| Band   | Range     |
| ------ | --------- |
| Short  | 0 - 300   |
| Medium | 300 - 600 |
| Long   | 600 - 900 |

Front and Core Modules: +50% Range

Depending on the Strategic the Slot cost (up to 1.4x for T3 Strategics)

Angle

| Slot  | Arc  |
| ----- | ---- |
| Front | 70°  |
| Core  | 70°  |
| Side  | 100° |
| Rear  | 90°  |

Firing solutions are drawn in real 3D space, getting them in front of your guns and keeping them there will be part of the challenge. 

Flak now draws a 100 sphere around the ship carrying it and will attack any missile or pod it can inside that sphere while protecting the carrying ship itself first. 

**Escorts and Packs**

Small ships can attach to larger ships as their escorts during battle. With a small ship selected shift + left click a ship you want it to escort. A ship must be within 50 of the envelope of the ship it wants to escort to begin. A Medium Hull can have up to 2 Escorts, and large and huge Hull up to 4. Escorting ships are protected by their escort's Sector Defences.
Small ships can join together in packs up up to 5 small ships. 
While Escorting or being in a Pack a ship gets assigned a position relative to the ship being escorted or the Pack Leader. That position can be adjusted via the Box attached to the right of the escorting ship's Detail View. 


**Ship Movement**

While having a friendly ship selected in the center of the screen a box will appear. In that box you can set the movement command for the ship to follow during the next replay phase. You can adjust Pitch, Tilt, Turn, and Speed Ahead. Going slower gives a bonus to the maximum angular change per turn a ship can do (Slow Ahead +15°, Half Ahead +5°). A ships natural speed and angles depend on the hull size. 

| Size   | Angle | Distance |
| ------ | ----- | -------- |
| Small  | 30°   | 100      |
| Medium | 20°   | 80       |
| Large  | 10°   | 60       |
| Huge   | 0°    | 40       |

Escorts and Packs always move as a unit and get the movement order from their Lead.

**Squadrons**

If a ship has Squadrons equipped they can be ordered individually. 
Functionality depends on Squadron Type: 
- Fighters can protect Bombers (add their health to the bombers) and friendly ships as Flak, they can attack enemy Squadrons in open space.
- Bombers can attack enemy Hulls.
- Repair Bots can repair friendly ships or attack enemy ships with some effect. 

There's a new button at the bottom of the after battle report that lets you replay the battle you just fought and watch it from start to finish. Those replays are currently only saved so long that window stays open, closing the report will clear the data. This is not a rematch!
Should your ships have earned any Officers from the fight they will show here too. 

**Ship Designer and Ship Log**

When Designing a new Ship Type: 

The number of slots has been doubled, to compensate the effectiveness of every slot has been halved. 
Every ship now has a maximum capacity of slots it can have effectively equipped. That capacity increases with ship level (at level 5), via an Officer, and via Honorifics. The capacity is noted under the design's Structural Information. 
Sector Defences are directional and recharge after every battle. They can also be repaired and recharged during battle. 
In the bottom left you can see the offensive and support modules fitted to your ships design and their effective ranges and angles. 

Ship Log:

In the Military Status Screen, selecting a built ship from a fleet now turns the "Auto Upgrade" button to the right to the new "Ship Log". 

In the Ship Log you can give a ship their own unique name, you can select their Honorifics and check on their unlock progress. You can also change a ship's role by double clicking the field in the Structural Information Box. 
A ship's motto will show during battle if a ship gets a kill. 
In the bottom right you can see your selected ship's serving Officers and the bonuses they give your ships. 

### Empire and AI
- Fleet command points doubled. Battles give 3 × the experience for a win.
- More varied pirate fleets. AI designs follow the new slot rules, and AI empires build escorts.


**Status: public beta.** 
Bug reports and balance feedback are very welcome!

- A BepInEx mod: it can't be installed from the Steam Workshop.
- No game files are changed. The mod rewrites the game's data as it loads (into `BepInEx/TacticalCombat`).

## Install

You need Endless Space 2, updated to its latest version.

1. Download a zip from the [Releases](../../releases) page:
   - **`TacticalCombat-<version>-full.zip`**: the mod with BepInEx 5 included. Pick this one if you have never
     installed BepInEx for Endless Space 2.
   - **`TacticalCombat-<version>-plugin.zip`**: the mod only, if BepInEx 5 (x64) is already installed.
2. Find the game folder: in Steam, right-click Endless Space 2 → **Manage** → **Browse local files**.
3. Unzip into that folder, so that `winhttp.dll` and the `BepInEx` folder sit next to `EndlessSpace2.exe`.
4. Start the game as usual.

To check that the mod loaded, open `BepInEx/LogOutput.log` in the game folder and look for `Tactical Combat`.
The first launch creates the settings file `BepInEx/config/tacticalcombat.es2.cfg`.

### Linux / Steam Deck (Proton)

Install as above, then set this Steam launch option for Endless Space 2 (Properties → General → Launch Options):

```
WINEDLLOVERRIDES="winhttp=n,b" %command%
```

### Playing a battle

When a battle starts, set the battle setup's **Manual** toggle to command it yourself. Without it, the battle is
resolved at once as usual.

## Saves

Start a new campaign with the mod. A campaign saved with the mod uses its modules and ship data and needs the mod to
load correctly. Loading older vanilla saves with the mod worked in my tests.

## Update

Unzip the new plugin zip over the old one. Your settings in `BepInEx/config` are kept.

## Uninstall

- **Mod only:** delete `BepInEx/plugins/TacticalCombat` and `BepInEx/TacticalCombat` (the rewritten game data).
- **BepInEx too:** also delete `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `changelog.txt` and the
  `BepInEx` folder.
- Or verify the game files in Steam (Properties → Installed Files → Verify integrity). This doesn't remove BepInEx,
  so delete `winhttp.dll` as well.

## Reporting problems

Open an [issue](../../issues/new/choose) and attach `BepInEx/LogOutput.log` from the game folder. Do it right after
the problem happens: each launch overwrites the file. The mod logs every battle turn, so the log usually shows what
went wrong.

## Building from source

Requires the .NET SDK (5 or newer) and the game installed with BepInEx 5.

1. Clone this repo into `<game folder>\_Modding`, so that `TacticalCombat\TacticalCombat.csproj` is two folders below
   the game folder. It compiles against the game's own DLLs, which are not in this repo.
2. `cd TacticalCombat` and run `dotnet build -c Release`. The plugin is copied straight into `BepInEx/plugins`.

With the repo somewhere else, pass the game folder:
`dotnet build -c Release -p:GameDir="D:\SteamLibrary\steamapps\common\Endless Space 2\\"`.

`release.ps1` builds the release zips into `release/`.

## Licence

The mod's code is MIT licensed (see [LICENSE](LICENSE)). Endless Space 2 belongs to Amplitude Studios / SEGA; this
repo contains no game code or assets. [BepInEx](https://github.com/BepInEx/BepInEx) is MIT licensed.
