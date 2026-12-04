using System;
using System.Collections.Generic;
using UnityEngine;

namespace CrushHour
{
    [Serializable]
    public class CrowdSettings
    {
        [Min(100)] public int agentCount = 2000;
        public float radius = 0.22f;
        public float walkSpeed = 1.3f;
        [Tooltip("Extra speed multiplier at full panic: panicked people run and push.")]
        public float panicSpeedBoost = 0.9f;
        public float acceleration = 6f;

        [Header("Awareness & escape")]
        [Tooltip("Distance (m) at which people notice the fire (flames, smoke, screams).")]
        public float fireSightRange = 25f;
        [Tooltip("Chance per second that someone who hears the alarm (shouting, running people) realises there's a fire.")]
        public float awarenessSpread = 1f;
        [Tooltip("People closer than this (m) to the fire first run straight away from it, then head for a door.")]
        public float fleeDistance = 10f;
        [Tooltip("Seconds after the fire starts that the band stops playing. From then on everyone gradually realises something is wrong.")]
        public float showStopsAfter = 15f;
        [Tooltip("Chance per second, once the music has stopped, that someone still unaware starts to leave.")]
        public float showStoppedAwareness = 0.15f;
        [Tooltip("Distance (m) at which people can see that the door they're heading for is shut.")]
        public float closedDoorSight = 6f;
        [Tooltip("Metres of extra walking an informed person accepts per person-per-metre-of-door queueing at a door.")]
        public float doorCrowdWeight = 1f;

        [Header("Panic")]
        [Tooltip("How fast panic rises towards what the situation warrants (fire close by, crush, panicking neighbours).")]
        public float panicContagion = 0.8f;
        [Tooltip("Panic passed on is scaled by this, so panic fades with distance from its source.")]
        [Range(0f, 1f)] public float contagionFalloff = 0.85f;
        public float panicDecay = 0.02f;
        [Tooltip("Panic level at which a panic attack starts building up.")]
        [Range(0.5f, 1f)] public float panicAttackThreshold = 0.88f;
        [Tooltip("Seconds at that panic level before the attack hits.")]
        public float panicAttackDelay = 2.5f;
        [Tooltip("How long a panic attack lasts (s), min and max.")]
        public Vector2 panicAttackDuration = new(6f, 12f);

        [Header("Smoke")]
        [Tooltip("Smoke concentration (0-1) at which people notice it and realise something is wrong.")]
        public float smokeNoticeLevel = 0.2f;
        [Tooltip("Smoke concentration (0-1) above which breathing it in poisons people.")]
        public float smokeHarmLevel = 0.3f;
        [Tooltip("Dose per second in the thickest smoke. A dose of 1 means collapsing (injured).")]
        public float smokeDoseRate = 0.15f;
        [Tooltip("How fast the dose wears off in clean air, per second.")]
        public float smokeRecovery = 0.02f;
        [Tooltip("Dose from which people are visibly intoxicated (coughing, slowed down).")]
        public float intoxicatedDose = 0.15f;

        [Header("Gas")]
        [Tooltip("Gas concentration (0-1) above which breathing it in poisons people. Gas can't be seen or smelt by the crowd: it doesn't scare anyone.")]
        public float gasHarmLevel = 0.2f;
        [Tooltip("Gas dose per second at full concentration. A dose of 1 means collapsing (injured).")]
        public float gasDoseRate = 0.08f;
        [Tooltip("How fast the gas dose wears off in clean air, per second.")]
        public float gasRecovery = 0.03f;
        [Tooltip("Gas dose from which people cough (the first cough gives the leak away).")]
        public float coughDose = 0.1f;

        [Header("Crush")]
        [Tooltip("Crowd pressure (density x panic factor) above which people get hurt.")]
        public float crushThreshold = 8.5f;
        [Tooltip("Crush damage per second per unit of pressure above the threshold; 1 = injured. Was 0.08: crowds kept moving, so pressure spikes never lasted long enough to hurt anyone; 0.15 made one bad jam injure hundreds.")]
        public float injuryRate = 0.12f;

        [Header("Staff")]
        public float stewardRadius = 6f;
        [Tooltip("Radius (m) of a zone patrolman's ring. Patrolmen calm and queue people exactly like stewards do.")]
        public float patrolRadius = 6f;
        [Tooltip("Zone evacuation orders: how much each metre of walking to a door lowers its score. The score starts as the cosine between the ordered direction and the way to the door.")]
        public float orderDistanceWeight = 0.01f;

        [Header("Drunk people")]
        [Tooltip("Share of the crowd that is drunk (3x as likely in the Drinks zone). They ignore staff, police and zone orders and won't leave on their own: they have to be escorted out.")]
        [Range(0f, 0.5f)] public float drunkFraction = 0.02f;
        [Tooltip("How much more likely someone in the Drinks zone is to be drunk.")]
        public float drunkDrinksMultiplier = 3f;
        [Tooltip("Drunk walking speed as a share of normal.")]
        [Range(0.1f, 1f)] public float drunkSpeed = 0.6f;
        [Tooltip("Drunk people's panic is scaled by this (they don't take it seriously).")]
        [Range(0f, 1f)] public float drunkPanicFactor = 0.5f;
        [Tooltip("How fast a steward talks panic down (per second) for the people in their ring.")]
        public float stewardCalming = 0.5f;
        [Tooltip("Panicked people in a steward's ring stop and listen until their panic is down to this; then they're told the way out and let go.")]
        public float calmedPanic = 0.35f;
        [Tooltip("Seconds people stay reassured after a steward calmed them: their panic can't climb high again.")]
        public float calmedMemory = 12f;
        [Tooltip("Body-to-body spacing (m) stewards make people keep in their queues (normal bodies are 2 x radius).")]
        public float stewardQueueSpacing = 0.52f;
        [Tooltip("Seconds people keep queueing in order after leaving a steward's ring.")]
        public float orderlyMemory = 4f;
        [Tooltip("Reach (m) of a megaphone officer's announcement.")]
        public float policeAnnounceRadius = 14f;
        [Tooltip("Chance per announcement that someone still listening learns which doors are open.")]
        [Range(0f, 1f)] public float policeInformChance = 0.8f;
    }

    public enum AgentState : byte { Active, Safe, Injured }

    /// <summary>
    /// The crowd: a few thousand people who notice the fire, run from it, then try the nearest door
    /// (and the next one if it's shut). Panic spreads, crowds compress, and too much panic causes panic attacks.
    /// </summary>
    public partial class CrowdSimulation
    {
        const int W = FestivalVenue.Width, H = FestivalVenue.Height, N = FestivalVenue.CellCount;
        static readonly int[] DX = { 1, -1, 0, 0, 1, 1, -1, -1 };
        static readonly int[] DY = { 0, 0, 1, -1, 1, -1, 1, -1 };

