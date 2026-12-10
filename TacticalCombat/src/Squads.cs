using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace TacticalCombat
{
    /// <summary>
    /// Escort squadrons: a medium or large ship (the capital) with small ships attached as escorts.
    ///  - Shift + left-click works both ways: a capital selected and a small ship clicked, or a small ship selected
    ///    and a capital clicked. Shift-clicking the pair again detaches.
    ///  - Each side of the capital has an escort envelope: 50-80 from it, from 70° forward to 80° back of abeam.
    ///    An escort attaches to the envelope on the side it is nearest to, and only if it is within 50 of that
    ///    envelope; it gets the free spot in the envelope nearest to it (escorts stay at least 50 apart) and moves
    ///    there during the next replay.
    ///  - Every escort has its own spot (side, distance, angle, elevation up to ±70° above or below the capital's
    ///    own plane), adjustable in the Escort panel when it is selected. Spots and spacing are in 3D.
    ///  - Escorts match the capital's facing and get no move orders of their own while attached.
    /// Packs: small ships flying together. Shift + click a small ship onto another small ship (or onto any ship of
    /// its pack) to join; the ship joined leads, unless a ship of the pack carries a working Pack Lead module: then
    /// that ship leads (a random one if several). A pack holds at most 5 ships; members keep 50-70 from the leader,
    /// all around it (360°) and in its plane. Only the leader's Pack Lead module works; its effect covers the whole
    /// pack, the leader included. Members follow the leader like escorts follow a capital.
    /// This is a mod-side grouping; the game's own flotillas are left untouched.
    /// </summary>
    internal static class Squads
    {
        internal class Slot
        {
            public int Side;        // +1 right, -1 left
            public float Distance;  // from the capital
            public float Angle;     // from abeam: + forward, - back
            public float Elevation; // above (+) or below (-) the capital's own plane, degrees
        }

        internal class Squad
        {
            public bool Pack;       // a pack of small ships (own envelope), not a capital's escorts
            public readonly List<ulong> Escorts = new List<ulong>();
            public readonly Dictionary<ulong, Slot> Slots = new Dictionary<ulong, Slot>();
        }

        private static readonly Dictionary<ulong, Squad> squads = new Dictionary<ulong, Squad>();
        private static readonly Dictionary<ulong, ulong> escortOf = new Dictionary<ulong, ulong>();

        private static ConfigEntry<int> capacityMedium, capacityLarge, capacityHuge;
        private static ConfigEntry<float> minDistance, maxDistance, maxForward, maxBack, attachReach, separation, maxElevation;

        internal static Rect PanelRect;

        internal static float MinDistance { get { return minDistance.Value; } }
        internal static float MaxDistance { get { return Mathf.Max(minDistance.Value, maxDistance.Value); } }
        internal static float MaxForward { get { return maxForward.Value; } }
        internal static float MaxBack { get { return maxBack.Value; } }
        internal static float MaxElevation { get { return Mathf.Clamp(maxElevation.Value, 0f, 89f); } }

        // packs: 50-70 from the leader, all around it, in its plane; at most 5 ships
        internal const float PackMin = 50f, PackMax = 70f;
        internal const int PackShips = 5;

        internal static float EnvMin(Squad sq) { return sq != null && sq.Pack ? PackMin : MinDistance; }
        internal static float EnvMax(Squad sq) { return sq != null && sq.Pack ? PackMax : MaxDistance; }
        internal static float EnvForward(Squad sq) { return sq != null && sq.Pack ? 90f : MaxForward; }
        internal static float EnvBack(Squad sq) { return sq != null && sq.Pack ? 90f : MaxBack; }
        internal static float EnvElevation(Squad sq) { return sq != null && sq.Pack ? 0f : MaxElevation; }

        internal static void Init(ConfigFile config)
        {
            capacityMedium = config.Bind("Squadrons", "EscortsPerMedium", 2, "Small escorts a medium ship can lead.");
            capacityLarge = config.Bind("Squadrons", "EscortsPerLarge", 4, "Small escorts a large ship can lead.");
            capacityHuge = config.Bind("Squadrons", "EscortsPerHuge", 4, "Small escorts a huge ship can lead.");
            minDistance = config.Bind("Escorts", "MinDistance", 50f, "Escort envelope: nearest an escort sits to the ship it escorts.");
            maxDistance = config.Bind("Escorts", "MaxDistance", 80f, "Escort envelope: farthest an escort sits from the ship it escorts.");
            maxForward = config.Bind("Escorts", "MaxAngleForward", 70f, "Escort envelope: degrees forward of abeam.");
            maxBack = config.Bind("Escorts", "MaxAngleBack", 80f, "Escort envelope: degrees back of abeam.");
            attachReach = config.Bind("Escorts", "AttachReachBeyondEnvelope", 40f, "An escort can attach while inside an escort envelope or at most this far outside it.");
            separation = config.Bind("Escorts", "MinSeparation", 50f, "Attached escorts stay at least this far from one another (3D).");
            maxElevation = config.Bind("Escorts", "MaxElevation", 70f, "Escort envelope: degrees above or below the capital's own plane.");
        }

        internal static void Clear()
        {
            squads.Clear();
            escortOf.Clear();
        }

        private static ulong Guid(GalaxyEncounterShip s) { return s.EncounterShip.EncounterEntityGUID; }

        internal static int Capacity(GalaxyEncounterShip ship)
        {
            switch (Planning.SizeClass(ship))
            {
                case 1: return capacityMedium.Value;
                case 2: return capacityLarge.Value;
                case 3: return capacityHuge.Value;
                default: return 0;
            }
        }

        internal static bool IsEscort(GalaxyEncounterShip ship, out ulong capital)
        {
            return escortOf.TryGetValue(Guid(ship), out capital);
        }

        internal static bool CapitalOf(ulong escort, out ulong capital) { return escortOf.TryGetValue(escort, out capital); }

        private static readonly List<ulong> noEscorts = new List<ulong>();

        /// <summary>A capital's escorts in attach order (empty list if none).</summary>
        internal static List<ulong> EscortsOf(ulong capital)
        {
            Squad sq;
            return squads.TryGetValue(capital, out sq) ? sq.Escorts : noEscorts;
        }

        internal static IEnumerable<ulong> AllEscorts() { return new List<ulong>(escortOf.Keys); }

        /// <summary>An escort's (or pack member's) slot in its capital's local frame, as CommitEscorts uses it.</summary>
        internal static bool SlotOf(ulong escort, out ulong capital, out Vector3 offset)
        {
            offset = Vector3.zero;
            Squad sq;
            if (!escortOf.TryGetValue(escort, out capital) || !squads.TryGetValue(capital, out sq)) return false;
            int i = sq.Escorts.IndexOf(escort);
            if (i < 0) return false;
            offset = SlotOffset(sq, i);
            return true;
        }

        internal static Squad SquadOf(GalaxyEncounterShip capital)
        {
            Squad sq;
            return squads.TryGetValue(Guid(capital), out sq) ? sq : null;
        }

        // ------------------------------------------------------------------ envelope geometry (capital frame: x right, z forward)

        internal static Vector3 Offset(int side, float distance, float angle) { return Offset(side, distance, angle, 0f); }

        /// <summary>Capital-frame offset: 'distance' away, 'angle' from abeam in its plane, raised 'elevation' out of it.</summary>
        internal static Vector3 Offset(int side, float distance, float angle, float elevation)
        {
            float a = angle * Mathf.Deg2Rad, e = elevation * Mathf.Deg2Rad;
            float flat = distance * Mathf.Cos(e);
            return new Vector3(side * flat * Mathf.Cos(a), distance * Mathf.Sin(e), flat * Mathf.Sin(a));
        }

        internal static Vector3 Offset(Slot s) { return Offset(s.Side, s.Distance, s.Angle, s.Elevation); }

        /// <summary>The capital's full orientation (pitch and tilt included): escort spots are in its own frame.</summary>
        internal static Quaternion Frame(GalaxyEncounterShip capital) { return capital.Rotation; }

        private static Vector3 LocalOf(GalaxyEncounterShip capital, Vector3 world)
        {
            return Quaternion.Inverse(Frame(capital)) * (world - capital.Position);
        }

        /// <summary>Elevation of a capital-frame point, clamped to the envelope.</summary>
        private static float ElevationOf(Squad sq, Vector3 local)
        {
            float e = Mathf.Atan2(local.y, new Vector2(local.x, local.z).magnitude) * Mathf.Rad2Deg;
            return Mathf.Clamp(e, -EnvElevation(sq), EnvElevation(sq));
        }

        /// <summary>Distance from a capital-frame point to one side's envelope (at the point's own elevation).</summary>
        private static float DistanceToEnvelope(Squad sq, Vector3 local, int side)
        {
            float best = float.MaxValue, e = ElevationOf(sq, local);
            for (float a = -EnvBack(sq); a <= EnvForward(sq) + 0.01f; a += 1f)
                for (float d = EnvMin(sq); d <= EnvMax(sq) + 0.01f; d += 1f)
                    best = Mathf.Min(best, (Offset(side, d, a, e) - local).sqrMagnitude);
            return Mathf.Sqrt(best);
        }

        private static bool Separated(Squad sq, ulong except, Vector3 offset)
        {
            float min = separation.Value;
            foreach (var kv in sq.Slots)
                if (kv.Key != except && (Offset(kv.Value) - offset).sqrMagnitude < min * min - 1e-3f) return false;
            return true;
        }

        /// <summary>The free spot of one side's envelope nearest to 'wish' (capital frame), or null if the side is full.</summary>
        private static Slot FreeSpot(Squad sq, ulong escort, int side, Vector3 wish)
        {
            Slot best = null;
            float bestD = float.MaxValue, e0 = ElevationOf(sq, wish), lim = EnvElevation(sq);
            foreach (float de in ElevationSteps)
            {
                float e = Mathf.Clamp(e0 + de, -lim, lim);
                for (float a = -EnvBack(sq); a <= EnvForward(sq) + 0.01f; a += 2.5f)
                    for (float d = EnvMin(sq); d <= EnvMax(sq) + 0.01f; d += 2.5f)
                    {
                        Vector3 o = Offset(side, d, a, e);
                        float dd = (o - wish).sqrMagnitude;
                        if (dd >= bestD || !Separated(sq, escort, o)) continue;
                        bestD = dd;
                        best = new Slot { Side = side, Distance = d, Angle = a, Elevation = e };
                    }
                if (best != null) break; // the escort's own elevation first, others only if that layer is full
            }
            return best;
        }

        private static readonly float[] ElevationSteps = { 0f, 15f, -15f, 30f, -30f };

        private static string SideName(int side) { return side > 0 ? "right" : "left"; }

        // ------------------------------------------------------------------ attach / detach

        /// <summary>Shift-click with 'selected' selected on 'clicked'. Works both ways. Returns a message for the player.</summary>
        internal static string ShiftClick(GalaxyEncounterShip selected, GalaxyEncounterShip clicked)
        {
            if (selected == null || clicked == null || selected == clicked) return null;
            bool selSmall = Planning.SizeClass(selected) == 0, clkSmall = Planning.SizeClass(clicked) == 0;
            if (selSmall && !clkSmall) return ToggleEscort(clicked, selected);
            if (!selSmall && clkSmall) return ToggleEscort(selected, clicked);
            if (selSmall) return TogglePack(clicked, selected);
            return "Only small ships can be escorts";
        }

        internal static string ToggleEscort(GalaxyEncounterShip capital, GalaxyEncounterShip ship) { return ToggleEscort(capital, ship, false); }

        /// <summary>anyDistance: the computer pairing its own ships at battle start (no envelope reach needed).</summary>
        internal static string ToggleEscort(GalaxyEncounterShip capital, GalaxyEncounterShip ship, bool anyDistance)
        {
            if (capital == null || ship == null || capital == ship) return null;
            int cap = Capacity(capital);
            if (cap <= 0) return "Only medium and large ships can lead escorts";
            if (Planning.SizeClass(ship) != 0) return "Only small ships can be escorts";

            ulong c = Guid(capital), s = Guid(ship);
            ulong current;
            if (escortOf.TryGetValue(s, out current) && current == c)
            {
                Detach(s);
                return "Escort detached";
            }
            Squad own;
            if (squads.TryGetValue(s, out own) && own.Escorts.Count > 0) return "This ship leads a pack: release its pack first";
            Squad sq;
            if (!squads.TryGetValue(c, out sq)) sq = new Squad();
            if (sq.Escorts.Count >= cap) return "This " + Planning.SizeName(capital) + " ship already has " + cap + " escorts";

            // envelope on the side the escort is nearest to, if it is within reach
            Vector3 local = LocalOf(capital, ship.Position);
            float right = DistanceToEnvelope(sq, local, 1), left = DistanceToEnvelope(sq, local, -1);
            int first = right <= left ? 1 : -1;
            float firstD = Mathf.Min(right, left), secondD = Mathf.Max(right, left);
            float reach = anyDistance ? float.MaxValue : attachReach.Value;
            if (firstD > reach + 1e-3f)
                return "Too far: move within " + reach.ToString("0") + " of an escort envelope (nearest is " + firstD.ToString("0") + " away)";
            Slot slot = FreeSpot(sq, s, first, local);
            if (slot == null && secondD <= reach + 1e-3f) slot = FreeSpot(sq, s, -first, local);
            if (slot == null) return "No room in that envelope: escorts must stay " + separation.Value.ToString("0") + " apart";

            if (escortOf.ContainsKey(s)) Detach(s); // move from another capital
            squads[c] = sq;
            sq.Escorts.Add(s);
            sq.Slots[s] = slot;
            escortOf[s] = c;
            Planning.Orders.Remove(ship); // escorts get no own move orders
            WeaponPlanning.InvalidateRanges(); // escort weapon-range modules
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUAD ship " + s + " escorts " + c + " on the " + SideName(slot.Side) +
                               " at " + slot.Distance.ToString("0") + ", " + slot.Angle.ToString("0") + "°, elevation " + slot.Elevation.ToString("0") + "°");
            return "Escort attached on the " + SideName(slot.Side) + " (" + sq.Escorts.Count + "/" + cap + "), moves to its spot next turn";
        }

        internal static void Detach(ulong escort)
        {
            ulong c;
            if (!escortOf.TryGetValue(escort, out c)) return;
            escortOf.Remove(escort);
            WeaponPlanning.InvalidateRanges();
            Squad sq;
            if (squads.TryGetValue(c, out sq))
            {
                sq.Escorts.Remove(escort);
                sq.Slots.Remove(escort);
                if (sq.Pack && sq.Escorts.Count == 0) squads.Remove(c);
            }
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUAD ship " + escort + " detached from " + c);
        }

        // ------------------------------------------------------------------ packs

        internal static bool IsPackSquad(ulong leader)
        {
            Squad sq;
            return squads.TryGetValue(leader, out sq) && sq.Pack && sq.Escorts.Count > 0;
        }

        /// <summary>Is this ship in a pack (leader or member)? 'leader' is the pack's leader.</summary>
        internal static bool PackLeaderOf(ulong ship, out ulong leader)
        {
            leader = 0;
            if (IsPackSquad(ship)) { leader = ship; return true; }
            ulong c;
            if (escortOf.TryGetValue(ship, out c) && IsPackSquad(c)) { leader = c; return true; }
            return false;
        }

        internal static bool InPack(GalaxyEncounterShip s) { ulong l; return s != null && PackLeaderOf(Guid(s), out l); }

        /// <summary>The ships of a pack, leader first.</summary>
        internal static List<ulong> PackShipsOf(ulong leader)
        {
            var list = new List<ulong> { leader };
            Squad sq;
            if (squads.TryGetValue(leader, out sq) && sq.Pack) list.AddRange(sq.Escorts);
            return list;
        }

        /// <summary>A working Pack Lead module on this ship (not blocked by its twin slot)?</summary>
        internal static bool HasPackLead(ulong ship)
        {
            var s = WeaponPlanning.ShipByGuid(ship);
            var info = s != null && s.EncounterShip != null ? EscortAuras.Of(s.EncounterShip.Ship) : null;
            return info != null && info.Target == EscortXml.PackTarget && !info.TwinBlocked;
        }

        /// <summary>Shift-click of small ship 'ship' onto small ship 'target': join target's pack, or leave it again.</summary>
        internal static string TogglePack(GalaxyEncounterShip target, GalaxyEncounterShip ship) { return TogglePack(target, ship, false); }

        /// <summary>anyDistance: the computer forming its own packs at battle start (no envelope reach needed).</summary>
        internal static string TogglePack(GalaxyEncounterShip target, GalaxyEncounterShip ship, bool anyDistance)
        {
            if (target == null || ship == null || target == ship) return null;
            ulong s = Guid(ship), t = Guid(target), lead = t, c;
            if (escortOf.TryGetValue(t, out c))
            {
                if (!IsPackSquad(c)) return "That ship escorts another ship: it cannot lead a pack";
                lead = c;
            }
            // the pair again: leave the pack (a member clicked from its leader, or the leader from a member)
            if (escortOf.TryGetValue(s, out c) && c == lead) { Detach(s); ChooseLeader(lead); return "Left the pack"; }
            if (s == lead) { Detach(t); ChooseLeader(lead); return "Ship released from the pack"; }
            Squad own;
            if (squads.TryGetValue(s, out own) && own.Escorts.Count > 0) return "This ship leads a pack: release its pack first";
            var leader = WeaponPlanning.ShipByGuid(lead);
            if (leader == null || !leader.IsValid()) return null;
            Squad sq;
            if (!squads.TryGetValue(lead, out sq)) sq = new Squad();
            if (!sq.Pack && sq.Escorts.Count > 0) return "That ship leads escorts, not a pack";
            sq.Pack = true;
            if (sq.Escorts.Count >= PackShips - 1) return "A pack holds at most " + PackShips + " ships";
            Vector3 local = LocalOf(leader, ship.Position);
            float right = DistanceToEnvelope(sq, local, 1), left = DistanceToEnvelope(sq, local, -1);
            int first = right <= left ? 1 : -1;
            float firstD = Mathf.Min(right, left);
            if (!anyDistance && firstD > attachReach.Value + 1e-3f)
                return "Too far: move within " + attachReach.Value.ToString("0") + " of the pack's envelope (" + PackMin.ToString("0") + "-" + PackMax.ToString("0") + " from its leader; nearest is " + firstD.ToString("0") + " away)";
            Slot slot = FreeSpot(sq, s, first, local) ?? FreeSpot(sq, s, -first, local);
            if (slot == null) return "No room in the pack: its ships must stay " + separation.Value.ToString("0") + " apart";
            if (escortOf.ContainsKey(s)) Detach(s);
            squads[lead] = sq;
            sq.Escorts.Add(s);
            sq.Slots[s] = slot;
            escortOf[s] = lead;
            Planning.Orders.Remove(ship);
            WeaponPlanning.InvalidateRanges();
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PACK ship " + s + " joins the pack of " + lead + " (" + (sq.Escorts.Count + 1) + " ships)");
            ulong now = ChooseLeader(lead);
            string who = now == lead ? "" : ", " + ShipNames.Name(WeaponPlanning.ShipByGuid(now)) + " leads it (Pack Lead module)";
            return "Joined the pack (" + (sq.Escorts.Count + 1) + "/" + PackShips + ")" + who;
        }

        /// <summary>
        /// The pack's leader: the current one if it has a working Pack Lead module or nobody else has; otherwise a
        /// random ship with one. Returns the leader after the change.
        /// </summary>
        internal static ulong ChooseLeader(ulong lead)
        {
            Squad sq;
            if (!squads.TryGetValue(lead, out sq) || !sq.Pack || sq.Escorts.Count == 0 || HasPackLead(lead)) return lead;
            var candidates = new List<ulong>();
            foreach (var e in sq.Escorts) if (HasPackLead(e)) candidates.Add(e);
            if (candidates.Count == 0) return lead;
            ulong pick = candidates[Random.Range(0, candidates.Count)];
            Reroot(lead, pick, true);
            return pick;
        }

        /// <summary>Make 'newLead' (a member) the pack's leader; the old leader joins as a member if 'keepOld'.</summary>
        private static void Reroot(ulong oldLead, ulong newLead, bool keepOld)
        {
            Squad old;
            if (!squads.TryGetValue(oldLead, out old)) return;
            var members = new List<ulong>(old.Escorts);
            members.Remove(newLead);
            if (keepOld) members.Insert(0, oldLead);
            foreach (var e in old.Escorts) escortOf.Remove(e);
            squads.Remove(oldLead);
            var leader = WeaponPlanning.ShipByGuid(newLead);
            if (leader == null || !leader.IsValid()) return;
            var sq = new Squad { Pack = true };
            squads[newLead] = sq;
            foreach (var m in members)
            {
                var ship = WeaponPlanning.ShipByGuid(m);
                if (ship == null || !ship.IsValid()) continue;
                Vector3 local = LocalOf(leader, ship.Position);
                int side = local.x >= 0f ? 1 : -1;
                Slot slot = FreeSpot(sq, m, side, local) ?? FreeSpot(sq, m, -side, local);
                if (slot == null) continue;
                sq.Escorts.Add(m);
                sq.Slots[m] = slot;
                escortOf[m] = newLead;
                Planning.Orders.Remove(ship);
            }
            if (sq.Escorts.Count == 0) squads.Remove(newLead);
            WeaponPlanning.InvalidateRanges();
            Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PACK leader " + oldLead + " -> " + newLead + " (" + (sq.Escorts.Count + 1) + " ships)");
        }

        /// <summary>The pack's state as a line for the Pack Lead module box.</summary>
        internal static string PackStateText(ulong ship)
        {
            ulong lead;
            if (!PackLeaderOf(ship, out lead)) return "Inactive: not in a pack (Shift + click small ships together)";
            if (lead != ship) return "Inactive: " + ShipNames.Name(WeaponPlanning.ShipByGuid(lead)) + " leads this pack";
            return HasPackLead(ship) ? "ACTIVE: leads its pack of " + (EscortsOf(ship).Count + 1) + " ships" : "Inactive: its twin slot must stay empty";
        }

        /// <summary>Move an escort to the other side's envelope: only if it is within reach of it and there is room.</summary>
        private static string SwitchSide(GalaxyEncounterShip escort)
        {
            ulong c;
            if (!escortOf.TryGetValue(Guid(escort), out c)) return null;
            var capital = WeaponPlanning.ShipByGuid(c);
            Squad sq;
            if (capital == null || !squads.TryGetValue(c, out sq)) return null;
            Slot cur;
            if (!sq.Slots.TryGetValue(Guid(escort), out cur)) return null;
            int other = -cur.Side;
            Vector3 local = LocalOf(capital, escort.Position);
            float d = DistanceToEnvelope(sq, local, other);
            if (d > attachReach.Value + 1e-3f)
                return "Too far from the " + SideName(other) + " envelope (" + d.ToString("0") + ", must be within " + attachReach.Value.ToString("0") + ")";
            // keep the distance and angle if that spot is free, else the free spot nearest to the escort
            var mirrored = new Slot { Side = other, Distance = cur.Distance, Angle = cur.Angle, Elevation = cur.Elevation };
            Slot slot = Separated(sq, Guid(escort), Offset(mirrored)) ? mirrored : FreeSpot(sq, Guid(escort), other, local);
            if (slot == null) return "No room in the " + SideName(other) + " envelope";
            sq.Slots[Guid(escort)] = slot;
            return "Escort moves to the " + SideName(other) + " next turn";
        }

        /// <summary>Escort slot in the capital's local frame (x right, z forward).</summary>
        internal static Vector3 SlotOffset(Squad sq, int index)
        {
            Slot s;
            if (index < 0 || index >= sq.Escorts.Count || !sq.Slots.TryGetValue(sq.Escorts[index], out s))
                return Offset(index % 2 == 0 ? 1 : -1, MinDistance, 0f);
            return Offset(s);
        }

        /// <summary>Drop dead ships from squads (dead capital frees its escorts).</summary>
        internal static void Prune()
        {
            var dead = new List<ulong>();
            foreach (var kv in squads)
            {
                var cap = WeaponPlanning.ShipByGuid(kv.Key);
                if (cap == null || !cap.IsValid()) dead.Add(kv.Key);
                else
                {
                    var sq = kv.Value;
                    sq.Escorts.RemoveAll(e => { var s = WeaponPlanning.ShipByGuid(e); bool gone = s == null || !s.IsValid(); if (gone) { escortOf.Remove(e); sq.Slots.Remove(e); } return gone; });
                }
            }
            foreach (var c in dead)
            {
                var sq = squads[c];
                if (sq.Pack)
                {
                    // the pack goes on: a ship with a Pack Lead module leads (random among several), else the first member
                    ulong next = 0;
                    var withLead = new List<ulong>();
                    foreach (var e in sq.Escorts)
                    {
                        var es = WeaponPlanning.ShipByGuid(e);
                        if (es == null || !es.IsValid()) continue;
                        if (next == 0) next = e;
                        if (HasPackLead(e)) withLead.Add(e);
                    }
                    if (withLead.Count > 0) next = withLead[Random.Range(0, withLead.Count)];
                    if (next != 0) { Reroot(c, next, false); Plugin.Log.LogInfo(Phase0Logging.Stamp() + " PACK leader " + c + " lost, " + next + " leads"); continue; }
                }
                foreach (var e in sq.Escorts) escortOf.Remove(e);
                squads.Remove(c);
                Plugin.Log.LogInfo(Phase0Logging.Stamp() + " SQUAD capital " + c + " lost, escorts released");
            }
        }

        /// <summary>Called by Planning.CommitOrders after every non-escort ship has its segment.</summary>
        internal static void CommitEscorts(double t0, double t1, System.Text.StringBuilder log)
        {
            foreach (var kv in squads)
            {
                var sq = kv.Value;
                for (int i = 0; i < sq.Escorts.Count; i++)
                {
                    var ship = WeaponPlanning.ShipByGuid(sq.Escorts[i]);
                    if (ship == null || !ship.IsValid()) continue;
                    var seg = TacticalMotion.AddFollowSegment(sq.Escorts[i], t0, t1, ship.Position, ship.Rotation, kv.Key, SlotOffset(sq, i));
                    log.Append("  ship ").Append(ship.EncounterShip.ShipGUID).Append(" escort of ").Append(kv.Key)
                       .Append(seg.Join ? " joining slot " : " in slot ").Append(i + 1).AppendLine();
                }
            }
        }

        // ------------------------------------------------------------------ drawing (inside Planning's GL block)

        private static readonly Squad PackShape = new Squad { Pack = true }; // the pack envelope, for drawing
        private static readonly Color SlotColor = new Color(0.5f, 0.9f, 1f, 0.7f);
        private static readonly Color LinkColor = new Color(0.5f, 0.9f, 1f, 0.3f);
        private static readonly Color EnvelopeColor = new Color(0.5f, 0.9f, 1f, 0.45f);
        private static readonly Color EnvelopeFaintColor = new Color(0.5f, 0.9f, 1f, 0.2f);

        /// <summary>Outline of both escort envelopes at a pose.</summary>
        private static void DrawEnvelopes(Vector3 pos, Quaternion rot, Color c) { DrawEnvelopes(null, pos, rot, c, 0f, true); }

        /// <summary>
        /// Both escort envelopes at one elevation; with 'limits' also the outer edge at the top and bottom of the
        /// vertical envelope (±MaxElevation), faint, joined to the level one at the corners.
        /// </summary>
        private static void DrawEnvelopes(Squad sq, Vector3 pos, Quaternion rot, Color c, float elevation, bool limits)
        {
            float a0 = -EnvBack(sq), a1 = EnvForward(sq);
            float MinDistance = EnvMin(sq), MaxDistance = EnvMax(sq), MaxElevation = EnvElevation(sq);
            if (MaxElevation < 0.5f) limits = false; // a pack: flat
            const int steps = 30;
            Color faint = new Color(c.r, c.g, c.b, c.a * 0.45f);
            for (int side = -1; side <= 1; side += 2)
            {
                for (int i = 0; i < steps; i++)
                {
                    float x0 = Mathf.Lerp(a0, a1, i / (float)steps), x1 = Mathf.Lerp(a0, a1, (i + 1) / (float)steps);
                    Planning.DrawLine(pos + rot * Offset(side, MinDistance, x0, elevation), pos + rot * Offset(side, MinDistance, x1, elevation), c);
                    Planning.DrawLine(pos + rot * Offset(side, MaxDistance, x0, elevation), pos + rot * Offset(side, MaxDistance, x1, elevation), c);
                    if (limits)
                        for (int k = -1; k <= 1; k += 2)
                        {
                            float e = k * MaxElevation;
                            Planning.DrawLine(pos + rot * Offset(side, MaxDistance, x0, e), pos + rot * Offset(side, MaxDistance, x1, e), faint);
                        }
                }
                Planning.DrawLine(pos + rot * Offset(side, MinDistance, a0, elevation), pos + rot * Offset(side, MaxDistance, a0, elevation), c);
                Planning.DrawLine(pos + rot * Offset(side, MinDistance, a1, elevation), pos + rot * Offset(side, MaxDistance, a1, elevation), c);
                if (limits)
                    for (int k = 0; k < 2; k++)
                        for (int i = 0; i < 12; i++)
                        {
                            float a = k == 0 ? a0 : a1;
                            float e0 = Mathf.Lerp(-MaxElevation, MaxElevation, i / 12f), e1 = Mathf.Lerp(-MaxElevation, MaxElevation, (i + 1) / 12f);
                            Planning.DrawLine(pos + rot * Offset(side, MaxDistance, a, e0), pos + rot * Offset(side, MaxDistance, a, e1), faint);
                        }
            }
        }

        /// <summary>Formation slots at the capital's planned end pose, and links to the escorts.</summary>
        internal static void Draw(GalaxyEncounterShip capital, Vector3 endPos, Vector3 endFacing)
        {
            var sq = SquadOf(capital);
            if (sq == null) return;
            Quaternion rot = Planning.PlannedEndRotation(capital);
            for (int i = 0; i < sq.Escorts.Count; i++)
            {
                Vector3 slot = endPos + rot * SlotOffset(sq, i);
                if (!PlanGhosts.Shows(WeaponPlanning.ShipByGuid(sq.Escorts[i])))
                {
                    Planning.DrawCircle(slot, 3f, SlotColor, 12);
                    Planning.DrawLine(slot, slot + rot * Vector3.forward * 6f, SlotColor);
                }
                Planning.DrawLine(endPos, slot, LinkColor);
                var e = WeaponPlanning.ShipByGuid(sq.Escorts[i]);
                if (e != null && e.IsValid()) Planning.DrawLine(e.Position, slot, LinkColor);
            }
        }

        /// <summary>
        /// Envelopes for attaching: around the selected capital (now, where attaching is judged, and at its planned
        /// end pose), around every capital with room while a free small ship is selected, and around an escort's
        /// capital at its end pose while the escort is selected.
        /// </summary>
        internal static void DrawEnvelopeHints(GalaxyEncounterShip selected)
        {
            if (selected == null || !selected.IsValid()) return;
            Vector3 p, f;
            ulong c;
            // envelopes only while attaching (Shift held) or while adjusting an escort's spot (mouse on its panel)
            bool attaching = UnityEngine.Input.GetKey(KeyCode.LeftShift) || UnityEngine.Input.GetKey(KeyCode.RightShift);
            Vector3 m = UnityEngine.Input.mousePosition;
            if (IsEscort(selected, out c))
            {
                var cap = WeaponPlanning.ShipByGuid(c);
                if (cap == null || !cap.IsValid()) return;
                Planning.PlannedEndPose(cap, out p, out f);
                bool adjusting = PanelRect.Contains(new Vector2(m.x, Screen.height - m.y));
                Squad esq;
                Slot es;
                float elev = squads.TryGetValue(c, out esq) && esq.Slots.TryGetValue(Guid(selected), out es) ? es.Elevation : 0f;
                if (adjusting || attaching) DrawEnvelopes(esq, p, Planning.PlannedEndRotation(cap), EnvelopeColor, elev, true);
                Draw(cap, p, f);
                return;
            }
            if (!attaching) return;
            int capacity = Capacity(selected);
            if (capacity > 0)
            {
                DrawEnvelopes(selected.Position, Frame(selected), EnvelopeColor);
                Planning.PlannedEndPose(selected, out p, out f);
                if ((p - selected.Position).sqrMagnitude > 1f) DrawEnvelopes(p, Planning.PlannedEndRotation(selected), EnvelopeFaintColor);
                return;
            }
            foreach (var s in Planning.OwnShips())
            {
                int cp = Capacity(s);
                var sq = SquadOf(s);
                if (cp <= 0)
                {
                    // a small ship selected: the pack envelopes of nearby small ships it could join
                    ulong ec;
                    if (s == selected || IsEscort(s, out ec) || Vector3.Distance(s.Position, selected.Position) > 300f) continue;
                    if (sq != null && sq.Escorts.Count >= PackShips - 1) continue;
                    DrawEnvelopes(PackShape, s.Position, Frame(s), EnvelopeFaintColor, 0f, false);
                    continue;
                }
                if (sq != null && sq.Escorts.Count >= cp) continue;
                DrawEnvelopes(s.Position, Frame(s), EnvelopeFaintColor);
            }
        }

        /// <summary>Thin link from every escort to its capital (always visible while planning).</summary>
        internal static void DrawLinks()
        {
            foreach (var kv in escortOf)
            {
                var e = WeaponPlanning.ShipByGuid(kv.Key);
                var c = WeaponPlanning.ShipByGuid(kv.Value);
                if (e != null && c != null && e.IsValid() && c.IsValid()) Planning.DrawLine(e.Position, c.Position, LinkColor);
            }
        }

        // ------------------------------------------------------------------ formation panel (IMGUI)

        private static GUIStyle labelStyle, nameStyle, valueStyle;
        private const float EscortBoxH = 226f;

        /// <summary>One slider row: name on the left, value on the right, slider below with a clear gap.</summary>
        private static float SliderRow(float x, float y, float iw, string name, string value, float v, float min, float max)
        {
            GUI.Label(new Rect(x, y, iw, 20), name, nameStyle);
            GUI.Label(new Rect(x, y, iw, 20), value, valueStyle);
            return GUI.HorizontalSlider(new Rect(x, y + 24, iw, 16), v, min, max);
        }

        /// <summary>Height of the formation box of an attached escort (the escort module box is sized to sit above it).</summary>
        internal static float EscortHeight { get { return EscortBoxH + GameSkin.HeaderHeight(false) - 22f; } }

        /// <summary>Height the formation box will take for this ship (0: none).</summary>
        internal static float Height(GalaxyEncounterShip selected)
        {
            if (selected == null) return 0f;
            float d = GameSkin.HeaderHeight(false) - 22f;
            ulong c;
            if (IsEscort(selected, out c))
            {
                Squad sq;
                if (!squads.TryGetValue(c, out sq) || !sq.Slots.ContainsKey(Guid(selected))) return 0f;
                return sq.Pack ? EscortBoxH - 50f + d : EscortBoxH + d;
            }
            if (IsPackSquad(Guid(selected))) return 120f + d + ModuleLinesHeight(SquadOf(selected));
            int cap = Capacity(selected);
            if (cap <= 0) return 0f;
            var squad = SquadOf(selected);
            if (squad == null || squad.Escorts.Count == 0) return 112f + d;
            return 120f + d + ModuleLinesHeight(squad);
        }

        // ---- the capital's escorts box also lists the escort modules working for it

        private class ModuleLine { public string Text; public bool Active; public float H = -1f; } // H: wrapped height, as many lines as the text needs
        private static readonly List<ModuleLine> moduleLines = new List<ModuleLine>();
        private static Squad linesFor;
        private static int linesAt;
        private static GUIStyle activeStyle, inactiveStyle;

        private static List<ModuleLine> ModuleLines(Squad squad)
        {
            if (linesFor == squad && Time.frameCount < linesAt) return moduleLines;
            linesFor = squad;
            linesAt = Time.frameCount + 30;
            moduleLines.Clear();
            if (squad.Pack)
            {
                ulong lead = 0;
                foreach (var kv in squads) if (kv.Value == squad) lead = kv.Key;
                foreach (var g in PackShipsOf(lead))
                {
                    var ps = WeaponPlanning.ShipByGuid(g);
                    var pi = ps != null && ps.EncounterShip != null ? EscortAuras.Of(ps.EncounterShip.Ship) : null;
                    if (pi == null || pi.Target != EscortXml.PackTarget) continue;
                    bool on = g == lead && !pi.TwinBlocked;
                    string t = string.Format(pi.Effect.Text, pi.Percent) + (on ? " (whole pack)" : pi.TwinBlocked ? " - inactive: twin slot taken" : " - inactive: not the leader");
                    moduleLines.Add(new ModuleLine { Text = t, Active = on });
                }
                return moduleLines;
            }
            foreach (var e in squad.Escorts)
            {
                ulong cap;
                EscortAuras.Info info;
                var st = EscortAuras.StateOf(e, out cap, out info);
                if (info == null || info.Effect == null) continue;
                string text = string.Format(info.Effect.Text, info.Percent) + (info.Target == "Self" ? " (escort itself)" : info.Target == "Flotilla" ? " (flotilla)" : "");
                if (st != EscortAuras.State.Active) text += st == EscortAuras.State.TwinBlocked ? " - inactive: twin slot taken" : st == EscortAuras.State.OtherEscortActive ? " - inactive: same type already active" : " - inactive";
                moduleLines.Add(new ModuleLine { Text = text, Active = st == EscortAuras.State.Active });
            }
            return moduleLines;
        }

        private const float ModuleLineW = 150f - 16f; // the box's inner width

        private static void EnsureLineStyles()
        {
            if (activeStyle != null) return;
            if (labelStyle == null) labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            activeStyle = new GUIStyle(labelStyle) { fontSize = 12, wordWrap = true };
            activeStyle.normal.textColor = new Color(0.72f, 0.95f, 0.72f, 1f);
            inactiveStyle = new GUIStyle(activeStyle);
            inactiveStyle.normal.textColor = new Color(1f, 0.66f, 0.62f, 1f);
        }

        private static float LineHeight(ModuleLine line)
        {
            if (line.H < 0f)
            {
                EnsureLineStyles();
                line.H = Mathf.Max(18f, (line.Active ? activeStyle : inactiveStyle).CalcHeight(new GUIContent(line.Text), ModuleLineW)) + 2f;
            }
            return line.H;
        }

        private static float ModuleLinesHeight(Squad squad)
        {
            var lines = ModuleLines(squad);
            if (lines.Count == 0) return 0f;
            float h = 22f;
            foreach (var l in lines) h += LineHeight(l);
            return h;
        }

        internal static void OnGUI(GalaxyEncounterShip selected, float x, float y)
        {
            PanelRect = new Rect(0, 0, 0, 0);
            if (selected == null) return;
            if (labelStyle == null) labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
            if (nameStyle == null) nameStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = false, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0) };
            if (valueStyle == null) valueStyle = new GUIStyle(nameStyle) { alignment = TextAnchor.MiddleRight };
            // Narrow box (150 px) to the right of the ship stats; controls stacked vertically.
            const float w = 150f;
            float iw = w - 16f;
            float d = GameSkin.HeaderHeight(false) - 22f;
            ulong capitalGuid;
            if (IsEscort(selected, out capitalGuid))
            {
                Squad sq;
                Slot slot;
                if (!squads.TryGetValue(capitalGuid, out sq) || !sq.Slots.TryGetValue(Guid(selected), out slot)) return;
                bool pack = sq.Pack;
                PanelRect = new Rect(x, y, w, (pack ? EscortBoxH - 40f : EscortBoxH) + d); // pack: no elevation row (50 px); the button keeps a margin to the bottom edge
                float cy = GameSkin.Box(PanelRect, (pack ? "Pack, " : "Escort, ") + SideName(slot.Side));
                if (GUI.Button(new Rect(x + 8, cy, iw, 24), "Switch to " + SideName(-slot.Side)))
                {
                    string msg = SwitchSide(selected);
                    if (msg != null) WeaponPlanning.Feedback(msg);
                }
                cy += 34f;
                float nd = SliderRow(x + 8, cy, iw, "Distance", slot.Distance.ToString("0"), slot.Distance, EnvMin(sq), EnvMax(sq));
                cy += 46f;
                string angleText = Mathf.Abs(slot.Angle) < 1f ? "abeam" : slot.Angle > 0 ? slot.Angle.ToString("0") + "° fwd" : (-slot.Angle).ToString("0") + "° back";
                float na = SliderRow(x + 8, cy, iw, "Angle", angleText, slot.Angle, -EnvBack(sq), EnvForward(sq));
                cy += 46f;
                float ne = slot.Elevation;
                if (!pack)
                {
                    string elevText = Mathf.Abs(slot.Elevation) < 1f ? "level" : slot.Elevation > 0 ? slot.Elevation.ToString("0") + "° up" : (-slot.Elevation).ToString("0") + "° down";
                    ne = Mathf.Round(SliderRow(x + 8, cy, iw, "Elevation", elevText, slot.Elevation, -MaxElevation, MaxElevation));
                    cy += 50f;
                }
                else cy += 4f;
                if (Mathf.Abs(nd - slot.Distance) > 1e-3f || Mathf.Abs(na - slot.Angle) > 1e-3f || Mathf.Abs(ne - slot.Elevation) > 1e-3f)
                {
                    if (Separated(sq, Guid(selected), Offset(slot.Side, nd, na, ne))) { slot.Distance = nd; slot.Angle = na; slot.Elevation = ne; }
                    else WeaponPlanning.Feedback((pack ? "Pack ships" : "Escorts") + " must stay " + separation.Value.ToString("0") + " apart");
                }
                if (GUI.Button(new Rect(x + 8, cy, iw, 24), pack ? "Leave pack" : "Detach")) { Detach(Guid(selected)); if (pack) ChooseLeader(capitalGuid); }
                return;
            }
            var squad = SquadOf(selected);
            bool leadsPack = squad != null && squad.Pack && squad.Escorts.Count > 0;
            int cap = leadsPack ? PackShips - 1 : Capacity(selected);
            if (cap <= 0) return;
            int n = squad == null ? 0 : squad.Escorts.Count;
            if (leadsPack)
            {
                var plines = ModuleLines(squad);
                PanelRect = new Rect(x, y, w, 120f + d + ModuleLinesHeight(squad));
                float py = GameSkin.Box(PanelRect, "Pack " + (n + 1) + "/" + PackShips);
                GUI.Label(new Rect(x + 8, py, iw, 56), "This ship leads; select a pack ship to set its spot.", labelStyle);
                if (GUI.Button(new Rect(x + 8, py + 60, iw, 24), "Release pack"))
                    foreach (var e in new List<ulong>(squad.Escorts)) Detach(e);
                DrawModuleLines(plines, x, py + 92f, iw, "Pack Lead modules:");
                return;
            }
            if (n == 0)
            {
                PanelRect = new Rect(x, y, w, 112f + d);
                GameSkin.Box(PanelRect, "Escorts 0/" + cap);
                GUI.Label(new Rect(x + 8, y + 22 + d, iw, 86), "Shift + click a small ship within " + attachReach.Value.ToString("0") + " of an envelope to attach it.", labelStyle);
                return;
            }
            var lines = ModuleLines(squad);
            PanelRect = new Rect(x, y, w, 120f + d + ModuleLinesHeight(squad));
            float ty = GameSkin.Box(PanelRect, "Escorts " + n + "/" + cap);
            int r = 0, l = 0;
            foreach (var kv in squad.Slots) { if (kv.Value.Side > 0) r++; else l++; }
            GUI.Label(new Rect(x + 8, ty, iw, 20), "Left " + l + ", right " + r, labelStyle);
            GUI.Label(new Rect(x + 8, ty + 20, iw, 36), "Select an escort to set its spot.", labelStyle);
            if (GUI.Button(new Rect(x + 8, ty + 60, iw, 24), "Detach all"))
                foreach (var e in new List<ulong>(squad.Escorts)) Detach(e);
            DrawModuleLines(lines, x, ty + 92f, iw, "Escort modules:");
        }

        private static void DrawModuleLines(List<ModuleLine> lines, float x, float ly, float iw, string title)
        {
            if (lines.Count == 0) return;
            EnsureLineStyles();
            GUI.Label(new Rect(x + 8, ly, iw, 20), title, labelStyle);
            ly += 22f;
            foreach (var line in lines)
            {
                float lh = LineHeight(line);
                GUI.Label(new Rect(x + 8, ly, iw, lh), line.Text, line.Active ? activeStyle : inactiveStyle);
                ly += lh;
            }
        }
    }
}
