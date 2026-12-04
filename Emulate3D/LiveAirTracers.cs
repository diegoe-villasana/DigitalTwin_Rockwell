using System.Drawing;
using System.Numerics;
using Demo3D.Visuals;
using Zone = Demo3D.Components.Component.RoomAirCircuit.Zone;

namespace Demo3D.Components;

public sealed partial class Component
{
    // Each parcel starts at an active HVAC discharge and travels to a real intake.
    // Duct routing comes from the scene; speed and thermal color come from the live plant.
    private sealed class LiveAirTracers
    {
        private const string Prefix = "AirTracer_";
        private const int ParticlesPerRack = 20;
        private readonly Parcel[,] particles = new Parcel[4, ParticlesPerRack];
        private readonly RoomAirCircuit.Leg[,][] routes = new RoomAirCircuit.Leg[4, 2][];
        private readonly float[] emission = { 1, 1, 1, 1 };
        private readonly int[] completed = new int[4];
        private readonly Random random = new(27);
        private double lastFrame;
        internal bool ReturnedFromEachRack => completed.All(count => count > 0);

        private sealed class Parcel(SphereVisual dot)
        {
            internal readonly SphereVisual Dot = dot;
            internal int SupplyUnit, ReturnUnit, Segment;
            internal float Distance;
            internal Vector3 Offset;
        }

        internal static void Ensure(Document room)
        {
            for (int rack = 0; rack < 4; rack++)
            {
                room.FindVisualByName($"Outlet_{rack + 1:00}_Airflow")?.Delete();
                for (int index = 0; index < ParticlesPerRack; index++)
                {
                    string name = Name(rack, index);
                    var dot = room.FindVisualByName(name) as SphereVisual ?? room.CreateVisual<SphereVisual>();
                    dot.Name = name;
                    dot.Radius = .018;
                    dot.Slices = 8;
                    dot.Stacks = 6;
                    dot.Selectable = false;
                    dot.Visible = false;
                }
            }
        }

        internal static void Hide(Document room)
        {
            foreach (var dot in room.Visuals.OfType<SphereVisual>())
                if (dot.Name?.StartsWith(Prefix, StringComparison.Ordinal) == true) dot.Visible = false;
        }

        internal LiveAirTracers(Document room)
        {
            for (int rack = 0; rack < 4; rack++)
            {
                for (int unit = 0; unit < 2; unit++) routes[rack, unit] = RoomAirCircuit.Route(rack, unit);
                for (int index = 0; index < ParticlesPerRack; index++)
                    particles[rack, index] = new((SphereVisual)room.FindVisualByName(Name(rack, index)));
            }
        }

        internal void Advance(double now, ExternalPlant plant, bool visible)
        {
            double elapsed = now - lastFrame;
            if (elapsed < .04) return;
            lastFrame = now;
            float dt = (float)Math.Min(.08, elapsed);
            float total = (float)plant.Flow.Sum();
            for (int rack = 0; rack < 4; rack++)
            {
                float rackFlow = (float)plant.OutletFlow[rack];
                bool flowing = visible && rackFlow >= .02f && total >= .02f;
                Parcel? free = null;
                for (int index = 0; index < ParticlesPerRack; index++)
                {
                    var parcel = particles[rack, index];
                    if (!flowing) parcel.Dot.Visible = false;
                    if (parcel.Dot.Visible) Move(parcel, rack, plant, total, rackFlow, dt);
                    if (!parcel.Dot.Visible) free ??= parcel;
                }

                emission[rack] = flowing ? Math.Min(1, emission[rack] + dt * (1.1f + 2 * rackFlow)) : 1;
                if (!flowing || emission[rack] < 1 || free == null) continue;
                emission[rack] = 0;
                int unit = random.NextDouble() * total < plant.Flow[0] ? 0 : 1;
                free.SupplyUnit = free.ReturnUnit = unit;
                free.Segment = 0;
                free.Distance = 0;
                float lane = random.Next(2) == 0 ? -.0275f : .0275f;
                free.Offset = new Vector3((random.NextSingle() - .5f) * .050f, 0, lane);
                Place(free.Dot, routes[rack, unit][0].Start + free.Offset, TracerColor(plant.Supply - plant.Temperature));
            }
        }