        public readonly CrowdSettings settings;
        public readonly int count;
        public readonly Vector2[] position, velocity, anchor;
        public readonly float[] panic, damage, personalSpeed, stuckTime;
        public readonly AgentState[] state;
        /// <summary>Knows the fire is happening and is trying to get out.</summary>
        public readonly bool[] evacuating;
        /// <summary>Has been told (by a steward or the police) which doors are open, and avoids crowded ones.</summary>
        public readonly bool[] informed;
        /// <summary>Got far enough from the fire (or running away stopped helping); now heading for a door.</summary>
        public readonly bool[] hasFled;
        readonly float[] fleeTime;
        /// <summary>Door being headed for (-1 none), doors found shut (bit mask), time until reconsidering.</summary>
        public readonly int[] targetDoor, doorsFoundShut;
        readonly float[] retargetTime;
        /// <summary>
        /// Door a zone evacuation order sent this person to (-1 none). <see cref="ChooseDoor"/> follows it unless the
        /// door is shut, found shut or cut off, or the person is panicking (above 0.8: tunnel vision).
        /// </summary>
        public readonly int[] orderedDoor;
        /// <summary>
        /// Drunk: ignores stewards/patrols, police and zone orders (never informed, never evacuating), walks at
        /// <see cref="CrowdSettings.drunkSpeed"/> with a zig-zag, panics at half strength, runs from flames that are close
        /// and otherwise wanders. They don't leave on their own.
        /// </summary>
        public readonly bool[] drunk;
        /// <summary>
        /// Unit escorting this (drunk) person out (-1 none; the index is the game's). While escorted they walk to
        /// <see cref="SetEscortTarget"/>'s point instead of wandering, and <see cref="EscortOut"/> takes them out at the door.
        /// </summary>
        public readonly int[] escortedBy;
        /// <summary>
        /// Camera task (control room): a lost child. Wanders around (wider than a drunk, no zig-zag), follows its escort
        /// like a drunk person does, and joins the evacuation normally once it is evacuating and not escorted.
        /// Drawn small with a red shirt.
        /// </summary>
        public readonly bool[] child;
        /// <summary>Camera task (control room): part of a fight. Stands and shoves on the spot (drawn shaking).</summary>
        public readonly bool[] fighting;

        // ---- Evening phases (control room, driven by the game; all off by default)
        /// <summary>Seconds left rushing to <see cref="anchor"/> (ticket waves, bar rush, rain, the drop) instead of strolling.</summary>
        public readonly float[] hurry;
        /// <summary>0–1: shoving forward while rushing (gives way less, counts a little like panic in the pressure). Fades after the rush.</summary>
        public readonly float[] surge;
        /// <summary>Mosh pit: running round <see cref="moshCenter"/> at <see cref="moshRadius"/> (> 0 = in a pit).</summary>
        public readonly Vector2[] moshCenter;
        public readonly float[] moshRadius;
        /// <summary>Crowd surfer: carried over everyone's heads towards <see cref="anchor"/>; nobody bumps into them. Drawn lying up high.</summary>
        public readonly bool[] surfer;
        /// <summary>Dancing to the beat (HEADLINER): only how they're drawn.</summary>
        public readonly bool[] dancing;
        readonly Vector2[] escortPoint;
        readonly float[] escortSpeed;
        /// <summary>Door each person left through (-1 while inside, or injured).</summary>
        public readonly int[] exitDoor;
        /// <summary>How many people have left through each door (index into venue.doors).</summary>
        public readonly int[] exitsByDoor;
        /// <summary>Seconds left of a panic attack (0 = none), and build-up towards one.</summary>
        public readonly float[] attackTime, attackBuildUp;
        /// <summary>Seconds left of queueing in order because a steward is organising them (spaced out, no pushing).</summary>
        public readonly float[] orderlyTime;
        /// <summary>Smoke breathed in (0-1); collapse at 1.</summary>
        public readonly float[] smokeDose;
        /// <summary>Seconds left standing still listening to a steward (refreshed while still panicked), and of staying reassured afterwards.</summary>
        public readonly float[] listeningTime, reassuredTime;
        /// <summary>
        /// Fright from a sudden shock (a light tower crashing down nearby): a floor under the fear they feel, starting at
        /// <see cref="ShockFear"/> and fading to 0 over <see cref="ShockDuration"/> s. 0 for everyone unless <see cref="Shock"/> is called.
        /// </summary>
        public readonly float[] shock;
        /// <summary>Gas breathed in (0-1); collapse at 1. Separate from smokeDose: gas doesn't scare anyone by itself.</summary>
        public readonly float[] gasDose;
        /// <summary>Fear right after a shock: as much as standing 2 m from the flames.</summary>
        public const float ShockFear = 0.85f, ShockDuration = 10f;
        readonly List<int> nearby = new();
        readonly System.Random rng;
        float[] doorCrowd = Array.Empty<float>();
        int openDoorMask, crowdCountdown;
        float incidentTime;
        public bool ShowStopped => incidentTime >= settings.showStopsAfter;

        // Spatial hash over the venue grid, rebuilt every step.
        readonly int[] agentCell, sorted;
        readonly int[] cellCount = new int[N], cellActive = new int[N], cellStart = new int[N], cellCursor = new int[N];
        readonly float[] cellPanic = new float[N];
        /// <summary>"FIRE!" being shouted: strongest at the flames and around people running, fading with distance.</summary>
        public readonly float[] alarm = new float[N];
        readonly float[] alarmNext = new float[N];
        float alarmTimer;
        /// <summary>Smoothed people per m².</summary>
        public readonly float[] density = new float[N];
        /// <summary>Density amplified by panic: the crush-risk metric.</summary>
        public readonly float[] pressure = new float[N];

        public float MaxPressure { get; private set; }
        public int MaxPressureCell { get; private set; }
        public int ActiveCount { get; private set; }
        public int SafeCount { get; private set; }
        public int InjuredCount { get; private set; }
        public int PanickedCount { get; private set; }
        public int EvacuatingCount { get; private set; }
        public int PanicAttackCount { get; private set; }
        public int PanicAttacksTotal { get; private set; }
        public int InjuredByCrush { get; private set; }
        public int InjuredByFire { get; private set; }
        public int InjuredBySmoke { get; private set; }
        /// <summary>Crushed under a collapsing structure (light tower).</summary>
        public int InjuredByCollapse { get; private set; }
        public int InjuredByGas { get; private set; }
        /// <summary>People inside with a gas dose of at least coughDose.</summary>
        public int CoughingCount { get; private set; }
        public int IntoxicatedCount { get; private set; }
        /// <summary>Drunk people still inside (active).</summary>
        public int DrunkInsideCount { get; private set; }
        /// <summary>Active people who aren't drunk: the ones who can get out on their own.</summary>
        public int SoberActiveCount => ActiveCount - DrunkInsideCount;
        float simTime;

        public CrowdSimulation(CrowdSettings settings, FestivalVenue venue, System.Random rng)
        {
            this.settings = settings;
            this.rng = rng;
            count = settings.agentCount;
            position = new Vector2[count];
            velocity = new Vector2[count];
            anchor = new Vector2[count];
            panic = new float[count];
            damage = new float[count];
            personalSpeed = new float[count];
            stuckTime = new float[count];
            state = new AgentState[count];
            evacuating = new bool[count];
            informed = new bool[count];
            hasFled = new bool[count];
            fleeTime = new float[count];
            targetDoor = new int[count];
            doorsFoundShut = new int[count];
            retargetTime = new float[count];
            attackTime = new float[count];
            attackBuildUp = new float[count];
            orderlyTime = new float[count];
            smokeDose = new float[count];
            listeningTime = new float[count];
            reassuredTime = new float[count];
            shock = new float[count];
            gasDose = new float[count];
            agentCell = new int[count];
            sorted = new int[count];
            orderedDoor = new int[count];
            drunk = new bool[count];
            escortedBy = new int[count];
            child = new bool[count];
            fighting = new bool[count];
            hurry = new float[count];
            surge = new float[count];
            moshCenter = new Vector2[count];
            moshRadius = new float[count];
            surfer = new bool[count];
            dancing = new bool[count];
            escortPoint = new Vector2[count];
            escortSpeed = new float[count];
            Array.Fill(escortedBy, -1);
            exitDoor = new int[count];
            exitsByDoor = new int[venue.doors.Count];
            Array.Fill(targetDoor, -1);
            Array.Fill(orderedDoor, -1);
            Array.Fill(exitDoor, -1);
            Spawn(venue);
            AssignDrunks(venue);
            InitializeAmbient(venue);
            UpdateCounts();
        }

