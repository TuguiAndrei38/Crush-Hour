using System;
using System.Collections.Generic;
using UnityEngine;

namespace CrushHour
{
    public enum CellType : byte { Open, Wall, Obstacle, Barrier, Gate, Outside, Fire }

    public class Gate
    {
        public string name;
        public RectInt rect;
        public bool open;      // what the player asked for
        public float progress; // 0 = closed, 1 = fully open
        public bool Passable => progress >= 1f;
    }

    /// <summary>A way out through the fence: an entrance (always open) or an emergency gate.</summary>
    public class Door
    {
        public string name;
        public RectInt rect;
        public Gate gate; // null for entrances
        public FlowField field;
        public bool dirty = true;
        /// <summary>Inside cells right in front of the door, where people find out it's shut.</summary>
        public readonly List<int> approach = new();
        /// <summary>Safe-zone cells right behind the door.</summary>
        public readonly List<int> beyond = new();
        /// <summary>Something is in the way (a truck, fallen scaffolding): nobody gets through until staff clear it.</summary>
        public bool blocked;
        /// <summary>What's blocking it ("Delivery truck"), for messages.</summary>
        public string blockReason;
        /// <summary>0-1 while staff are clearing the block.</summary>
        public float clearProgress;
        /// <summary>Has been blocked at some point this round (people near it then watch whether it's open again).</summary>
        public bool everBlocked;

        public bool IsOpen => !blocked && (gate == null || gate.Passable);
        public Vector2 Center => rect.center;
        public int Width => Mathf.Max(rect.width, rect.height);
    }

    public class Landmark
    {
        public string name;
        public RectInt rect;
        public Color color;
        public float height;
        public bool solid;
    }

    /// <summary>
    /// A named zone of the festival grounds (food court, stage front, toilets...). Every cell inside the fence belongs
    /// to exactly one region (<see cref="FestivalVenue.regionOf"/>). Used for orders and labels; it doesn't change
    /// how people move.
    /// </summary>
    public class Region
    {
        public string name;
        /// <summary>1-based zone number: the same on the minimap, the CAM numbers, the radio and the board.</summary>
        public int number;
        /// <summary>"Z3": the zone's radio code.</summary>
        public string Code => $"Z{number}";
        /// <summary>"Z3 West Stand".</summary>
        public string Label => $"Z{number} {name}";
        /// <summary>Walkable cell near the middle of the region: where its patrol stands.</summary>
        public Vector2Int post;
        public Color color;
        /// <summary>The area the region was grown from (landmark expanded by a few metres, clipped to the fence).</summary>
        public RectInt area;
        public Vector2 Center => area.center;
    }

    public class FlowField
    {
        public readonly float[] distance;
        public readonly Vector2[] direction;
        public FlowField(int size) { distance = new float[size]; direction = new Vector2[size]; }
        public bool Reachable(int cell) => !float.IsPositiveInfinity(distance[cell]);
    }

    /// <summary>
    /// Grid model of the festival grounds (1 cell = 1 m²): layout, doors, fire, and the route fields people follow.
    /// Everything outside the fence is the safe zone.
    /// </summary>
    public partial class FestivalVenue
    {
        public const int Width = 104, Height = 76, CellCount = Width * Height;
        public const int MaxFireDistance = 32;
        const int FenceLeft = 3, FenceRight = Width - 4, FenceBottom = 3, FenceTop = Height - 4;
        const float GateOpenTime = 2.5f, GateCloseTime = 1.5f, FireSpreadInterval = 0.8f;

        static readonly int[] DX = { 1, -1, 0, 0, 1, 1, -1, -1 };
        static readonly int[] DY = { 0, 0, 1, -1, 1, -1, 1, -1 };
        static readonly float[] StepLength = { 1f, 1f, 1f, 1f, 1.4142f, 1.4142f, 1.4142f, 1.4142f };

        public readonly CellType[] cells = new CellType[CellCount];
        public readonly sbyte[] gateOf = new sbyte[CellCount];
        public readonly bool[] flammable = new bool[CellCount];
        public readonly float[] blockHeight = new float[CellCount];
        public readonly int[] fireDistance = new int[CellCount];
        /// <summary>Per cell: the step that gets you further from the fire (zero when there's no fire nearby).</summary>
        public readonly Vector2[] fleeDirection = new Vector2[CellCount];
        public readonly bool[] seesOpenGate = new bool[CellCount];
        /// <summary>Door cells of blocked doors: not walkable, whatever their type.</summary>
        public readonly bool[] blockedDoorCell = new bool[CellCount];
        public readonly List<Gate> gates = new();
        public readonly List<Door> doors = new();
        public readonly List<Landmark> landmarks = new();
        /// <summary>The two Light Tower landmarks (west at 30,46 and east at 72,46), which can collapse.</summary>
        public readonly List<Landmark> lightTowers = new();
        /// <summary>Where an incident can start, and the region it's in.</summary>
        public readonly List<(string name, Vector2Int cell, int region)> fireSites = new();
        public readonly List<Region> regions = new();
        /// <summary>Region index per cell: -1 outside the fence and on the fence line, otherwise an index into <see cref="regions"/>.</summary>
        public readonly sbyte[] regionOf = new sbyte[CellCount];
        public readonly List<(RectInt rect, float weight, bool stageFacing)> crowdZones = new();
        public readonly List<int> fireCells = new();
        /// <summary>
        /// Smoke concentration per cell (0-1): 1 in the flames, carried downwind (towards +x, a little +y, matching
        /// the drift of the smoke visuals), thinning out sideways and upwind, lingering where it has been.
        /// </summary>
        public readonly float[] smoke = new float[CellCount];
        readonly float[] smokeNext = new float[CellCount];
        /// <summary>
        /// Gas concentration per cell (0-1): 1 at a leak, spreading like the smoke but slower (one cell per
        /// <see cref="GasSpreadInterval"/> s) and with no wind (×<see cref="GasSpreadFactor"/> per cell in every
        /// direction), lingering, thinning out once the leak stops. Not shown until someone notices it.
        /// </summary>
        public readonly float[] gas = new float[CellCount];
        readonly float[] gasNext = new float[CellCount];
        /// <summary>Cells leaking gas right now (kept at 1).</summary>
        public readonly List<int> gasSources = new();
        public const float GasSpreadInterval = 0.5f, GasSpreadFactor = 0.9f, GasLinger = 0.995f;
        float gasTimer;
        /// <summary>Any gas in the air (or leaking).</summary>
        public bool HasGas { get; private set; }
        float smokeTimer;
        /// <summary>Spot fires started by embers so far, and the cell of the latest one.</summary>
        public int SpotFires { get; private set; }
        public int LastSpotFireCell { get; private set; } = -1;

