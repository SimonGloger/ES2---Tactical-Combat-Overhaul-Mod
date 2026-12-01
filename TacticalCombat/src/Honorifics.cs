using System.Collections.Generic;

namespace TacticalCombat
{
    /// <summary>
    /// Honorific titles a ship can earn by fulfilling deeds (see _Modding/ShipLog.md). One at a time per ship.
    /// Stage 1: the list only (deed tracking and bonuses come later, so every honorific is still locked).
    /// </summary>
    internal static class Honorifics
    {
        internal class Def
        {
            public string Id, Name, Deed, Bonus, Note;
            public float Target; // deed amount needed
            public Deeds.Key Key;
            public int Stage;    // 1-3 within its line (3: top rank)
        }

        internal static readonly List<Def> All = new List<Def>();

        private static Deeds.Key key, lastKey = (Deeds.Key)(-1);
        private static int stage;
        private static bool keepStage;
        private static int forceStage;

        private static void Add(string name, string deed, float target, string bonus, string note = null)
        {
            if (key != lastKey && !keepStage) stage = 0;
            keepStage = false;
            lastKey = key;
            stage++;
            if (forceStage > 0) { stage = forceStage; forceStage = 0; }
            All.Add(new Def { Id = name.Replace(" ", "").Replace("'", ""), Name = name, Deed = deed, Target = target, Bonus = bonus, Note = note, Key = key, Stage = stage });
        }