        void Spawn(FestivalVenue venue)
        {
            float totalWeight = 0f;
            foreach (var zone in venue.crowdZones) totalWeight += zone.weight;
            var placed = new int[N];

            for (int i = 0; i < count; i++)
            {
                Vector2 p = Vector2.zero;
                for (int attempt = 0; attempt < 400; attempt++)
                {
                    float pick = (float)rng.NextDouble() * totalWeight;
                    var zone = venue.crowdZones[0];
                    foreach (var z in venue.crowdZones)
                    {
                        zone = z;
                        if ((pick -= z.weight) <= 0f) break;
                    }
                    float x = zone.rect.xMin + (float)rng.NextDouble() * zone.rect.width;
                    // Fans pack in towards the stage.
                    float t = zone.stageFacing ? Mathf.Sqrt((float)rng.NextDouble()) : (float)rng.NextDouble();
                    float y = zone.rect.yMin + t * zone.rect.height;
                    p = new Vector2(x, y);
                    int c = FestivalVenue.CellAt(p);
                    if (venue.cells[c] == CellType.Open && (placed[c] < 3 || attempt > 300))
                    {
                        placed[c]++;
                        break;
                    }
                }
                position[i] = anchor[i] = p;
                personalSpeed[i] = 0.8f + 0.4f * (float)rng.NextDouble();
            }
        }

        /// <summary>Each person is drunk with chance drunkFraction, times drunkDrinksMultiplier in the Drinks zone.</summary>
        void AssignDrunks(FestivalVenue venue)
        {
            int drinks = venue.regions.FindIndex(r => r.name == "Drinks");
            for (int i = 0; i < count; i++)
            {
                float chance = settings.drunkFraction;
                if (drinks >= 0 && venue.regionOf[CellOf(position[i])] == drinks) chance *= settings.drunkDrinksMultiplier;
                drunk[i] = rng.NextDouble() < chance;
            }
        }

        public static int CellOf(Vector2 p) => FestivalVenue.CellAt(p);