        private void Move(Parcel parcel, int rack, ExternalPlant plant, float total, float rackFlow, float seconds)
        {
            var path = routes[rack, parcel.ReturnUnit];
            while (parcel.Segment < path.Length)
            {
                var leg = path[parcel.Segment];
                float flow = leg.Zone switch
                {
                    Zone.UnitSupply => (float)plant.Flow[parcel.SupplyUnit],
                    Zone.UnitReturn => (float)plant.Flow[parcel.ReturnUnit],
                    Zone.MainSupply or Zone.MainReturn => total,
                    _ => rackFlow
                };
                if (flow < .02f)
                {
                    parcel.Dot.Visible = false;
                    return;
                }
                double inFront = plant.RackAir[rack].Front[1];
                double behindRack = plant.RackAir[rack].Rear[1];
                double temperature = leg.Zone switch
                {
                    Zone.ColdAisle => inFront,
                    Zone.Rack => inFront + (behindRack - inFront) * parcel.Distance / leg.Length,
                    Zone.HotAisle or Zone.RackReturn => behindRack,
                    Zone.MainReturn or Zone.UnitReturn => plant.Return,
                    _ => plant.Supply
                };
                float speed = AirSpeed(leg, flow, temperature, plant.Temperature);
                float timeToEnd = (leg.Length - parcel.Distance) / speed;
                if (seconds < timeToEnd)
                {
                    parcel.Distance += speed * seconds;
                    var location = Vector3.Lerp(leg.Start, leg.End, parcel.Distance / leg.Length);
                    Place(parcel.Dot, location + parcel.Offset, TracerColor(temperature - plant.Temperature));
                    return;
                }

                seconds -= timeToEnd;
                parcel.Distance = 0;
                parcel.Segment++;
                // The junction after the shared overhead return can feed either operating unit.
                if (parcel.Segment < path.Length - 1 &&
                    leg.Zone == Zone.MainReturn && path[parcel.Segment + 1].Zone == Zone.UnitReturn &&
                    plant.Flow[parcel.ReturnUnit] < .02)
                {
                    parcel.ReturnUnit = 1 - parcel.ReturnUnit;
                    path = routes[rack, parcel.ReturnUnit];
                }
            }

            // A parcel leaves the visual circuit at the intake of its HVAC unit.
            completed[rack]++;
            parcel.Dot.Visible = false;
        }

        private static float AirSpeed(RoomAirCircuit.Leg leg, float flow, double airC, double roomC)
        {
            float forced = Math.Min(5f, flow / leg.Area);
            if (leg.Zone is not (Zone.ColdAisle or Zone.HotAisle)) return forced;
            double delta = airC - roomC;
            float rise = (float)(Math.Sign(delta) * Math.Min(.85, Math.Sqrt(2 * 9.81 * .25 * Math.Abs(delta) / (roomC + 273.15))));
            return Math.Max(.07f, forced + rise * leg.Slope);
        }

        private static Color TracerColor(double delta)
        {
            float blend = (float)Math.Clamp((delta + 2) / 8, 0, 1);
            return Color.FromArgb((int)(39 + 216 * blend), (int)(172 - 73 * blend), (int)(244 - 196 * blend));
        }

        private static void Place(SphereVisual dot, Vector3 location, Color color)
        {
            dot.LocationX = location.X;
            dot.LocationY = location.Y;
            dot.LocationZ = location.Z;
            if (dot.Color != color) dot.Color = color;
            if (!dot.Visible) dot.Visible = true;
        }

        internal void Verify(Document room)
        {
            static bool InsideRoom(Vector3 point) =>
                point.X is >= -1.20f and <= 8.40f && point.Y is >= .62f and <= 3.85f && Math.Abs(point.Z) <= 3;
            for (int rack = 0; rack < 4; rack++)
            {
                if (room.FindVisualByName($"Return_Grille_{rack + 1:00}") is not BoxVisual grille ||
                    Math.Abs(grille.LocationY - RoomAirCircuit.ReturnMouthY) > .01 || completed[rack] == 0)
                    throw new IOException($"Rack {rack + 1} did not complete its airflow return");
                for (int unit = 0; unit < 2; unit++)
                {
                    var path = routes[rack, unit];
                    if (path.Any(leg => leg.Length <= 0 || !InsideRoom(leg.Start) || !InsideRoom(leg.End)) ||
                        path.Zip(path.Skip(1)).Any(pair => pair.First.End != pair.Second.Start))
                        throw new IOException("Airflow path is discontinuous or crosses the room wall");
                }
            }
            var aisle = routes[0, 0].First(leg => leg.Zone == Zone.HotAisle);
            if (AirSpeed(aisle, .5f, 30, 24) <= AirSpeed(aisle, .2f, 30, 24) ||
                AirSpeed(aisle, .2f, 30, 24) <= AirSpeed(aisle, .2f, 18, 24) ||
                TracerColor(-6) == TracerColor(6))
                throw new IOException("Air tracers did not respond to flow and local heat");
            if (room.FindVisualByName("Overhead_ReturnRoute") is not BoxVisual returnDuct)
                throw new IOException("Missing overhead return duct");
            bool previousCutaway = returnDuct.Material.Transparency > 0;
            try
            {
                RoomAirCircuit.SetCutaway(room, true);
                if (returnDuct.Material.Transparency < .8)
                    throw new IOException("The return duct cannot be seen through in cutaway");
            }
            finally { RoomAirCircuit.SetCutaway(room, previousCutaway); }
            Trace($"AIR_CIRCUIT_PASS racks=4 completed={string.Join(",", completed)} return_grilles=4 wall_crossings=0");
        }

        private static string Name(int rack, int index) => $"{Prefix}{rack + 1}_{index / 10}_{index % 10:00}";
    }
}