        static Honorifics()
        {
            key = Deeds.Key.KillShort;
            Add("Brawler", "Killed 5 enemies at Short range", 5, "+5% damage at Short range");
            Add("Knife Fighter", "Killed 10 enemies at Short range", 10, "+10% damage at Short range");
            Add("Point Blank", "Killed 20 enemies at Short range", 20, "+15% damage at Short range, +5% hull");
            key = Deeds.Key.KillMedium;
            Add("Line Holder", "Killed 5 enemies at Medium range", 5, "+5% accuracy at Medium range");
            Add("Steady Gun", "Killed 10 enemies at Medium range", 10, "+10% accuracy at Medium range");
            Add("Broadside", "Killed 20 enemies at Medium range", 20, "+15% accuracy at Medium range, +5% damage");
            key = Deeds.Key.KillLong;
            Add("Spotter", "Killed 5 enemies at Long range", 5, "+5% accuracy at Long range");
            Add("Sharpshooter", "Killed 10 enemies at Long range", 10, "+10% accuracy at Long range");
            Add("Far Reach", "Killed 20 enemies at Long range", 20, "+15% accuracy at Long range, +5% damage at Long range");
            key = Deeds.Key.Survived;
            Add("Unbroken", "Survived a battle with less than 20% HP", 1, "+10% hull");
            key = Deeds.Key.KillBeam;
            Add("Lancer", "Killed 5 enemies with beam weapons", 5, "+5% beam damage");
            Add("Searing Lance", "Killed 10 enemies with beam weapons", 10, "+10% beam damage");
            Add("Sunspear", "Killed 20 enemies with beam weapons", 20, "+15% beam damage");
            key = Deeds.Key.KillLaser;
            Add("Burner", "Killed 5 enemies with laser weapons", 5, "+5% laser damage");
            Add("Bright Blade", "Killed 10 enemies with laser weapons", 10, "+10% laser damage");
            Add("Lightbringer", "Killed 20 enemies with laser weapons", 20, "+15% laser damage");
            key = Deeds.Key.KillKinetic;
            Add("Hammer", "Killed 5 enemies with kinetic weapons", 5, "+5% kinetic damage");
            Add("Anvil", "Killed 10 enemies with kinetic weapons", 10, "+10% kinetic damage");
            Add("Iron Rain", "Killed 20 enemies with kinetic weapons", 20, "+15% kinetic damage");
            key = Deeds.Key.KillMissile;
            Add("Hunter", "Killed 5 enemies with missile weapons", 5, "+5% missile damage");
            Add("Stalker", "Killed 10 enemies with missile weapons", 10, "+10% missile damage");
            Add("Volley Master", "Killed 20 enemies with missile weapons", 20, "+15% missile damage");
            key = Deeds.Key.EscortProtected;
            Add("Shield Wall", "Protected escorting ships from 5,000 damage with its own defences", 5000, "+5% sector defence shield and health", "Escort squadron capital");
            Add("Bulwark", "Protected escorting ships from 15,000 damage with its own defences", 15000, "+10% sector defence shield and health", "Escort squadron capital");
            Add("Aegis", "Protected escorting ships from 40,000 damage with its own defences", 40000, "+15% sector defence shield and health, +5% shields", "Escort squadron capital");
            key = Deeds.Key.SquadronFlak;
            Add("Screen", "Squadrons dealt 2,000 damage as flak", 2000, "+5% squadron flak damage", "Fighters only");
            Add("Hornet's Nest", "Squadrons dealt 6,000 damage as flak", 6000, "+10% squadron flak damage", "Fighters only");
            Add("Sky Warden", "Squadrons dealt 30,000 damage as flak", 30000, "+15% squadron flak damage", "Fighters only");
            key = Deeds.Key.BomberDamage;
            Add("Wasp", "Squadrons dealt 5,000 damage to medium or large ships", 5000, "+5% bomber damage", "Bombers only");
            Add("Ship Breaker", "Squadrons dealt 15,000 damage to medium or large ships", 15000, "+10% bomber damage", "Bombers only");
            Add("Leviathan Bane", "Squadrons dealt 80,000 damage to medium or large ships", 80000, "+15% bomber damage", "Bombers only");
            key = Deeds.Key.Flak;
            Add("Umbrella", "Dealt 4,000 damage as flak", 4000, "+5% flak damage");
            Add("Flak Wall", "Dealt 24,000 damage as flak", 24000, "+10% flak damage");
            Add("Sky Shroud", "Dealt 90,000 damage as flak", 90000, "+15% flak damage");
            key = Deeds.Key.RepairHealth;
            Add("Mender", "Repaired 5,000 health", 5000, "+5% hull repair");
            Add("Patchwork", "Repaired 15,000 health", 15000, "+10% hull repair");
            Add("Phoenix", "Repaired 40,000 health", 40000, "+15% hull repair");
            key = Deeds.Key.RepairShield;
            Add("Recharger", "Repaired 10,000 shields", 10000, "+5% shield regeneration");
            Add("Bright Shield", "Repaired 30,000 shields", 30000, "+10% shield regeneration");
            Add("Everlit", "Repaired 80,000 shields", 80000, "+15% shield regeneration");
            key = Deeds.Key.Siege;
            Add("Besieger", "Dealt 500 siege damage", 500, "+5% siege damage");
            Add("Wallbreaker", "Dealt 1,500 siege damage", 1500, "+10% siege damage");
            Add("World Cracker", "Dealt 8,000 siege damage", 8000, "+15% siege damage");
            key = Deeds.Key.Curiosities;
            Add("Wayfarer", "Explored 3 curiosities", 3, "+5% vision range");
            Add("Pathfinder", "Explored 8 curiosities", 8, "+10% vision range, +1 movement");
            Add("Far Wanderer", "Explored 20 curiosities", 20, "+15% vision range, +1 movement");
            // ---- v0.70
            key = Deeds.Key.PackLed;
            Add("Wolf Lead", "Led a pack of 4+ ships for most of a battle, 3 times", 3, "+5 points Pack Lead module effect");
            Add("Pack Alpha", "Led a pack of 4+ ships for most of a battle, 8 times", 8, "+10 points Pack Lead module effect");
            Add("Hunt Master", "Led a pack of 4+ ships for most of a battle, 20 times", 20, "+15 points Pack Lead module effect, +5° turn per battle turn");
            key = Deeds.Key.PackMember;
            Add("Wingmate", "Flew in a pack of 4+ ships for most of a battle, 3 times", 3, "+5% accuracy while in a pack", "Not as leader");
            Add("Packhound", "Flew in a pack of 4+ ships for most of a battle, 8 times", 8, "+10% accuracy while in a pack", "Not as leader");
            Add("Fang of the Pack", "Flew in a pack of 4+ ships for most of a battle, 20 times", 20, "+15% accuracy while in a pack, +5% damage", "Not as leader");
            key = Deeds.Key.Ambush;
            Add("Ghost", "1 ambush strike", 1, "-10% enemy detection range against it");
            Add("Phantom", "3 ambush strikes", 3, "-20% enemy detection range against it");
            Add("Nightfall", "8 ambush strikes", 8, "-30% enemy detection range against it, +10% critical damage");
            key = Deeds.Key.Distance;
            Add("Drifter", "Travelled 5,000 in battle", 5000, "+5% combat movement range");
            Add("Voyager", "Travelled 15,000 in battle", 15000, "+10% combat movement range");
            Add("Long Hauler", "Travelled 40,000 in battle", 40000, "+15% combat movement range, +2° turn per battle turn");
            key = Deeds.Key.Prototype;
            Add("Prototype", "First ship your empire built of its hull type", 1, "+25% hull");
            key = Deeds.Key.PrototypeBattles; keepStage = true;
            Add("Proven Design", "Prototype that fought 5 battles", 5, "+50% hull");
            Add("Class Leader", "Prototype that fought 15 battles", 15, "+75% hull, +25% accuracy");
            key = Deeds.Key.Captured;
            Add("Boarder", "Captured 1 ship by boarding", 1, "+10% boarding damage");
            Add("Corsair", "Captured 3 ships by boarding", 3, "+20% boarding damage");
            Add("Prize Taker", "Captured 8 ships by boarding", 8, "+30% boarding damage, +10% crew");
            key = Deeds.Key.KillSmall;
            Add("Gnat Swatter", "Destroyed 10 small ships", 10, "+5% damage against small ships");
            Add("Escort Killer", "Destroyed 25 small ships", 25, "+10% damage against small ships");
            Add("Swarm Breaker", "Destroyed 60 small ships", 60, "+15% damage against small ships, +5% accuracy");
            key = Deeds.Key.KillMediumShip;
            Add("Cruiser Hunter", "Destroyed 5 medium ships", 5, "+5% damage against medium ships");
            Add("Line Breaker", "Destroyed 12 medium ships", 12, "+10% damage against medium ships");
            Add("Fleet Scourge", "Destroyed 30 medium ships", 30, "+15% damage against medium ships, +5% hull");
            key = Deeds.Key.KillLarge;
            Add("Giant Slayer", "Destroyed 3 large ships", 3, "+5% damage against large ships");
            Add("Titan Killer", "Destroyed 8 large ships", 8, "+10% damage against large ships");
            Add("Dreadnought Bane", "Destroyed 20 large ships", 20, "+15% damage against large ships, +5% hull");
            key = Deeds.Key.DamageFront;
            Add("Jouster", "Dealt 10,000 damage to enemy front faces", 10000, "+5% damage on front hits");
            Add("Ram's Head", "Dealt 30,000 damage to enemy front faces", 30000, "+10% damage on front hits");
            Add("Head-On", "Dealt 160,000 damage to enemy front faces", 160000, "+15% damage on front hits, +5% hull");
            key = Deeds.Key.DamageBack;
            Add("Backstabber", "Dealt 10,000 damage to enemy rear faces", 10000, "+5% damage on rear hits");
            Add("Stern Chaser", "Dealt 30,000 damage to enemy rear faces", 30000, "+10% damage on rear hits");
            Add("Wolf at the Door", "Dealt 160,000 damage to enemy rear faces", 160000, "+15% damage on rear hits, +5% combat movement range");
            key = Deeds.Key.DamageTop;
            Add("High Ground", "Dealt 10,000 damage to enemy top faces", 10000, "+5% damage on top hits");
            Add("Overhead", "Dealt 30,000 damage to enemy top faces", 30000, "+10% damage on top hits");
            Add("Death from Above", "Dealt 160,000 damage to enemy top faces", 160000, "+15% damage on top hits, +5% accuracy");
            key = Deeds.Key.DamageBottom;
            Add("Keel Cutter", "Dealt 10,000 damage to enemy bottom faces", 10000, "+5% damage on bottom hits");
            Add("Deep Strike", "Dealt 30,000 damage to enemy bottom faces", 30000, "+10% damage on bottom hits");
            Add("From the Abyss", "Dealt 160,000 damage to enemy bottom faces", 160000, "+15% damage on bottom hits, +5% hull");
            key = Deeds.Key.KillPirate;
            Add("Pirate Hunter", "Destroyed 5 pirate ships", 5, "+10% damage against pirates", "Pirates only");
            Add("Privateer's Bane", "Destroyed 15 pirate ships", 15, "+20% damage against pirates", "Pirates only");
            Add("Scourge of the Lanes", "Destroyed 40 pirate ships", 40, "+30% damage against pirates; after a won battle, salvages 10% of the enemy losses' value as Dust", "Pirates only");
            key = Deeds.Key.KillBehemoth; forceStage = 3;
            Add("Behemoth Slayer", "Destroyed a behemoth", 1, "+30% damage against large ships, +30% hull");
            key = Deeds.Key.BattleKillsBest;
            Add("Hat Trick", "Destroyed 3 ships in a single battle", 3, "+10% damage");
            Add("Rampage", "Destroyed 5 ships in a single battle", 5, "+20% damage");
            Add("Annihilator", "Destroyed 10 ships in a single battle", 10, "+30% damage, +10% accuracy");
            key = Deeds.Key.SideDamage;
            Add("Gunwale", "Dealt 10,000 damage with side-mounted weapons", 10000, "+5% damage of side-mounted weapons");
            Add("Raking Fire", "Dealt 30,000 damage with side-mounted weapons", 30000, "+10% damage of side-mounted weapons");
            Add("Ship of the Line", "Dealt 160,000 damage with side-mounted weapons", 160000, "+15% damage of side-mounted weapons, +5% shields");
        }

        internal static Def ById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var d in All) if (d.Id == id) return d;
            return null;
        }

        /// <summary>Progress of a ship towards an honorific (1 or more: unlocked).</summary>
        internal static float Progress(Ship ship, Def d)
        {
            return d.Target > 0f ? Deeds.Get(ship, d.Key) / d.Target : 0f;
        }

        internal static bool Unlocked(Ship ship, Def d) { return Progress(ship, d) >= 1f; }
    }
}