        void BuildSpatialHash()
        {
            Array.Clear(cellCount, 0, N);
            Array.Clear(cellActive, 0, N);
            Array.Clear(cellPanic, 0, N);
            for (int i = 0; i < count; i++)
            {
                if (state[i] == AgentState.Safe) continue;
                int c = CellOf(position[i]);
                agentCell[i] = c;
                cellCount[c]++;
                if (state[i] != AgentState.Active) continue;
                cellActive[c]++;
                cellPanic[c] += Mathf.Max(panic[i], 0.4f * surge[i]);
            }
            int run = 0;
            for (int c = 0; c < N; c++)
            {
                cellStart[c] = cellCursor[c] = run;
                run += cellCount[c];
            }
            for (int i = 0; i < count; i++)
                if (state[i] != AgentState.Safe) sorted[cellCursor[agentCell[i]]++] = i;

            MaxPressure = 0f;
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    int people = 0, active = 0;
                    float panicSum = 0f;
                    for (int oy = -1; oy <= 1; oy++)
                    {
                        int ny = y + oy;
                        if (ny < 0 || ny >= H) continue;
                        for (int ox = -1; ox <= 1; ox++)
                        {
                            int nx = x + ox;
                            if (nx < 0 || nx >= W) continue;
                            people += cellCount[ny * W + nx];
                            active += cellActive[ny * W + nx];
                            panicSum += cellPanic[ny * W + nx];
                        }
                    }
                    int c = y * W + x;
                    density[c] = 0.5f * cellCount[c] + 0.5f * people / 9f;
                    // People lying on the ground take up room (density) but don't push (pressure),
                    // otherwise every injury raises the pressure around it and crushes cascade unrealistically.
                    float standing = 0.5f * cellActive[c] + 0.5f * active / 9f;
                    float pushing = standing + 0.3f * (density[c] - standing);
                    float avgPanic = active > 0 ? panicSum / active : 0f;
                    pressure[c] = pushing * (1f + 2f * Mathf.Max(0f, avgPanic - 0.3f));
                    if (pressure[c] > MaxPressure)
                    {
                        MaxPressure = pressure[c];
                        MaxPressureCell = c;
                    }
                }
            }
        }

        /// <summary>How many people are queueing at each door, per metre of door width.</summary>
        void UpdateDoorCrowding(FestivalVenue venue)
        {
            if (doorCrowd.Length != venue.doors.Count) doorCrowd = new float[venue.doors.Count];
            for (int d = 0; d < venue.doors.Count; d++)
                doorCrowd[d] = ActiveWithin(venue.doors[d].Center, 8f).Count / (float)venue.doors[d].Width;
        }

        /// <summary>The alarm spreads one metre per tick (5 m/s) from the fire and from everyone already fleeing.</summary>
        void UpdateAlarm(FestivalVenue venue, float dt)
        {
            alarmTimer -= dt;
            if (alarmTimer > 0f) return;
            alarmTimer = 0.2f;
            for (int c = 0; c < N; c++) alarm[c] *= 0.6f;
            foreach (int c in venue.fireCells) alarm[c] = 1f;
            for (int i = 0; i < count; i++)
                if (state[i] == AgentState.Active && evacuating[i])
                    alarm[agentCell[i]] = Mathf.Max(alarm[agentCell[i]], 0.6f + 0.4f * panic[i]);
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    int c = y * W + x;
                    float loudest = 0f;
                    if (x > 0) loudest = Mathf.Max(loudest, alarm[c - 1]);
                    if (x < W - 1) loudest = Mathf.Max(loudest, alarm[c + 1]);
                    if (y > 0) loudest = Mathf.Max(loudest, alarm[c - W]);
                    if (y < H - 1) loudest = Mathf.Max(loudest, alarm[c + W]);
                    alarmNext[c] = Mathf.Max(alarm[c], loudest * 0.9f);
                }
            }
            Array.Copy(alarmNext, alarm, N);
        }

        public void Step(float dt, FestivalVenue venue, bool incident)
        {
            if (!ArrivalsComplete)
            {
                StepArrivals(dt, venue);
                return;
            }
            BuildSpatialHash();
            openDoorMask = venue.OpenDoorMask;
            simTime += dt;
            if (incident)
            {
                UpdateAlarm(venue, dt);
                incidentTime += dt;
            }
            if (--crowdCountdown <= 0)
            {
                UpdateDoorCrowding(venue);
                crowdCountdown = 10;
            }
            float diameter = settings.radius * 2f, diameterSq = diameter * diameter;
            float sight = settings.fireSightRange;

            for (int i = 0; i < count; i++)
            {
                if (state[i] != AgentState.Active) continue;
                Vector2 p = position[i];
                int c = agentCell[i], cx = c % W, cy = c / W;
                bool orderly = orderlyTime[i] > 0f;
                if (orderly) orderlyTime[i] -= dt;
                if (orderly && InDanger(venue, c)) orderly = false; // in the smoke, hurry instead
                bool listening = listeningTime[i] > 0f;
                if (listening) listeningTime[i] -= dt;
                bool reassured = reassuredTime[i] > 0f;
                if (reassured) reassuredTime[i] -= dt;
                // A steward's queue: keep a gap to the people around you instead of pressing into them.
                float space = orderly ? Mathf.Max(diameter, settings.stewardQueueSpacing) : diameter;
                float spaceSq = space * space;

                // Neighbours: body contact, who is panicking, and who knows which doors are shut.
                Vector2 push = Vector2.zero;
                float panicSum = 0f;
                int neighbours = 0, heardShut = 0;
                for (int oy = -1; oy <= 1; oy++)
                {
                    int ny = cy + oy;
                    if (ny < 0 || ny >= H) continue;
                    for (int ox = -1; ox <= 1; ox++)
                    {
                        int nx = cx + ox;
                        if (nx < 0 || nx >= W) continue;
                        int nc = ny * W + nx, end = cellStart[nc] + cellCount[nc];
                        for (int s = cellStart[nc]; s < end; s++)
                        {
                            int j = sorted[s];
                            if (j == i || surfer[j]) continue;   // a crowd surfer is above everyone's heads
                            Vector2 d = p - position[j];
                            float dsq = d.sqrMagnitude;
                            bool fallen = state[j] == AgentState.Injured;
                            float reach = fallen ? diameter : space;
                            if (dsq < (fallen ? diameterSq : spaceSq))
                            {
                                float dist = Mathf.Sqrt(dsq);
                                Vector2 n = dist > 1e-4f ? d / dist : new Vector2(Mathf.Cos(i), Mathf.Sin(i));
                                // The fallen can be stepped over, slowly.
                                push += n * ((reach - dist) * (fallen ? 0.15f : 0.5f));
                            }
                            if (dsq < 2.25f)
                            {
                                panicSum += state[j] == AgentState.Injured ? 0.6f : panic[j];
                                heardShut |= doorsFoundShut[j]; // "it's shut up there!" passes back through the queue
                                neighbours++;
                            }
                        }
                    }
                }

                if (surfer[i]) push = Vector2.zero;
                if (surge[i] > 0f && hurry[i] <= 0f) surge[i] = Mathf.Max(0f, surge[i] - 0.5f * dt);
                float localDensity = density[c];
                int fd = venue.fireDistance[c];
                float pv = panic[i];
                bool inAttack = attackTime[i] > 0f;

                float smokeHere = venue.smoke[c];
                // Gas works whether or not anyone knows about it yet; nobody notices it by itself (no fear, no fleeing).
                float gasHere = venue.gas[c];
                if (gasHere > 0f || gasDose[i] > 0f)
                {
                    if (gasHere > settings.gasHarmLevel)
                        gasDose[i] += (gasHere - settings.gasHarmLevel) / (1f - settings.gasHarmLevel) * settings.gasDoseRate * dt;
                    else
                        gasDose[i] = Mathf.Max(0f, gasDose[i] - settings.gasRecovery * dt);
                    if (gasDose[i] >= 1f)
                    {
                        Injure(i);
                        InjuredByGas++;
                        continue;
                    }
                }
                if (incident)
                {
                    // Breathing smoke: a dose builds up the thicker it is and the longer you stay; it wears off in clean air.
                    if (smokeHere > settings.smokeHarmLevel)
                        smokeDose[i] += (smokeHere - settings.smokeHarmLevel) / (1f - settings.smokeHarmLevel) * settings.smokeDoseRate * dt;
                    else
                        smokeDose[i] = Mathf.Max(0f, smokeDose[i] - settings.smokeRecovery * dt);
                    if (smokeDose[i] >= 1f)
                    {
                        Injure(i);
                        InjuredBySmoke++;
                        continue;
                    }
                }

                if (incident && !inAttack)
                {
                    // Becoming aware: seeing the fire or its smoke, hearing people shout, or seeing a gate open nearby with people streaming out.
                    // (Drunk people never decide to leave: they have to be escorted out.)
                    if (drunk[i]) { }
                    else if (fd < sight || smokeHere > settings.smokeNoticeLevel || venue.seesOpenGate[c]) evacuating[i] = true;
                    else if (!evacuating[i] && alarm[c] > 0.3f && rng.NextDouble() < settings.awarenessSpread * dt) evacuating[i] = true;
                    else if (!evacuating[i] && ShowStopped && rng.NextDouble() < settings.showStoppedAwareness * dt) evacuating[i] = true; // the music has stopped...

                    // Panic rises towards what the situation warrants, and fades slowly once it's better.
                    // Touching distance of the flames is terrifying; further away it is frightening but bearable. So is choking smoke.
                    float fear = fd <= 1 ? 1f : fd < sight ? 0.85f * Mathf.Clamp01(1f - (fd - 2f) / sight) : 0f;
                    fear = Mathf.Max(fear, smokeHere * 0.6f);
                    if (shock[i] > 0f)
                    {
                        // Still shaken by something that just crashed down next to them.
                        fear = Mathf.Max(fear, shock[i]);
                        shock[i] = Mathf.Max(0f, shock[i] - ShockFear / ShockDuration * dt);
                    }
                    // Being squeezed, and being stuck in a jam for a long time, wears people down.
                    float crush = Mathf.Clamp01((localDensity - 3f) / 4f) + Mathf.Clamp01((stuckTime[i] - 1f) / 6f) * 0.8f;
                    float social = neighbours > 0 ? panicSum / neighbours * settings.contagionFalloff : 0f;
                    float target = Mathf.Min(1f, Mathf.Max(fear, Mathf.Max(crush, social)));
                    // Calmed by a steward: reassured people don't get swept up again (unless the flames are right there).
                    if (reassured && fd > 1) target = Mathf.Min(target, settings.calmedPanic + 0.1f);
                    // While a steward is talking to them, the panic around them doesn't get through.
                    if (listening && !InDanger(venue, c)) target = 0f;
                    if (drunk[i]) target *= settings.drunkPanicFactor;
                    pv = target > pv ? pv + (target - pv) * settings.panicContagion * dt : Mathf.Max(target, pv - settings.panicDecay * dt);
                    if (pv > 0.3f && !drunk[i]) evacuating[i] = true;
                    if (venue.seesOpenGate[c]) doorsFoundShut[i] &= ~openDoorMask; // "that gate's open now!"
                    else doorsFoundShut[i] |= heardShut & ~openDoorMask;

                    // Too much panic for too long: a panic attack.
                    if (pv >= settings.panicAttackThreshold)
                    {
                        attackBuildUp[i] += dt;
                        if (attackBuildUp[i] >= settings.panicAttackDelay)
                        {
                            attackTime[i] = Mathf.Lerp(settings.panicAttackDuration.x, settings.panicAttackDuration.y, (float)rng.NextDouble());
                            attackBuildUp[i] = 0f;
                            inAttack = true;
                            PanicAttacksTotal++;
                        }
                    }
                    else attackBuildUp[i] = Mathf.Max(0f, attackBuildUp[i] - dt);
                    panic[i] = pv;
                }

                Vector2 desired;
                if (inAttack)
                {
                    // Frozen to the spot (and spreading fear); only the crowd moves them.
                    panic[i] = 1f;
                    attackTime[i] -= dt;
                    if (attackTime[i] <= 0f)
                    {
                        attackTime[i] = 0f;
                        panic[i] = 0.6f;
                    }
                    desired = Vector2.zero;
                }
                else if (fighting[i] && !InDanger(venue, c))
                {
                    // Shoving on the spot; the crowd still pushes them about.
                    desired = Vector2.zero;
                }
                else if (listening && !InDanger(venue, c))
                {
                    // Standing still while a steward calms them down; they'll be sent on their way once calm.
                    desired = Vector2.zero;
                }
                else if (child[i] && (escortedBy[i] >= 0 || !evacuating[i]))
                {
                    desired = ChildVelocity(i, c, p, venue, incident, fd, localDensity);
                }
                else if (drunk[i])
                {
                    desired = DrunkVelocity(i, c, p, venue, incident, fd, localDensity);
                }
                else if (!evacuating[i])
                {
                    Vector2 to = anchor[i] - p;
                    float m = to.magnitude;
                    if (surfer[i])
                    {
                        // Passed over the heads towards the front.
                        desired = m > 0.3f ? to * (0.75f / m) : Vector2.zero;
                    }
                    else if (moshRadius[i] > 0f)
                    {
                        desired = MoshVelocity(i, p, localDensity);
                    }
                    else if (hurry[i] > 0f)
                    {
                        // Rushing somewhere (the bar, out of the rain, forward on the drop): push on through the crowd.
                        hurry[i] -= dt;
                        float slow = Mathf.Lerp(Mathf.Clamp(1.1f - 0.17f * localDensity, 0.12f, 1f), 1f, surge[i]);
                        desired = m > 0.6f ? to / m * (settings.walkSpeed * personalSpeed[i] * (1.15f + 0.5f * surge[i]) * slow) : Vector2.zero;
                    }
                    else
                    {
                        // Still enjoying the show: wander, watch, queue (main's ambient behaviour).
                        desired = AmbientVelocity(i, p, venue, localDensity);
                    }
                }
                else
                {
                    // First get away from the flames, then make for a door. Running away stops when it no longer helps
                    // (cornered against the fence, or still close after a few seconds): then a door route around the fire is better.
                    if (fd >= settings.fleeDistance) hasFled[i] = true;
                    else if (fd <= 2 && hasFled[i])
                    {
                        hasFled[i] = false;
                        fleeTime[i] = 0f;
                    }
                    if (!hasFled[i] && (venue.fleeDirection[c] == Vector2.zero || fleeTime[i] > 4f)) hasFled[i] = true;
                    Vector2 dir;
                    if (!hasFled[i])
                    {
                        fleeTime[i] += dt;
                        dir = (FestivalVenue.CellCenter(c) + venue.fleeDirection[c] - p).normalized;
                    }
                    else
                    {
                        dir = DoorDirection(i, c, p, venue, dt);
                    }

                    float slow, urgency;
                    if (orderly)
                    {
                        // Organised by a steward: keep moving at the queue's pace, walk briskly but don't run or shove.
                        slow = Mathf.Clamp(1.1f - 0.17f * localDensity, 0.12f, 1f);
                        urgency = 1f + settings.panicSpeedBoost * pv * 0.3f;
                    }
                    else
                    {
                        slow = Mathf.Clamp(1.1f - 0.17f * localDensity, 0.12f, 1f);
                        slow = Mathf.Lerp(slow, 1f, 0.5f * pv); // panic makes people push on regardless
                        urgency = 1f + settings.panicSpeedBoost * pv;
                    }
                    float coughing = 1f - 0.5f * Mathf.Clamp01(smokeDose[i]); // short of breath
                    desired = dir * (settings.walkSpeed * personalSpeed[i] * urgency * slow * coughing);
                }

                velocity[i] = Vector2.MoveTowards(velocity[i], desired, settings.acceleration * dt);
                // Panicked people give way less, so they compress the crowd around them; organised queues don't.
                float giveWay = orderly ? 1f : Mathf.Lerp(1f, 0.55f, Mathf.Max(panic[i], surge[i]));
                Vector2 next = p + velocity[i] * dt + Vector2.ClampMagnitude(push * giveWay, 0.15f);
                next = ResolveWalls(venue, p, next);
                // A strolling guest can be jostled by neighbours, particularly near the ticket lanes.
                if (!evacuating[i] && escortedBy[i] < 0 && venue.regionOf[CellOf(next)] < 0) next = p;
                // Blocked people lose their momentum instead of building up endless push.
                velocity[i] = Vector2.Lerp(velocity[i], (next - p) / dt, 0.5f);

                // Stuck = trying to get out but barely moving compared with walking pace.
                // (Waiting in a steward's orderly queue doesn't wear people down the same way.)
                bool trying = evacuating[i] && !inAttack && !orderly && desired != Vector2.zero;
                if (trying && (next - p).magnitude / dt < 0.25f * settings.walkSpeed) stuckTime[i] += dt;
                else stuckTime[i] = Mathf.Max(0f, stuckTime[i] - dt);
                position[i] = next;

                int nextCell = CellOf(next);
                var type = venue.cells[nextCell];
                if (type == CellType.Outside)
                {
                    state[i] = AgentState.Safe;
                    attackTime[i] = 0f;
                    int exit = NearestDoor(venue, next);
                    exitDoor[i] = exit;
                    if (exit >= 0) exitsByDoor[exit]++;
                    continue;
                }
                if (type == CellType.Fire)
                {
                    Injure(i);
                    InjuredByFire++;
                    continue;
                }
                float pr = pressure[nextCell];
                if (pr > settings.crushThreshold) damage[i] += (pr - settings.crushThreshold) * settings.injuryRate * dt;
                else damage[i] = Mathf.Max(0f, damage[i] - 0.1f * dt);
                if (damage[i] >= 1f)
                {
                    Injure(i);
                    InjuredByCrush++;
                }
            }

            UpdateCounts();
        }

        /// <summary>Head for the chosen door; on finding it shut, remember that and pick the next nearest.</summary>
        Vector2 DoorDirection(int i, int c, Vector2 p, FestivalVenue venue, float dt)
        {
            var doors = venue.doors;
            retargetTime[i] -= dt;
            int d = targetDoor[i];
            bool invalid = d < 0 || (doorsFoundShut[i] & (1 << d)) != 0 || !doors[d].field.Reachable(c);
            // Calm people reconsider now and then; panicked people have tunnel vision.
            if (invalid || (retargetTime[i] <= 0f && panic[i] < 0.8f))
            {
                d = targetDoor[i] = ChooseDoor(i, c, venue);
                retargetTime[i] = 2f;
            }

            for (int attempt = 0; attempt < 2 && d >= 0; attempt++)
            {
                var door = doors[d];
                if (door.IsOpen || door.field.distance[c] > settings.closedDoorSight) break;
                // Got there and it's shut: try another one.
                doorsFoundShut[i] |= 1 << d;
                panic[i] = Mathf.Min(1f, panic[i] + 0.08f);
                d = targetDoor[i] = ChooseDoor(i, c, venue);
            }

            if (d < 0)
            {
                // Every door seems shut or cut off: forget what we know and look again.
                doorsFoundShut[i] = 0;
                return velocity[i].sqrMagnitude > 0.01f ? velocity[i].normalized : Vector2.zero;
            }
            Vector2 step = doors[d].field.direction[c];
            return step == Vector2.zero ? Vector2.zero : (FestivalVenue.CellCenter(c) + step - p).normalized;
        }

        int ChooseDoor(int i, int c, FestivalVenue venue)
        {
            var doors = venue.doors;
            // A zone order wins while the door is open and reachable, and they're calm enough to listen.
            int ordered = orderedDoor[i];
            if (ordered >= 0 && panic[i] <= 0.8f && doors[ordered].IsOpen && doors[ordered].field.Reachable(c) &&
                (doorsFoundShut[i] & (1 << ordered)) == 0)
                return ordered;
            bool knowsDoors = informed[i];
            for (int pass = 0; pass < 2; pass++)
            {
                int best = -1;
                float bestCost = float.PositiveInfinity;
                for (int d = 0; d < doors.Count; d++)
                {
                    if ((doorsFoundShut[i] & (1 << d)) != 0 || !doors[d].field.Reachable(c)) continue;
                    // Informed people know which doors are open and avoid the queues.
                    if (knowsDoors && pass == 0 && !doors[d].IsOpen) continue;
                    float cost = doors[d].field.distance[c];
                    if (knowsDoors && d < doorCrowd.Length) cost += doorCrowd[d] * settings.doorCrowdWeight;
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        best = d;
                    }
                }
                if (best >= 0) return best;
            }
            return -1;
        }

        Vector2 ResolveWalls(FestivalVenue venue, Vector2 from, Vector2 to)
        {
            if (!venue.IsWalkable(CellOf(to)))
            {
                var slideX = new Vector2(to.x, from.y);
                var slideY = new Vector2(from.x, to.y);
                if (venue.IsWalkable(CellOf(slideX))) to = slideX;
                else if (venue.IsWalkable(CellOf(slideY))) to = slideY;
                else return from;
            }
            // Keep the body's radius out of blocked neighbouring cells.
            float r = settings.radius;
            int x = Mathf.FloorToInt(to.x), y = Mathf.FloorToInt(to.y);
            float fx = to.x - x, fy = to.y - y;
            if (fx < r && !venue.IsWalkableAt(x - 1, y)) to.x = x + r;
            else if (fx > 1f - r && !venue.IsWalkableAt(x + 1, y)) to.x = x + 1f - r;
            if (fy < r && !venue.IsWalkableAt(x, y - 1)) to.y = y + r;
            else if (fy > 1f - r && !venue.IsWalkableAt(x, y + 1)) to.y = y + 1f - r;
            return to;
        }

        /// <summary>Mosh pit: run round the pit's centre, keeping to about 60 % of its radius, at a jog.</summary>
        Vector2 MoshVelocity(int i, Vector2 p, float localDensity)
        {
            Vector2 from = p - moshCenter[i];
            float dist = from.magnitude;
            if (dist < 0.01f) from = new Vector2(1f, 0f);
            Vector2 radial = from / Mathf.Max(0.01f, dist);
            Vector2 tangent = new Vector2(-radial.y, radial.x);
            float ring = moshRadius[i] * 0.6f;
            Vector2 dir = (tangent - radial * Mathf.Clamp((dist - ring) / Mathf.Max(1f, ring), -1f, 1f)).normalized;
            return dir * (settings.walkSpeed * personalSpeed[i] * 1.7f);
        }

        /// <summary>The game hurts someone directly (fell at the gate, landed badly, trampled in a pit): counted as crushed.</summary>
        public void InjureByCrush(int i)
        {
            if (state[i] != AgentState.Active) return;
            surfer[i] = false;
            moshRadius[i] = 0f;
            Injure(i);
            InjuredByCrush++;
        }

        /// <summary>Show's over: everyone who can still walk out (not the drunk) starts heading for the exits.</summary>
        public void StartExodus()
        {
            for (int i = 0; i < count; i++)
            {
                if (state[i] != AgentState.Active || drunk[i]) continue;
                evacuating[i] = true;
                hurry[i] = 0f;
                moshRadius[i] = 0f;
                surfer[i] = false;
                dancing[i] = false;
            }
        }

        /// <summary>Close to the flames or in smoke: no time to stand and listen or queue patiently, get out first.</summary>
        bool InDanger(FestivalVenue venue, int cell) => venue.fireDistance[cell] < 3 || venue.smoke[cell] > settings.smokeNoticeLevel;

        void Injure(int i)
        {
            state[i] = AgentState.Injured;
            velocity[i] = Vector2.zero;
            attackTime[i] = 0f;
        }

        /// <summary>How many of the injured a medic reached and stabilised in time (see <see cref="Stabilize"/>).</summary>
        public int StabilizedCount { get; private set; }

        /// <summary>
        /// A medic reached someone badly hurt in time: they're taken off the injured count and counted as safe,
        /// right where they are. No-op if they're not currently injured (someone else already got to them, or
        /// they're not hurt at all).
        /// </summary>
        public void Stabilize(int i)
        {
            if (state[i] != AgentState.Injured) return;
            state[i] = AgentState.Safe;
            StabilizedCount++;
        }

        void UpdateCounts()
        {
            int active = 0, safe = 0, injured = 0, panicked = 0, leaving = 0, attacks = 0, intoxicated = 0, drunkInside = 0, coughing = 0;
            for (int i = 0; i < count; i++)
            {
                switch (state[i])
                {
                    case AgentState.Active:
                        active++;
                        if (panic[i] > 0.7f) panicked++;
                        if (evacuating[i]) leaving++;
                        if (attackTime[i] > 0f) attacks++;
                        if (smokeDose[i] >= settings.intoxicatedDose) intoxicated++;
                        if (gasDose[i] >= settings.coughDose) coughing++;
                        if (drunk[i]) drunkInside++;
                        break;
                    case AgentState.Safe: safe++; break;
                    default: injured++; break;
                }
            }
            ActiveCount = active;
            SafeCount = safe;
            InjuredCount = injured;
            PanickedCount = panicked;
            EvacuatingCount = leaving;
            PanicAttackCount = attacks;
            IntoxicatedCount = intoxicated;
            CoughingCount = coughing;
            DrunkInsideCount = drunkInside;
        }

        /// <summary>
        /// A lost child: follows its escort when it has one; otherwise runs from close flames or wanders up to 10 m from
        /// where it got lost, at a slow, aimless pace. Deterministic noise, like the drunk walk.
        /// </summary>
        Vector2 ChildVelocity(int i, int c, Vector2 p, FestivalVenue venue, bool incident, int fd, float localDensity)
        {
            if (escortedBy[i] >= 0)
            {
                Vector2 to = escortPoint[i] - p;
                float gap = to.magnitude;
                if (gap < 0.3f) return Vector2.zero;
                return to / gap * (escortSpeed[i] * (gap > 1.5f ? 1.3f : 1f));
            }
            Vector2 dir;
            float pace;
            if (incident && fd < settings.fleeDistance && venue.fleeDirection[c] != Vector2.zero)
            {
                dir = (FestivalVenue.CellCenter(c) + venue.fleeDirection[c] - p).normalized;
                pace = 1f;
            }
            else
            {
                float heading = SmoothNoise(i * 0.517f + 3.1f, simTime * 0.05f) * Mathf.PI * 4f;
                dir = new Vector2(Mathf.Cos(heading), Mathf.Sin(heading));
                Vector2 home = anchor[i] - p;
                if (home.sqrMagnitude > 100f) dir = Vector2.Lerp(dir, home.normalized, 0.7f).normalized;
                pace = 0.55f;
            }
            float slow = Mathf.Clamp(1.1f - 0.17f * localDensity, 0.12f, 1f);
            return dir * (settings.walkSpeed * personalSpeed[i] * pace * slow);
        }

        /// <summary>
        /// Drunk movement: run from flames that are close (within fleeDistance), otherwise wander around their spot at an
        /// amble. Always at drunkSpeed with a zig-zag on top. Deterministic noise (no rng), so it doesn't shift other runs.
        /// </summary>
        Vector2 DrunkVelocity(int i, int c, Vector2 p, FestivalVenue venue, bool incident, int fd, float localDensity)
        {
            if (escortedBy[i] >= 0)
            {
                // Being walked out: keep up with the escort (a little faster when falling behind, still when close).
                Vector2 to = escortPoint[i] - p;
                float gap = to.magnitude;
                if (gap < 0.3f) return Vector2.zero;
                return to / gap * (escortSpeed[i] * (gap > 1.5f ? 1.3f : 1f));
            }
            Vector2 dir;
            float pace;
            if (incident && fd < settings.fleeDistance && venue.fleeDirection[c] != Vector2.zero)
            {
                dir = (FestivalVenue.CellCenter(c) + venue.fleeDirection[c] - p).normalized;
                pace = 1f;
            }
            else
            {
                // Stagger about, drifting back when more than 6 m from where they started.
                float heading = SmoothNoise(i * 0.731f, simTime * 0.08f) * Mathf.PI * 4f;
                dir = new Vector2(Mathf.Cos(heading), Mathf.Sin(heading));
                Vector2 home = anchor[i] - p;
                if (home.sqrMagnitude > 36f) dir = Vector2.Lerp(dir, home.normalized, 0.7f).normalized;
                pace = 0.5f;
            }
            // Zig-zag: the direction swings ±35° a couple of times a second.
            float swing = 0.6f * Mathf.Sin(simTime * 2.3f + i * 1.7f);
            float cos = Mathf.Cos(swing), sin = Mathf.Sin(swing);
            dir = new Vector2(dir.x * cos - dir.y * sin, dir.x * sin + dir.y * cos);
            float slow = Mathf.Clamp(1.1f - 0.17f * localDensity, 0.12f, 1f);
            return dir * (settings.walkSpeed * personalSpeed[i] * settings.drunkSpeed * pace * slow);
        }

        /// <summary>
        /// Once there's an incident, stewards calm the people in their ring: panicked people stop and listen until they're
        /// calm, then get told which gates are open and leave in orderly, spaced-out queues, staying reassured for a while.
        /// Stewards also help people through panic attacks. Zone patrolmen use the same effect with
        /// <paramref name="radius"/> = <see cref="CrowdSettings.patrolRadius"/>; without it, <see cref="CrowdSettings.stewardRadius"/> is used.
        /// </summary>
        public void ApplyStewards(List<Vector2> stewards, float dt, bool incident, float radius = -1f)
        {
            float ringRadius = radius > 0f ? radius : settings.stewardRadius;
            foreach (var s in stewards)
            {
                foreach (int i in ActiveWithin(s, ringRadius))
                {
                    if (!incident || drunk[i]) continue; // drunk people don't listen
                    orderlyTime[i] = settings.orderlyMemory;
                    if (attackTime[i] > 0f)
                    {
                        attackTime[i] = Mathf.Max(0.01f, attackTime[i] - 1.5f * dt); // recover faster with help
                        continue;
                    }
                    // Calm them first: panicked people stop and listen while the steward talks them down...
                    panic[i] = Mathf.Max(0f, panic[i] - settings.stewardCalming * dt);
                    if (panic[i] > settings.calmedPanic)
                    {
                        listeningTime[i] = 0.25f;
                        continue;
                    }
                    // ...then, once calm, they're told which gates are open and walk out in an orderly way.
                    reassuredTime[i] = settings.calmedMemory;
                    Inform(i);
                }
            }
        }

        /// <summary>
        /// A megaphone officer tells everyone in earshot what happened: they all start leaving, most learn which doors
        /// are open, and clear information from the police steadies the most frightened a little.
        /// </summary>
        public int PoliceAnnouncement(Vector2 officer)
        {
            int newlyInformed = 0;
            foreach (int i in ActiveWithin(officer, settings.policeAnnounceRadius))
            {
                if (drunk[i]) continue; // drunk people don't listen
                evacuating[i] = true;
                if (!informed[i] && panic[i] < 0.8f && attackTime[i] <= 0f && rng.NextDouble() < settings.policeInformChance)
                {
                    Inform(i);
                    newlyInformed++;
                }
                panic[i] = panic[i] > 0.5f ? panic[i] - 0.1f : panic[i] + 0.05f;
            }
            return newlyInformed;
        }

        /// <summary>
        /// A zone patrolman orders everyone in <paramref name="region"/> out through the open door that best matches
        /// <paramref name="direction"/> (grid x, y = world x, z): score = cos(angle between the direction and the way from
        /// the region's post to the door) − walking distance × <see cref="CrowdSettings.orderDistanceWeight"/>.
        /// Everyone active in the region starts evacuating, is informed, and gets <see cref="orderedDoor"/> set.
        /// Returns the chosen door (index into venue.doors), or -1 when no open door can be reached (people are still
        /// informed and sent off, without a door order).
        /// </summary>
        public int OrderRegionEvacuation(int region, Vector2 direction, FestivalVenue venue)
        {
            int best = PickOrderDoor(region, direction, venue);
            for (int i = 0; i < count; i++)
            {
                if (state[i] != AgentState.Active || drunk[i] || venue.regionOf[CellOf(position[i])] != region) continue;
                Inform(i);
                orderedDoor[i] = best;
            }
            return best;
        }

        /// <summary>The door <see cref="OrderRegionEvacuation"/> would pick for this direction, without ordering anyone (for previews).</summary>
        public int PickOrderDoor(int region, Vector2 direction, FestivalVenue venue)
        {
            var post = venue.regions[region].post;
            int postCell = FestivalVenue.Index(post.x, post.y);
            Vector2 from = new Vector2(post.x + 0.5f, post.y + 0.5f);
            Vector2 dir = direction.sqrMagnitude > 1e-6f ? direction.normalized : Vector2.zero;
            int best = -1;
            float bestScore = float.NegativeInfinity;
            for (int d = 0; d < venue.doors.Count; d++)
            {
                var door = venue.doors[d];
                if (!door.IsOpen || !door.field.Reachable(postCell)) continue;
                Vector2 way = door.Center - from;
                float alignment = way.sqrMagnitude > 1e-6f ? Vector2.Dot(way.normalized, dir) : 1f;
                float score = alignment - door.field.distance[postCell] * settings.orderDistanceWeight;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = d;
                }
            }
            return best;
        }

        /// <summary>Active people currently standing in <paramref name="region"/>.</summary>
        public int CountInRegion(int region, FestivalVenue venue)
        {
            int n = 0;
            for (int i = 0; i < count; i++)
                if (state[i] == AgentState.Active && venue.regionOf[CellOf(position[i])] == region) n++;
            return n;
        }

        // ---------------------------------------------------------------- Escorts (driven by the game)

        /// <summary>Starts (unit ≥ 0) or ends (-1) an escort of drunk person <paramref name="i"/>.</summary>
        public void SetEscort(int i, int unit)
        {
            escortedBy[i] = unit;
            if (unit >= 0) escortPoint[i] = position[i];
        }

        /// <summary>Where the escorted person should walk to this step (1 m behind the unit), and how fast.</summary>
        public void SetEscortTarget(int i, Vector2 point, float speed)
        {
            escortPoint[i] = point;
            escortSpeed[i] = speed;
        }

        /// <summary>The escort reached <paramref name="door"/>: the person is taken out and is safe.</summary>
        public void EscortOut(int i, int door)
        {
            if (state[i] != AgentState.Active) return;
            state[i] = AgentState.Safe;
            attackTime[i] = 0f;
            escortedBy[i] = -1;
            exitDoor[i] = door;
            if (door >= 0) exitsByDoor[door]++;
            UpdateCounts();
        }

        /// <summary>The active drunk person nearest <paramref name="p"/> within <paramref name="maxDistance"/>, or -1.</summary>
        public int NearestDrunk(Vector2 p, float maxDistance)
        {
            int best = -1;
            float bestSq = maxDistance * maxDistance;
            for (int i = 0; i < count; i++)
            {
                if (!drunk[i] || state[i] != AgentState.Active) continue;
                float sq = (position[i] - p).sqrMagnitude;
                if (sq < bestSq)
                {
                    bestSq = sq;
                    best = i;
                }
            }
            return best;
        }

        /// <summary>
        /// The nearest active drunk person nobody is escorting yet, standing in <paramref name="region"/> (-1 = anywhere), or -1.
        /// </summary>
        public int NearestUnescortedDrunk(Vector2 p, int region, FestivalVenue venue)
        {
            int best = -1;
            float bestSq = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                if (!drunk[i] || state[i] != AgentState.Active || escortedBy[i] >= 0) continue;
                if (region >= 0 && venue.regionOf[CellOf(position[i])] != region) continue;
                float sq = (position[i] - p).sqrMagnitude;
                if (sq < bestSq)
                {
                    bestSq = sq;
                    best = i;
                }
            }
            return best;
        }

        /// <summary>Active drunk people standing in <paramref name="region"/> that nobody is escorting yet.</summary>
        public int UnescortedDrunksInRegion(int region, FestivalVenue venue)
        {
            int n = 0;
            for (int i = 0; i < count; i++)
                if (drunk[i] && state[i] == AgentState.Active && escortedBy[i] < 0 && venue.regionOf[CellOf(position[i])] == region) n++;
            return n;
        }

        static int NearestDoor(FestivalVenue venue, Vector2 p)
        {
            int best = -1;
            float bestSq = float.MaxValue;
            for (int d = 0; d < venue.doors.Count; d++)
            {
                float sq = (venue.doors[d].Center - p).sqrMagnitude;
                if (sq < bestSq)
                {
                    bestSq = sq;
                    best = d;
                }
            }
            return best;
        }

        void Inform(int i)
        {
            if (drunk[i]) return;
            informed[i] = true;
            evacuating[i] = true;
            doorsFoundShut[i] &= ~openDoorMask; // they're told which doors are open now
            retargetTime[i] = 0f;
        }

        /// <summary>Active people within <paramref name="radius"/>, from the spatial hash built by the last step.</summary>
        List<int> ActiveWithin(Vector2 center, float radius)
        {
            nearby.Clear();
            float rSq = radius * radius;
            int minX = Mathf.Max(0, Mathf.FloorToInt(center.x - radius)), maxX = Mathf.Min(W - 1, Mathf.FloorToInt(center.x + radius));
            int minY = Mathf.Max(0, Mathf.FloorToInt(center.y - radius)), maxY = Mathf.Min(H - 1, Mathf.FloorToInt(center.y + radius));
            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    int c = y * W + x, end = cellStart[c] + cellCount[c];
                    for (int k = cellStart[c]; k < end; k++)
                    {
                        int i = sorted[k];
                        if (state[i] == AgentState.Active && (position[i] - center).sqrMagnitude <= rSq) nearby.Add(i);
                    }
                }
            }
            return nearby;
        }

        /// <summary>Injures everyone (still inside and not hurt yet) standing in one of <paramref name="cells"/>. Returns how many.</summary>
        public int CrushUnder(ICollection<int> cells)
        {
            int crushed = 0;
            for (int i = 0; i < count; i++)
            {
                if (state[i] != AgentState.Active || !cells.Contains(CellOf(position[i]))) continue;
                Injure(i);
                InjuredByCollapse++;
                crushed++;
            }
            UpdateCounts();
            return crushed;
        }

        /// <summary>
        /// A crash nearby: everyone within <paramref name="radius"/> of <paramref name="center"/> gets a fright of
        /// <see cref="ShockFear"/> (fading over <see cref="ShockDuration"/> s) and starts heading out (drunk people
        /// only get the fright). Returns how many were shaken.
        /// </summary>
        public int Shock(Vector2 center, float radius)
        {
            int shaken = 0;
            float radiusSq = radius * radius;
            for (int i = 0; i < count; i++)
            {
                if (state[i] != AgentState.Active || (position[i] - center).sqrMagnitude > radiusSq) continue;
                shock[i] = Mathf.Max(shock[i], ShockFear);
                if (!drunk[i]) evacuating[i] = true;
                shaken++;
            }
            return shaken;
        }

        /// <summary>Moves everybody standing in <paramref name="cell"/> to a free neighbouring cell (a barrier or gate closed on them).</summary>
        public void Evict(int cell, FestivalVenue venue)
        {
            int cx = cell % W, cy = cell / W;
            for (int i = 0; i < count; i++)
            {
                if (state[i] == AgentState.Safe || CellOf(position[i]) != cell) continue;
                for (int k = 0; k < DX.Length; k++)
                {
                    int nx = cx + DX[k], ny = cy + DY[k];
                    if (!venue.IsWalkableAt(nx, ny)) continue;
                    position[i] = new Vector2(nx + 0.5f + Mathf.Cos(i) * 0.3f, ny + 0.5f + Mathf.Sin(i) * 0.3f);
                    break;
                }
            }
        }

        /// <summary>Display bucket: 0 calm, 1 informed, 2 alarmed, 3 panicking, 4 injured, 5 panic attack, 6 intoxicated by smoke or gas, -1 safe (not shown).</summary>
        public int DisplayState(int i)
        {
            if (state[i] == AgentState.Safe) return -1;
            if (state[i] == AgentState.Injured) return 4;
            if (attackTime[i] > 0f) return 5;
            if (smokeDose[i] >= settings.intoxicatedDose || gasDose[i] >= settings.intoxicatedDose) return 6;
            if (drunk[i]) return 7;
            float pv = panic[i];
            return pv > 0.7f ? 3 : pv > 0.3f ? 2 : informed[i] && evacuating[i] ? 1 : 0;
        }

        /// <summary>
        /// Walking distance (door field, metres) from the sober person still inside who is closest to an open exit to
        /// that exit. Infinity when nobody sober is inside or no open exit can be reached.
        /// </summary>
        public float ClosestSoberToExit(FestivalVenue venue)
        {
            float best = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                if (state[i] != AgentState.Active || drunk[i]) continue;
                int c = CellOf(position[i]);
                foreach (var door in venue.doors)
                    if (door.IsOpen && door.field.distance[c] < best) best = door.field.distance[c];
            }
            return best;
        }

        /// <summary>
        /// Smooth 2D value noise in [0, 1] (stand-in for Mathf.PerlinNoise, which is native and fails outside Unity, so
        /// the headless runners could never step drunk people). Deterministic, no rng.
        /// </summary>
        public static float SmoothNoise(float x, float y)
        {
            int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y);
            float tx = x - xi, ty = y - yi;
            tx = tx * tx * (3f - 2f * tx);
            ty = ty * ty * (3f - 2f * ty);
            float a = Hash01(xi, yi), b = Hash01(xi + 1, yi), c = Hash01(xi, yi + 1), d = Hash01(xi + 1, yi + 1);
            float bottom = a + (b - a) * tx, top = c + (d - c) * tx;
            return bottom + (top - bottom) * ty;
        }

        static float Hash01(int x, int y)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263);
                h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xFFFFFF) / (float)0xFFFFFF;
            }
        }
    }

    /// <summary>
    /// Decides when an evacuation has stalled (everyone left is trying to get out, but nothing is happening). Progress
    /// is someone reaching safety, or the sober person closest to an open exit getting at least 1 m closer. The old rule
    /// only counted exits, so stragglers on a long walk (15 people walking 45 m along the stadium fence, say) were cut
    /// off after 20 s and counted as "still inside". Shared by the game and the headless runners.
    /// </summary>
    public sealed class EvacuationProgress
    {
        public const float StallTime = 20f;
        const float CheckInterval = 0.5f, MinGain = 1f;
        int lastSafe = -1;
        float closest = float.PositiveInfinity, checkTimer;

        /// <summary>Time (on the caller's clock) of the last progress.</summary>
        public float LastProgress { get; private set; }

        public void Reset(float time)
        {
            lastSafe = -1;
            closest = float.PositiveInfinity;
            checkTimer = 0f;
            LastProgress = time;
        }

        public void Update(float time, float dt, CrowdSimulation sim, FestivalVenue venue)
        {
            if (sim.SafeCount != lastSafe)
            {
                lastSafe = sim.SafeCount;
                LastProgress = time;
                closest = float.PositiveInfinity;
            }
            checkTimer -= dt;
            if (checkTimer > 0f) return;
            checkTimer = CheckInterval;
            float d = sim.ClosestSoberToExit(venue);
            if (d < closest - MinGain)
            {
                closest = d;
                LastProgress = time;
            }
        }

        /// <summary>Everyone sober still inside is evacuating, and there's been no progress for <see cref="StallTime"/>.</summary>
        public bool Stalled(float time, CrowdSimulation sim) =>
            sim.SoberActiveCount > 0 && sim.EvacuatingCount == sim.SoberActiveCount && time - LastProgress > StallTime;
    }
}