        readonly MinHeap heap = new(CellCount * 2);
        readonly int[] queue = new int[CellCount];
        readonly int[] parent = new int[CellCount];
        readonly bool[] isSource = new bool[CellCount];
        float fireTimer;

        public readonly VenueMap map;

        public FestivalVenue(VenueMap map = VenueMap.SummerFestival)
        {
            this.map = map;
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int i = Index(x, y);
                    bool outside = x < FenceLeft || x > FenceRight || y < FenceBottom || y > FenceTop;
                    bool fence = !outside && (x == FenceLeft || x == FenceRight || y == FenceBottom || y == FenceTop);
                    cells[i] = outside ? CellType.Outside : fence ? CellType.Wall : CellType.Open;
                    blockHeight[i] = fence ? 1.2f : 0f;
                    gateOf[i] = -1;
                    fireDistance[i] = MaxFireDistance;
                }
            }

            switch (map)
            {
                case VenueMap.CityStadium: BuildStadium(); break;
                case VenueMap.MetroConcourse: BuildMetro(); break;
                case VenueMap.DerbyStadium: BuildDerbyStadium(); break;
                default: BuildFestival(); break;
            }

            foreach (var door in doors)
            {
                door.field = new FlowField(CellCount);
                foreach (var p in door.rect.allPositionsWithin)
                {
                    for (int k = 0; k < 4; k++)
                    {
                        int x = p.x + DX[k], y = p.y + DY[k];
                        if (!InBounds(x, y) || door.rect.Contains(new Vector2Int(x, y))) continue;
                        int n = Index(x, y);
                        if (cells[n] == CellType.Outside) door.beyond.Add(n);
                        else if (cells[n] == CellType.Open) door.approach.Add(n);
                    }
                }
            }
            UpdateDoorFields(doors.Count);
        }

        // Keep the original festival layout intact for existing simulation baselines.
        void BuildFestival()
        {
            // Entrances: always open, narrow like ticket lanes.
            AddEntrance("Main Entrance", new RectInt(50, 3, 4, 1));
            AddEntrance("West Entrance", new RectInt(3, 23, 1, 2));

            // Emergency gates: wider, but closed until the player opens them.
            AddGate("East Gate A", new RectInt(100, 47, 1, 5));
            AddGate("East Gate B", new RectInt(100, 16, 1, 5));
            AddGate("North Gate", new RectInt(14, 72, 5, 1));
            AddGate("Backstage Gate", new RectInt(84, 72, 5, 1));
            AddGate("West Gate", new RectInt(3, 52, 1, 5));
            AddGate("South Gate", new RectInt(80, 3, 5, 1));

            AddBlock("Main Stage", new RectInt(36, 63, 32, 9), new Color(0.22f, 0.2f, 0.3f), 3f, true);
            AddBlock("Sound Desk", new RectInt(49, 40, 6, 4), new Color(0.15f, 0.15f, 0.17f), 2.5f, false);
            AddBlock("Light Tower", new RectInt(30, 46, 2, 2), new Color(0.2f, 0.2f, 0.22f), 6f, false);
            AddBlock("Light Tower", new RectInt(72, 46, 2, 2), new Color(0.2f, 0.2f, 0.22f), 6f, false);
            lightTowers.AddRange(landmarks.FindAll(l => l.name == "Light Tower"));
            var stall = new Color(0.65f, 0.42f, 0.22f);
            foreach (int sx in new[] { 10, 17, 24 })
            {
                AddBlock("Food Court", new RectInt(sx, 9, 4, 3), stall, 2f, true);
                AddBlock("Food Court", new RectInt(sx, 17, 4, 3), stall, 2f, true);
            }
            AddBlock("Bar Tent", new RectInt(82, 30, 11, 7), new Color(0.2f, 0.45f, 0.5f), 2.5f, true);
            AddBlock("Toilets", new RectInt(86, 8, 8, 4), new Color(0.25f, 0.35f, 0.7f), 2.2f, false);
            AddBlock("Merch Tent", new RectInt(64, 10, 8, 5), new Color(0.5f, 0.3f, 0.55f), 2.2f, true);
            AddBlock("Dance Tent", new RectInt(7, 34, 9, 10), new Color(0.55f, 0.2f, 0.45f), 3f, true);
            AddBlock("Generator", new RectInt(93, 58, 3, 3), new Color(0.6f, 0.55f, 0.2f), 1.8f, true);

            // Regions: each landmark grown by RegionMargin metres. The stage region also covers the crowd in front of it.
            AddRegion("Food Court", Grow(Union("Food Court"), RegionMargin), new Color(0.95f, 0.6f, 0.2f));
            AddRegion("Drinks", Grow(Union("Bar Tent"), RegionMargin), new Color(0.25f, 0.8f, 0.85f));
            AddRegion("Toilets", Grow(Union("Toilets"), RegionMargin), new Color(0.4f, 0.55f, 1f));
            AddRegion("Merch", Grow(Union("Merch Tent"), RegionMargin), new Color(0.8f, 0.45f, 0.9f));
            AddRegion("Dance Tent", Grow(Union("Dance Tent"), RegionMargin), new Color(1f, 0.4f, 0.7f));
            AddRegion("Main Stage", Enclose(Grow(Union("Main Stage"), RegionMargin), new RectInt(22, 46, 60, 17)), new Color(1f, 0.9f, 0.3f));
            AddRegion("Backstage", Grow(Union("Generator"), RegionMargin), new Color(0.7f, 0.75f, 0.35f));
            AddRegion("Main Entrance", Grow(Union("Main Entrance"), RegionMargin), new Color(0.5f, 0.95f, 0.5f));
            AddRegion("West Entrance", Grow(Union("West Entrance"), RegionMargin), new Color(0.35f, 0.85f, 0.55f));
            AssignRegions();

            // Where an incident can start: an open cell next to something that burns.
            AddFireSite("the Food Court", new Vector2Int(21, 18));
            AddFireSite("the Bar Tent", new Vector2Int(81, 33));
            AddFireSite("the Generator", new Vector2Int(92, 59));
            AddFireSite("Stage Left", new Vector2Int(35, 64));
            AddFireSite("the Dance Tent", new Vector2Int(16, 39));
            AddFireSite("the Merch Tent", new Vector2Int(68, 15));

            crowdZones.Add((new RectInt(22, 46, 60, 17), 0.62f, true)); // in front of the stage
            crowdZones.Add((new RectInt(8, 6, 24, 18), 0.12f, false));  // food court
            crowdZones.Add((new RectInt(74, 24, 24, 18), 0.1f, false));  // bar
            crowdZones.Add((new RectInt(4, 4, 96, 68), 0.16f, false));   // anywhere
        }

        void BuildStadium()
        {
            AddEntrance("Main Turnstiles", new RectInt(48, 3, 8, 1));
            AddEntrance("West Turnstiles", new RectInt(3, 34, 1, 4));
            AddGate("Northwest Exit", new RectInt(20, 72, 6, 1));
            AddGate("Northeast Exit", new RectInt(78, 72, 6, 1));
            AddGate("East Stand Exit", new RectInt(100, 36, 1, 6));
            AddGate("West Stand Exit", new RectInt(3, 53, 1, 6));
            AddGate("Southwest Exit", new RectInt(19, 3, 6, 1));
            AddGate("Southeast Exit", new RectInt(79, 3, 6, 1));

            // A fenced-off playing field, surrounded by four stands and a continuous concourse.
            AddBlock("Playing Field", new RectInt(30, 26, 44, 24), new Color(0.2f, 0.48f, 0.27f), 0.18f, false);
            var seats = new Color(0.24f, 0.39f, 0.68f);
            foreach (int x in new[] { 22, 56 })
            {
                AddBlock("North Stand", new RectInt(x, 58, 26, 3), seats, 2f, false);
                AddBlock("North Stand", new RectInt(x, 64, 26, 3), seats * 0.88f, 3f, false);
                AddBlock("South Stand", new RectInt(x, 15, 26, 3), seats, 2f, false);
                AddBlock("South Stand", new RectInt(x, 9, 26, 3), seats * 0.88f, 3f, false);
            }
            foreach (int y in new[] { 24, 42 })
            {
                AddBlock("West Stand", new RectInt(16, y, 3, 10), seats, 2.5f, false);
                AddBlock("West Stand", new RectInt(10, y, 3, 10), seats * 0.88f, 3.5f, false);
                AddBlock("East Stand", new RectInt(85, y, 3, 10), seats, 2.5f, false);
                AddBlock("East Stand", new RectInt(91, y, 3, 10), seats * 0.88f, 3.5f, false);
            }
            AddBlock("Food Court", new RectInt(7, 8, 9, 5), new Color(0.72f, 0.44f, 0.2f), 2f, true);
            AddBlock("Club Bar", new RectInt(87, 59, 9, 6), new Color(0.2f, 0.52f, 0.58f), 2.5f, true);
            AddBlock("Generator", new RectInt(8, 62, 4, 4), new Color(0.64f, 0.6f, 0.25f), 1.8f, true);
            AddBlock("First Aid", new RectInt(88, 9, 7, 5), new Color(0.8f, 0.83f, 0.85f), 2.2f, false);
            AddBlock("Light Tower", new RectInt(25, 52, 2, 2), new Color(0.2f, 0.22f, 0.26f), 7f, false);
            AddBlock("Light Tower", new RectInt(78, 22, 2, 2), new Color(0.2f, 0.22f, 0.26f), 7f, false);
            lightTowers.AddRange(landmarks.FindAll(l => l.name == "Light Tower"));

            AddRegion("North Stand", new RectInt(20, 52, 64, 19), new Color(0.45f, 0.65f, 1f));
            AddRegion("South Stand", new RectInt(20, 5, 64, 19), new Color(0.4f, 0.8f, 1f));
            AddRegion("West Stand", new RectInt(5, 21, 24, 34), new Color(0.7f, 0.55f, 1f));
            AddRegion("East Stand", new RectInt(75, 21, 24, 34), new Color(0.95f, 0.5f, 0.65f));
            AddRegion("Concessions", new RectInt(5, 5, 15, 16), new Color(1f, 0.68f, 0.3f));
            AddRegion("Drinks", new RectInt(84, 54, 15, 17), new Color(0.25f, 0.8f, 0.85f));
            AddRegion("Power Compound", new RectInt(5, 55, 15, 16), new Color(0.8f, 0.8f, 0.4f));
            AddRegion("Medical", new RectInt(84, 5, 15, 16), new Color(0.6f, 0.95f, 0.65f));
            AddRegion("Main Turnstiles", new RectInt(40, 4, 24, 9), new Color(0.5f, 0.95f, 0.5f));
            AssignRegions();

            AddFireSite("the Food Court", new Vector2Int(16, 10));
            AddFireSite("the Generator", new Vector2Int(12, 63));
            AddFireSite("the Club Bar", new Vector2Int(86, 62));
            AddFireSite("the North Stand", new Vector2Int(34, 57));
            AddFireSite("the South Stand", new Vector2Int(69, 18));
            AddFireSite("the East Stand", new Vector2Int(84, 46));

            crowdZones.Add((new RectInt(21, 51, 63, 17), 0.26f, false));
            crowdZones.Add((new RectInt(21, 8, 63, 17), 0.26f, false));
            crowdZones.Add((new RectInt(7, 23, 22, 30), 0.2f, false));
            crowdZones.Add((new RectInt(75, 23, 22, 30), 0.2f, false));
            crowdZones.Add((new RectInt(4, 4, 96, 68), 0.08f, false));
        }

        void BuildMetro()
        {
            AddEntrance("Ticket Hall Exit", new RectInt(47, 3, 8, 1));
            AddEntrance("West Street Exit", new RectInt(3, 18, 1, 4));
            AddGate("North Stairs A", new RectInt(23, 72, 6, 1));
            AddGate("North Stairs B", new RectInt(75, 72, 6, 1));
            AddGate("East Platform Exit", new RectInt(100, 37, 1, 6));
            AddGate("East Ticket Exit", new RectInt(100, 15, 1, 5));
            AddGate("West Platform Exit", new RectInt(3, 52, 1, 6));
            AddGate("South Service Exit", new RectInt(79, 3, 6, 1));

            // Two trackbeds divide the station into long platforms. Three broad footbridges cross both tracks.
            var trackColor = new Color(0.2f, 0.22f, 0.26f);
            foreach (int y in new[] { 28, 44 })
            {
                foreach (var span in new[] { (x: 10, width: 18), (x: 34, width: 16), (x: 56, width: 20), (x: 82, width: 12) })
                    AddBlock("Trackbed", new RectInt(span.x, y, span.width, 5), trackColor, 0.25f, false);
            }
            AddBlock("Metro Train", new RectInt(35, 29, 14, 3), new Color(0.65f, 0.7f, 0.76f), 2.7f, false);
            AddBlock("Metro Train", new RectInt(57, 45, 18, 3), new Color(0.65f, 0.7f, 0.76f), 2.7f, false);
            AddBlock("Ticket Machines", new RectInt(21, 11, 13, 2), new Color(0.25f, 0.5f, 0.72f), 1.7f, false);
            AddBlock("Ticket Machines", new RectInt(66, 11, 13, 2), new Color(0.25f, 0.5f, 0.72f), 1.7f, false);
            AddBlock("Food Court", new RectInt(10, 60, 12, 6), new Color(0.7f, 0.44f, 0.25f), 2.5f, true);
            AddBlock("Station Cafe", new RectInt(82, 58, 12, 6), new Color(0.28f, 0.55f, 0.58f), 2.5f, true);
            AddBlock("Control Room", new RectInt(41, 62, 14, 6), new Color(0.37f, 0.43f, 0.56f), 3f, true);
            AddBlock("Generator", new RectInt(66, 63, 5, 5), new Color(0.62f, 0.57f, 0.25f), 2f, true);
            AddBlock("Newsstand", new RectInt(85, 18, 8, 5), new Color(0.68f, 0.32f, 0.38f), 2.3f, true);
            AddBlock("Light Tower", new RectInt(38, 38, 2, 2), new Color(0.26f, 0.28f, 0.32f), 5f, false);
            AddBlock("Light Tower", new RectInt(65, 53, 2, 2), new Color(0.26f, 0.28f, 0.32f), 5f, false);
            lightTowers.AddRange(landmarks.FindAll(l => l.name == "Light Tower"));

            AddRegion("Ticket Hall", new RectInt(34, 4, 31, 22), new Color(0.5f, 0.8f, 1f));
            AddRegion("West Concourse", new RectInt(4, 4, 30, 23), new Color(0.6f, 0.65f, 1f));
            AddRegion("East Concourse", new RectInt(65, 4, 35, 23), new Color(0.95f, 0.6f, 0.5f));
            AddRegion("Central Platform", new RectInt(10, 33, 84, 11), new Color(1f, 0.85f, 0.35f));
            AddRegion("North Platform", new RectInt(25, 49, 55, 12), new Color(0.6f, 0.95f, 0.6f));
            AddRegion("Food Hall", new RectInt(4, 49, 21, 22), new Color(1f, 0.65f, 0.3f));
            AddRegion("Drinks", new RectInt(80, 49, 20, 22), new Color(0.25f, 0.8f, 0.85f));
            AddRegion("Station Control", new RectInt(35, 61, 25, 10), new Color(0.75f, 0.55f, 1f));
            AddRegion("Power Room", new RectInt(60, 61, 20, 10), new Color(0.8f, 0.8f, 0.4f));
            AssignRegions();

            AddFireSite("the Food Court", new Vector2Int(16, 59));
            AddFireSite("the Generator", new Vector2Int(65, 65));
            AddFireSite("the Station Cafe", new Vector2Int(81, 60));
            AddFireSite("the Control Room", new Vector2Int(48, 61));
            AddFireSite("the Newsstand", new Vector2Int(84, 20));
            AddFireSite("the Ticket Hall", new Vector2Int(28, 13));

            crowdZones.Add((new RectInt(10, 33, 84, 11), 0.38f, false));
            crowdZones.Add((new RectInt(10, 49, 84, 10), 0.3f, false));
            crowdZones.Add((new RectInt(16, 14, 68, 13), 0.24f, false));
            crowdZones.Add((new RectInt(4, 4, 96, 68), 0.08f, false));
        }

        void AddEntrance(string name, RectInt rect)
        {
            foreach (var p in rect.allPositionsWithin)
            {
                cells[Index(p.x, p.y)] = CellType.Open;
                blockHeight[Index(p.x, p.y)] = 0f;
            }
            landmarks.Add(new Landmark { name = name, rect = rect, solid = false });
            doors.Add(new Door { name = name, rect = rect });
        }

        void AddGate(string name, RectInt rect)
        {
            foreach (var p in rect.allPositionsWithin)
            {
                cells[Index(p.x, p.y)] = CellType.Gate;
                gateOf[Index(p.x, p.y)] = (sbyte)gates.Count;
            }
            var gate = new Gate { name = name, rect = rect };
            gates.Add(gate);
            doors.Add(new Door { name = name, rect = rect, gate = gate });
        }

        void AddBlock(string name, RectInt rect, Color color, float height, bool burns)
        {
            foreach (var p in rect.allPositionsWithin)
            {
                int i = Index(p.x, p.y);
                cells[i] = CellType.Obstacle;
                flammable[i] = burns;
                blockHeight[i] = height;
            }
            landmarks.Add(new Landmark { name = name, rect = rect, color = color, height = height, solid = true });
        }

        // ---------------------------------------------------------------- Regions

        const int RegionMargin = 5;

        /// <summary>Bounding rectangle of every landmark called <paramref name="landmark"/>.</summary>
        RectInt Union(string landmark)
        {
            RectInt? result = null;
            foreach (var l in landmarks)
                if (l.name == landmark) result = result is RectInt r ? Enclose(r, l.rect) : l.rect;
            if (result == null) throw new ArgumentException($"No landmark called {landmark}");
            return result.Value;
        }

        static RectInt Enclose(RectInt a, RectInt b)
        {
            int xMin = Mathf.Min(a.xMin, b.xMin), yMin = Mathf.Min(a.yMin, b.yMin);
            return new RectInt(xMin, yMin, Mathf.Max(a.xMax, b.xMax) - xMin, Mathf.Max(a.yMax, b.yMax) - yMin);
        }

        /// <summary>Grows a rectangle by <paramref name="margin"/> on every side, clipped to the inside of the fence.</summary>
        static RectInt Grow(RectInt r, int margin)
        {
            int xMin = Mathf.Max(FenceLeft + 1, r.xMin - margin), yMin = Mathf.Max(FenceBottom + 1, r.yMin - margin);
            int xMax = Mathf.Min(FenceRight, r.xMax + margin), yMax = Mathf.Min(FenceTop, r.yMax + margin);
            return new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
        }

        /// <summary>
        /// One colour per zone number, the same on every map and everywhere in the game (minimap, radio, CAM captions,
        /// board buttons, patrol caps, the zone borders on the ground). Nine hues far apart so no two zones look alike.
        /// </summary>
        public static readonly Color[] ZonePalette =
        {
            new(1.00f, 0.32f, 0.32f),   // Z1 red
            new(1.00f, 0.62f, 0.11f),   // Z2 orange
            new(1.00f, 0.87f, 0.20f),   // Z3 yellow
            new(0.48f, 0.84f, 0.24f),   // Z4 lime
            new(0.15f, 0.77f, 0.63f),   // Z5 teal
            new(0.25f, 0.77f, 1.00f),   // Z6 sky
            new(0.31f, 0.43f, 1.00f),   // Z7 blue
            new(0.67f, 0.40f, 1.00f),   // Z8 purple
            new(1.00f, 0.40f, 0.77f),   // Z9 pink
        };

        /// <param name="color">Ignored: zones are coloured by number (<see cref="ZonePalette"/>).</param>
        void AddRegion(string name, RectInt area, Color color)
        {
            int n = regions.Count;
            regions.Add(new Region { name = name, number = n + 1, area = area, color = ZonePalette[n % ZonePalette.Length] });
        }

        /// <summary>
        /// Gives every cell inside the fence a region. A cell inside one region's area belongs to it; a cell inside
        /// several areas, or none, goes to the region whose centre is nearest.
        /// </summary>
        void AssignRegions()
        {
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int i = Index(x, y);
                    bool inside = x > FenceLeft && x < FenceRight && y > FenceBottom && y < FenceTop;
                    if (!inside)
                    {
                        regionOf[i] = -1;
                        continue;
                    }
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    int best = -1, covering = 0;
                    float bestSq = float.MaxValue;
                    for (int r = 0; r < regions.Count; r++)
                    {
                        if (!regions[r].area.Contains(new Vector2Int(x, y))) continue;
                        covering++;
                        float d = (regions[r].Center - p).sqrMagnitude;
                        if (d < bestSq) { bestSq = d; best = r; }
                    }
                    if (covering == 0)
                    {
                        for (int r = 0; r < regions.Count; r++)
                        {
                            float d = (regions[r].Center - p).sqrMagnitude;
                            if (d < bestSq) { bestSq = d; best = r; }
                        }
                    }
                    regionOf[i] = (sbyte)best;
                }
            }
            for (int r = 0; r < regions.Count; r++) regions[r].post = NearestOpenCell(Vector2Int.FloorToInt(regions[r].Center), r);
        }

        /// <summary>The open cell of region <paramref name="region"/> closest to <paramref name="from"/> (ring search).</summary>
        Vector2Int NearestOpenCell(Vector2Int from, int region)
        {
            for (int radius = 0; radius < Width; radius++)
            {
                Vector2Int best = default;
                float bestSq = float.MaxValue;
                for (int y = from.y - radius; y <= from.y + radius; y++)
                {
                    for (int x = from.x - radius; x <= from.x + radius; x++)
                    {
                        if (Mathf.Max(Mathf.Abs(x - from.x), Mathf.Abs(y - from.y)) != radius || !InBounds(x, y)) continue;
                        int i = Index(x, y);
                        if (cells[i] != CellType.Open || regionOf[i] != region) continue;
                        float d = (new Vector2(x, y) - from).sqrMagnitude;
                        if (d < bestSq) { bestSq = d; best = new Vector2Int(x, y); }
                    }
                }
                if (bestSq < float.MaxValue) return best;
            }
            return from;
        }

        void AddFireSite(string name, Vector2Int cell) => fireSites.Add((name, cell, regionOf[Index(cell.x, cell.y)]));

        /// <summary>The region of a cell, or null outside the fence.</summary>
        public Region RegionAt(int cell) => regionOf[cell] >= 0 ? regions[regionOf[cell]] : null;

        public static int Index(int x, int y) => y * Width + x;
        public static bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;
        public static Vector2 CellCenter(int i) => new(i % Width + 0.5f, i / Width + 0.5f);
        public static int CellAt(Vector2 p) =>
            Index(Mathf.Clamp(Mathf.FloorToInt(p.x), 0, Width - 1), Mathf.Clamp(Mathf.FloorToInt(p.y), 0, Height - 1));

        public bool IsWalkable(int i) => !blockedDoorCell[i] && cells[i] switch
        {
            CellType.Open or CellType.Outside => true,
            CellType.Gate => gates[gateOf[i]].Passable,
            _ => false,
        };

        public bool IsWalkableAt(int x, int y) => InBounds(x, y) && IsWalkable(Index(x, y));

        /// <summary>Bit d set when doors[d] is open right now.</summary>
        public int OpenDoorMask
        {
            get
            {
                int mask = 0;
                for (int d = 0; d < doors.Count; d++)
                    if (doors[d].IsOpen) mask |= 1 << d;
                return mask;
            }
        }

        public bool TryPlaceBarrier(int i)
        {
            if (cells[i] != CellType.Open) return false;
            cells[i] = CellType.Barrier;
            MarkRoutesDirty();
            return true;
        }

        public bool TryRemoveBarrier(int i)
        {
            if (cells[i] != CellType.Barrier) return false;
            cells[i] = CellType.Open;
            MarkRoutesDirty();
            return true;
        }

        /// <summary>The door whose rectangle, grown by <paramref name="margin"/> cells, contains <paramref name="cell"/>; null if none.</summary>
        public Door DoorNear(int cell, int margin = 1)
        {
            var p = new Vector2Int(cell % Width, cell / Width);
            foreach (var d in doors)
                if (new RectInt(d.rect.xMin - margin, d.rect.yMin - margin, d.rect.width + 2 * margin, d.rect.height + 2 * margin).Contains(p))
                    return d;
            return null;
        }

        // ---------------------------------------------------------------- Gas

        /// <summary>Spreads the gas (every <see cref="GasSpreadInterval"/> s). Does nothing (and touches no rng) while there's no gas.</summary>
        public void UpdateGas(float dt)
        {
            if (!HasGas && gasSources.Count == 0) return;
            gasTimer -= dt;
            if (gasTimer > 0f) return;
            gasTimer = GasSpreadInterval;
            foreach (int c in gasSources) gas[c] = 1f;
            float max = 0f;
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int c = Index(x, y);
                    if (cells[c] == CellType.Outside) { gasNext[c] = 0f; continue; } // blows away in the open
                    float g = gas[c] * GasLinger;
                    if (x > 0) g = Mathf.Max(g, gas[c - 1] * GasSpreadFactor);
                    if (x < Width - 1) g = Mathf.Max(g, gas[c + 1] * GasSpreadFactor);
                    if (y > 0) g = Mathf.Max(g, gas[c - Width] * GasSpreadFactor);
                    if (y < Height - 1) g = Mathf.Max(g, gas[c + Width] * GasSpreadFactor);
                    if (g < 0.005f) g = 0f;
                    gasNext[c] = g;
                    max = Mathf.Max(max, g);
                }
            }
            Array.Copy(gasNext, gas, CellCount);
            HasGas = gasSources.Count > 0 || max > 0f;
        }

        /// <summary>All the gas is gone at once (it burnt off).</summary>
        public void ClearGas()
        {
            Array.Clear(gas, 0, CellCount);
            gasSources.Clear();
            HasGas = false;
        }

        /// <summary>Is there gas of at least <paramref name="level"/> within <paramref name="radius"/> m of <paramref name="p"/>?</summary>
        public bool GasNear(Vector2 p, float radius, float level)
        {
            if (!HasGas) return false;
            int x0 = Mathf.Max(0, Mathf.FloorToInt(p.x - radius)), x1 = Mathf.Min(Width - 1, Mathf.FloorToInt(p.x + radius));
            int y0 = Mathf.Max(0, Mathf.FloorToInt(p.y - radius)), y1 = Mathf.Min(Height - 1, Mathf.FloorToInt(p.y + radius));
            float radiusSq = radius * radius;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    if (gas[Index(x, y)] >= level && (new Vector2(x + 0.5f, y + 0.5f) - p).sqrMagnitude <= radiusSq) return true;
            return false;
        }

        /// <summary>Sets several cells on fire at once (a gas flash), then updates fire distances and routes once.</summary>
        public void StartFires(IEnumerable<int> cellsToIgnite)
        {
            bool any = false;
            foreach (int c in cellsToIgnite) any |= Ignite(c);
            if (any) RecomputeFireDistance();
        }

        // ---------------------------------------------------------------- Collapses

        public const int TowerFallLength = 8;

        /// <summary>Distance (cells, capped at <see cref="MaxFireDistance"/>) from the nearest flames to any cell of <paramref name="rect"/>.</summary>
        public int FireDistanceTo(RectInt rect)
        {
            int best = MaxFireDistance;
            foreach (var p in rect.allPositionsWithin)
                if (InBounds(p.x, p.y)) best = Mathf.Min(best, fireDistance[Index(p.x, p.y)]);
            return best;
        }

        /// <summary>
        /// The cells a tower covers when it falls in <paramref name="direction"/> (one of the 4 axis directions):
        /// <see cref="TowerFallLength"/> cells long from its side, as wide as the tower.
        /// </summary>
        public static List<int> TowerFallCells(Landmark tower, Vector2Int direction)
        {
            var result = new List<int>();
            var r = tower.rect;
            int across = direction.x != 0 ? r.height : r.width;
            for (int s = 0; s < TowerFallLength; s++)
            {
                for (int w = 0; w < across; w++)
                {
                    int x = direction.x > 0 ? r.xMax + s : direction.x < 0 ? r.xMin - 1 - s : r.xMin + w;
                    int y = direction.y > 0 ? r.yMax + s : direction.y < 0 ? r.yMin - 1 - s : r.yMin + w;
                    if (InBounds(x, y)) result.Add(Index(x, y));
                }
            }
            return result;
        }

        /// <summary>
        /// Wreckage on <paramref name="wreck"/>: open ground and barriers become low obstacles (burning cells keep burning,
        /// fence and gates stay). A door the wreckage lands on is blocked (<see cref="SetDoorBlocked"/>, reason
        /// <paramref name="reason"/>); those doors are added to <paramref name="blockedDoors"/>. Routes and flee directions update.
        /// </summary>
        public void AddWreckage(List<int> wreck, string reason, List<Door> blockedDoors)
        {
            foreach (int i in wreck)
            {
                var door = DoorNear(i, 0);
                if (door != null)
                {
                    if (!door.blocked)
                    {
                        SetDoorBlocked(door, true, reason);
                        blockedDoors?.Add(door);
                    }
                    continue;
                }
                if (cells[i] != CellType.Open && cells[i] != CellType.Barrier) continue;
                cells[i] = CellType.Obstacle;
                flammable[i] = false; // steel
                blockHeight[i] = 0.8f;
            }
            if (fireCells.Count > 0) RecomputeFireDistance(); // walkability changed; also marks routes dirty
            else MarkRoutesDirty();
        }

        // ---------------------------------------------------------------- Blocked doors

        /// <summary>Seconds one person needs to clear a blocked door (two people take half as long).</summary>
        public const float DoorClearTime = 8f;
        /// <summary>Staff closer than this (metres) to a blocked door's rectangle work on clearing it.</summary>
        public const float DoorClearReach = 2f;

        /// <summary>Blocks or unblocks a door: its cells stop being walkable and routes, gate sight and fire escape directions update.</summary>
        public void SetDoorBlocked(Door door, bool blocked, string reason = null)
        {
            if (door.blocked == blocked) return;
            door.blocked = blocked;
            door.clearProgress = 0f;
            if (blocked)
            {
                door.blockReason = reason;
                door.everBlocked = true;
            }
            foreach (var p in door.rect.allPositionsWithin) blockedDoorCell[Index(p.x, p.y)] = blocked;
            RecomputeGateSight();
            if (fireCells.Count > 0) RecomputeFireDistance(); // flee directions depend on what's walkable; also marks routes dirty
            else MarkRoutesDirty();
        }

        /// <summary>Is <paramref name="position"/> close enough to <paramref name="door"/> to work on clearing it?</summary>
        public static bool CanReachToClear(Door door, Vector2 position) =>
            SqrDistance(position, door.rect) <= DoorClearReach * DoorClearReach;

        /// <summary>
        /// <paramref name="workers"/> people spend <paramref name="dt"/> seconds clearing <paramref name="door"/>.
        /// Returns true the step it's cleared (the door is unblocked then).
        /// </summary>
        public bool ClearDoor(Door door, int workers, float dt)
        {
            if (!door.blocked || workers <= 0) return false;
            door.clearProgress += dt * workers / DoorClearTime;
            if (door.clearProgress < 1f) return false;
            SetDoorBlocked(door, false);
            return true;
        }

        /// <summary>The walkable cell just inside <paramref name="door"/> nearest its middle (where staff stand to clear it), or -1.</summary>
        public int DoorFrontCell(Door door)
        {
            int best = -1;
            float nearest = float.MaxValue;
            foreach (int a in door.approach)
            {
                if (!IsWalkable(a)) continue;
                float sq = (CellCenter(a) - door.Center).sqrMagnitude;
                if (sq < nearest) { nearest = sq; best = a; }
            }
            return best;
        }

        public Gate GateNear(int cell)
        {
            var p = new Vector2Int(cell % Width, cell / Width);
            foreach (var g in gates)
                if (new RectInt(g.rect.xMin - 1, g.rect.yMin - 1, g.rect.width + 2, g.rect.height + 2).Contains(p))
                    return g;
            return null;
        }

        /// <summary>Animates gates; fills <paramref name="changed"/> with gates whose passability flipped.</summary>
        public bool UpdateGates(float dt, List<Gate> changed)
        {
            changed.Clear();
            foreach (var g in gates)
            {
                bool was = g.Passable;
                g.progress = Mathf.MoveTowards(g.progress, g.open ? 1f : 0f, dt / (g.open ? GateOpenTime : GateCloseTime));
                if (was != g.Passable) changed.Add(g);
            }
            if (changed.Count == 0) return false;
            RecomputeGateSight();
            MarkRoutesDirty();
            return true;
        }

        void RecomputeGateSight()
        {
            const int range = 10;
            Array.Clear(seesOpenGate, 0, CellCount);
            foreach (var d in doors)
            {
                // Open gates, and entrances that have just been cleared. (Entrances that were never blocked are always
                // open and everyone knows it, so they don't count, as before.)
                if (!d.IsOpen || (d.gate == null && !d.everBlocked)) continue;
                for (int y = d.rect.yMin - range; y < d.rect.yMax + range; y++)
                    for (int x = d.rect.xMin - range; x < d.rect.xMax + range; x++)
                        if (InBounds(x, y)) seesOpenGate[Index(x, y)] = true;
            }
        }

        // ---------------------------------------------------------------- Fire

        public void StartFire(Vector2Int origin)
        {
            Ignite(Index(origin.x, origin.y));
            for (int k = 0; k < 4; k++)
            {
                int x = origin.x + DX[k], y = origin.y + DY[k];
                if (InBounds(x, y) && flammable[Index(x, y)]) Ignite(Index(x, y));
            }
            RecomputeFireDistance();
        }

        bool Ignite(int i)
        {
            var type = cells[i];
            if (type != CellType.Open && type != CellType.Obstacle && type != CellType.Barrier) return false;
            cells[i] = CellType.Fire;
            fireCells.Add(i);
            return true;
        }

        public bool UpdateFire(float dt, System.Random rng, int maxCells)
        {
            if (fireCells.Count == 0) return false;
            UpdateSmoke(dt);
            fireTimer += dt;
            if (fireTimer < FireSpreadInterval) return false;
            fireTimer -= FireSpreadInterval;

            bool changed = false;
            int burning = fireCells.Count;
            for (int f = 0; f < burning && fireCells.Count < maxCells; f++)
            {
                int c = fireCells[f], cx = c % Width, cy = c / Width;
                for (int k = 0; k < 4; k++)
                {
                    int nx = cx + DX[k], ny = cy + DY[k];
                    if (!InBounds(nx, ny)) continue;
                    int n = Index(nx, ny);
                    float chance = cells[n] switch
                    {
                        CellType.Obstacle => flammable[n] ? 0.5f : 0.03f,
                        CellType.Barrier => 0.2f,
                        CellType.Open => 0.09f, // dry grass, litter, dropped drinks cups...
                        _ => 0f,
                    };
                    if (chance > 0f && rng.NextDouble() < chance && Ignite(n)) changed = true;
                }
            }

            // Embers: burning debris carried a few metres starts new spot fires. Bigger fire, more embers.
            float emberChance = Mathf.Min(0.55f, fireCells.Count / 50f);
            if (fireCells.Count < maxCells && rng.NextDouble() < emberChance)
            {
                int source = fireCells[rng.Next(fireCells.Count)];
                double angle = rng.NextDouble() * Math.PI * 2.0;
                int distance = rng.Next(3, 8);
                int x = source % Width + (int)Math.Round(Math.Cos(angle) * distance);
                int y = source / Width + (int)Math.Round(Math.Sin(angle) * distance);
                if (InBounds(x, y) && Ignite(Index(x, y)))
                {
                    SpotFires++;
                    LastSpotFireCell = Index(x, y);
                    changed = true;
                }
            }
            if (changed) RecomputeFireDistance();
            return changed;
        }

        void UpdateSmoke(float dt)
        {
            smokeTimer -= dt;
            if (smokeTimer > 0f) return;
            smokeTimer = 0.2f;
            foreach (int c in fireCells) smoke[c] = 1f;
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int c = Index(x, y);
                    float s = smoke[c] * 0.96f; // clears slowly
                    if (x > 0) s = Mathf.Max(s, smoke[c - 1] * 0.93f);              // upwind: carried along
                    if (y > 0) s = Mathf.Max(s, smoke[c - Width] * 0.88f);
                    if (x < Width - 1) s = Mathf.Max(s, smoke[c + 1] * 0.75f);      // against the wind: barely
                    if (y < Height - 1) s = Mathf.Max(s, smoke[c + Width] * 0.75f);
                    smokeNext[c] = s;
                }
            }
            Array.Copy(smokeNext, smoke, CellCount);
        }

        void RecomputeFireDistance()
        {
            Array.Fill(fireDistance, MaxFireDistance);
            int head = 0, tail = 0;
            foreach (int c in fireCells)
            {
                fireDistance[c] = 0;
                queue[tail++] = c;
            }
            while (head < tail)
            {
                int c = queue[head++];
                int d = fireDistance[c] + 1;
                if (d >= MaxFireDistance) continue;
                int cx = c % Width, cy = c / Width;
                for (int k = 0; k < 8; k++)
                {
                    int nx = cx + DX[k], ny = cy + DY[k];
                    if (!InBounds(nx, ny)) continue;
                    int n = Index(nx, ny);
                    if (fireDistance[n] <= d) continue;
                    fireDistance[n] = d;
                    queue[tail++] = n;
                }
            }

            // Running away: step to the walkable neighbour furthest from the flames.
            for (int c = 0; c < CellCount; c++)
            {
                fleeDirection[c] = Vector2.zero;
                if (fireDistance[c] >= MaxFireDistance - 1 || !IsWalkable(c)) continue;
                int cx = c % Width, cy = c / Width, bestK = -1, best = fireDistance[c];
                for (int k = 0; k < 8; k++)
                {
                    if (CanStep(cx, cy, k, out int n) && fireDistance[n] > best)
                    {
                        best = fireDistance[n];
                        bestK = k;
                    }
                }
                if (bestK >= 0) fleeDirection[c] = new Vector2(DX[bestK], DY[bestK]).normalized;
            }
            MarkRoutesDirty();
        }

        // ---------------------------------------------------------------- Routes

        public void MarkRoutesDirty()
        {
            foreach (var door in doors) door.dirty = true;
        }

        /// <summary>Recomputes up to <paramref name="max"/> stale door fields (spread over steps to avoid spikes).</summary>
        public int UpdateDoorFields(int max)
        {
            int done = 0;
            foreach (var door in doors)
            {
                if (done >= max) break;
                if (!door.dirty) continue;
                ComputeDoorField(door);
                door.dirty = false;
                done++;
            }
            return done;
        }

        bool CanStep(int cx, int cy, int k, out int n)
        {
            n = -1;
            int nx = cx + DX[k], ny = cy + DY[k];
            if (!InBounds(nx, ny)) return false;
            n = Index(nx, ny);
            // Routes stay inside the fence; only a door's own safe-zone cells count as outside.
            if (!IsWalkable(n) || (cells[n] == CellType.Outside && !isSource[n])) return false;
            // No cutting corners diagonally past walls.
            return k < 4 || (IsWalkable(Index(nx, cy)) && IsWalkable(Index(cx, ny)));
        }

        /// <summary>
        /// Route to one door. An open door leads through to the safe zone behind it; a closed one only up to the
        /// front of it, which is where people discover it's shut. Cells near the fire cost more.
        /// </summary>
        void ComputeDoorField(Door door)
        {
            var dist = door.field.distance;
            Array.Fill(dist, float.PositiveInfinity);
            heap.Clear();
            var sources = door.IsOpen ? door.beyond : door.approach;
            foreach (int s in sources)
            {
                if (!IsWalkable(s)) continue;
                isSource[s] = true;
                dist[s] = 0f;
                heap.Push(s, 0f);
            }

            while (heap.TryPop(out int c, out float d))
            {
                if (d > dist[c]) continue;
                int cx = c % Width, cy = c / Width;
                for (int k = 0; k < 8; k++)
                {
                    if (!CanStep(cx, cy, k, out int n)) continue;
                    int fd = fireDistance[n];
                    float extra = (fd < 5 ? (5 - fd) * 2f : 0f) + smoke[n] * 3f; // keep away from flames and thick smoke
                    float nd = d + StepLength[k] * (1f + extra);
                    if (nd < dist[n])
                    {
                        dist[n] = nd;
                        heap.Push(n, nd);
                    }
                }
            }

            for (int c = 0; c < CellCount; c++)
            {
                door.field.direction[c] = Vector2.zero;
                if (float.IsPositiveInfinity(dist[c]) || isSource[c]) continue;
                int cx = c % Width, cy = c / Width, bestK = -1;
                float best = dist[c];
                for (int k = 0; k < 8; k++)
                {
                    if (CanStep(cx, cy, k, out int n) && dist[n] < best)
                    {
                        best = dist[n];
                        bestK = k;
                    }
                }
                if (bestK >= 0) door.field.direction[c] = new Vector2(DX[bestK], DY[bestK]).normalized;
            }
            foreach (int s in sources) isSource[s] = false;
        }

        // A goal of -1 builds a tree to every reachable cell. Admissions can then reuse a
        // single search from each ticket lane for hundreds of different destinations.
        void SearchPaths(int start, int goal, int[] previous)
        {
            Array.Fill(previous, -1);
            previous[start] = start;
            int head = 0, tail = 0;
            queue[tail++] = start;
            while (head < tail && (goal < 0 || previous[goal] == -1))
            {
                int c = queue[head++], cx = c % Width, cy = c / Width;
                for (int k = 0; k < 8; k++)
                {
                    if (!CanStep(cx, cy, k, out int n) || previous[n] != -1) continue;
                    previous[n] = c;
                    queue[tail++] = n;
                }
            }
        }

        internal int[] WalkablePathTree(int start)
        {
            var previous = new int[CellCount];
            SearchPaths(start, -1, previous);
            return previous;
        }

        /// <summary>Shortest walkable path (cell centres, ending exactly at <paramref name="to"/>), or null.</summary>
        public List<Vector2> FindPath(Vector2 from, Vector2 to)
        {
            int start = CellAt(from), goal = CellAt(to);
            if (!IsWalkable(goal) || cells[goal] == CellType.Outside) return null;
            SearchPaths(start, goal, parent);
            if (parent[goal] == -1) return null;
            return ReconstructPath(start, goal, to);
        }

        // Reported sites can be inside a stall or a tower. Choose the closest reachable
        // inspection spot on clear ground using one search from this officer.
        public List<Vector2> FindInspectionPath(Vector2 from, Vector2 site)
        {
            int start = CellAt(from);
            SearchPaths(start, -1, parent);
            int goal = -1;
            float bestDistance = 36f, bestFrom = float.PositiveInfinity;
            int cx = Mathf.FloorToInt(site.x), cy = Mathf.FloorToInt(site.y);
            for (int y = Mathf.Max(0, cy - 6); y <= Mathf.Min(Height - 1, cy + 6); y++)
                for (int x = Mathf.Max(0, cx - 6); x <= Mathf.Min(Width - 1, cx + 6); x++)
                {
                    int cell = Index(x, y);
                    if (parent[cell] < 0 || cells[cell] != CellType.Open || regionOf[cell] < 0 || !IsWalkable(cell)) continue;
                    Vector2 center = CellCenter(cell);
                    float distance = (center - site).sqrMagnitude, fromOfficer = (center - from).sqrMagnitude;
                    if (distance > bestDistance || (distance == bestDistance && fromOfficer >= bestFrom)) continue;
                    goal = cell;
                    bestDistance = distance;
                    bestFrom = fromOfficer;
                }
            return goal >= 0 ? ReconstructPath(start, goal, CellCenter(goal)) : null;
        }

        List<Vector2> ReconstructPath(int start, int goal, Vector2 to)
        {
            var path = new List<Vector2>();
            for (int c = goal; c != start; c = parent[c]) path.Add(CellCenter(c));
            path.Reverse();
            if (path.Count > 0) path[^1] = to;
            else path.Add(to);
            return path;
        }

        public string DescribeLocation(int cell)
        {
            Vector2 p = CellCenter(cell);
            string best = "the open field";
            float bestSq = 14f * 14f;
            foreach (var l in landmarks)
            {
                float d = SqrDistance(p, l.rect);
                if (d < bestSq) { bestSq = d; best = l.name; }
            }
            foreach (var g in gates)
            {
                float d = SqrDistance(p, g.rect);
                if (d < bestSq) { bestSq = d; best = g.name; }
            }
            return best;
        }

        static float SqrDistance(Vector2 p, RectInt r)
        {
            float dx = Mathf.Max(r.xMin - p.x, 0f, p.x - r.xMax);
            float dy = Mathf.Max(r.yMin - p.y, 0f, p.y - r.yMax);
            return dx * dx + dy * dy;
        }

        class MinHeap
        {
            int[] items;
            float[] keys;
            int count;

            public MinHeap(int capacity)
            {
                items = new int[capacity];
                keys = new float[capacity];
            }

            public void Clear() => count = 0;

            public void Push(int item, float key)
            {
                if (count == items.Length)
                {
                    Array.Resize(ref items, count * 2);
                    Array.Resize(ref keys, count * 2);
                }
                int i = count++;
                while (i > 0)
                {
                    int up = (i - 1) >> 1;
                    if (keys[up] <= key) break;
                    items[i] = items[up];
                    keys[i] = keys[up];
                    i = up;
                }
                items[i] = item;
                keys[i] = key;
            }

            public bool TryPop(out int item, out float key)
            {
                if (count == 0)
                {
                    item = 0;
                    key = 0f;
                    return false;
                }
                item = items[0];
                key = keys[0];
                if (--count == 0) return true;

                int lastItem = items[count];
                float lastKey = keys[count];
                int i = 0;
                while (true)
                {
                    int child = 2 * i + 1;
                    if (child >= count) break;
                    if (child + 1 < count && keys[child + 1] < keys[child]) child++;
                    if (keys[child] >= lastKey) break;
                    items[i] = items[child];
                    keys[i] = keys[child];
                    i = child;
                }
                items[i] = lastItem;
                keys[i] = lastKey;
                return true;
            }
        }
    }
}