# Tactical Combat for Endless Space 2

Endless Space 2's space battles normally play out on their own: you pick a tactic card and watch. This mod turns
every battle you fight **Manual** into a turn-based, fully 3D tactical battle that you command ship by ship. It also
reworks ship design around it and gives your ships names, honorifics and officers that carry from battle to battle.

> _GIF of a planning turn goes here._

## What the mod changes

The full list, with every number, is in [CHANGELOG.md](CHANGELOG.md). In short:

### Battles
- **10 battle turns instead of 3 phases.** The battle stops before each turn for planning, then plays that turn out
  in 15 seconds. It ends as soon as one side has no ships left.
- **Deployment:** before turn 1 you place your ships inside your zones. Each tactic card has its own zones.
- **3D movement:** set each ship's course with turn, pitch, tilt and speed. Engines decide how far it gets, hull size
  how tightly it turns, and slower speeds turn tighter.
- **Real targeting:** weapons check true 3D distance, firing arcs and line of sight. Choose up to 3 priority targets
  per weapon, or hold fire for a turn.
- **Hits land on a face:** front, back, sides, top or bottom. Every hull has six defence sectors with their own plating
  and shields, so flanking and attacking from above or below pay off.
- **Squadrons take orders:** fighters guard ships, escort bombers and attack enemy squadrons. Bombers make attack
  runs. Repair bots fix friendly ships. Flak is its own module, and it covers the ships around it too.
- **Stealth:** cloaked ships start hidden. Enemy ships reveal them within a detection range that Anti-Cloak modules
  extend. A cloaked ship's first shot is an Ambush Strike, with critical hits that turn.
- **Escorts and packs:** attach small ships to a larger capital ship or group them into packs. Escort modules boost
  the ship they guard.
- **An enemy AI that plays by the same rules:** it plans its own 3D courses, seeks its best range, goes for top and
  bottom hits, pairs its escorts and uses stealth.
- **Battle replay** from the end-of-battle report.

### Ship design
- **Every slot is doubled:** each gets a twin at half strength and half cost, plus 12 sector defence slots per hull.
  A ship can fill only part of its slots (its capacity), so every design is a choice.
- **Firing arcs by slot**, and weapons in core, prow and heavy slots reach 50 % further.
- **New modules:** Flak, EMP Missiles, Repair Bots, Stealth Cloak and Anti-Cloak, firing-range, movement and turn
  boosters, Overcharge Capacitors, Forward Fire Control, Squadron Relay Array, and escort and pack-lead modules.
- **An Escort-class hull** for every major faction.

### Ships and crews
- **Ship Log:** every ship gets its own name, motto, deeds and page, and its own refit.
- **Honorifics:** about 90 titles, earned through deeds in battle. The active one gives a bonus.
- **Officers** join after battles, get promoted and give bonuses. Ships level up from Recruit to Mythic.

### Empire and AI
- Fleet command points doubled. Battles give 3 × the experience for a win.
- More varied pirate fleets. AI designs follow the new slot rules, and AI empires build escorts.
- A few vanilla bugs fixed, such as a turn freeze from a removed battle card.

**Status: public beta.** Everything works in the author's own campaigns, but one person can only test so much.
Bug reports and balance feedback are very welcome: see [Reporting problems](#reporting-problems).

- Single player only.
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
load correctly. Loading older vanilla saves with the mod is untested.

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
