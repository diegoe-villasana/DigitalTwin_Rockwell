using System.Drawing;
using System.Numerics;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    // Coordinate convention here matches Emulate3D: X along room, Y up, Z across racks.
    internal static class RoomAirCircuit
    {
        private const float SupplyX = -.28f;
        private const float ReturnX = -.78f;
        private const float SupplyY = 3.36f;
        private const float ReturnY = 3.40f;
        private const float SupplyZ = -2.30f;
        private const float ReturnZ = 2.30f;
        private const float DiffuserX = 5.45f;
        private const float ReturnGrilleX = 7.59f;
        internal const float ReturnMouthY = 3.22f;
        private const float UnitRoofY = 2.50f;
        private const float RackFlowY = 1.368f;
        private static readonly Color SupplyColor = Color.FromArgb(64, 105, 126);
        private static readonly Color ReturnColor = Color.FromArgb(135, 146, 155);

        internal enum Zone { UnitSupply, MainSupply, RackSupply, ColdAisle, Rack, HotAisle, RackReturn, MainReturn, UnitReturn }
        internal readonly record struct Leg(Vector3 Start, Vector3 End, Zone Zone, float Area)
        {
            internal float Length => Vector3.Distance(Start, End);
            internal float Slope => (End.Y - Start.Y) / Length;
        }

        private readonly record struct Duct(string Name, Vector3 Start, Vector3 End, double Size, Color Color);
        private static readonly Duct[] Ducts = DescribeDucts().ToArray();
        private static float UnitZ(int unit) => unit == 0 ? 0 : -1.77f;
        private static Vector3 SupplyJunction => new(SupplyX, SupplyY, SupplyZ);
        private static Vector3 SupplyBranch => new(DiffuserX, SupplyY, SupplyZ);
        private static Vector3 ReturnCorner => new(ReturnGrilleX, ReturnY, ReturnZ);
        private static Vector3 ReturnJunction => new(ReturnX, ReturnY, ReturnZ);
        private static Vector3 SupplyUnitTop(int unit) => new(SupplyX, UnitRoofY, UnitZ(unit));
        private static Vector3 ReturnUnitTop(int unit) => new(ReturnX, UnitRoofY, UnitZ(unit));
        private static Vector3 SupplyUnitBend(int unit) => new(SupplyX, SupplyY, UnitZ(unit));
        private static Vector3 ReturnUnitBend(int unit) => new(ReturnX, ReturnY, UnitZ(unit));
        private static Vector3 RackBranch(float z) => new(DiffuserX, SupplyY, z);
        private static Vector3 RackDiffuser(float z) => new(DiffuserX, 2.82f, z);
        private static Vector3 RackGrille(float z) => new(ReturnGrilleX, ReturnMouthY, z);
        private static Vector3 RackCollector(float z) => new(ReturnGrilleX, ReturnY, z);

        private static IEnumerable<Duct> DescribeDucts()
        {
            yield return new("Supply_MechanicalHeader", SupplyUnitBend(0), SupplyJunction, .28, SupplyColor);
            yield return new("Supply_Trunk", SupplyJunction, SupplyBranch, .30, SupplyColor);
            yield return new("Return_OverHotAisle", RackCollector(-1.34f), ReturnCorner, .30, ReturnColor);
            yield return new("Overhead_ReturnRoute", ReturnCorner, ReturnJunction, .32, ReturnColor);
            yield return new("Return_MechanicalHeader", ReturnJunction, ReturnUnitBend(1), .32, ReturnColor);
            for (int unit = 0; unit < 2; unit++)
            {
                yield return new($"Supply_HVAC{unit + 1}_Riser", SupplyUnitTop(unit), SupplyUnitBend(unit), .23, SupplyColor);
                yield return new($"Return_HVAC{unit + 1}_Drop", ReturnUnitBend(unit), ReturnUnitTop(unit), .24, ReturnColor);
            }
            for (int rack = 0; rack < 4; rack++)
            {
                float z = (float)RackCenter(rack);
                yield return new($"Outlet_{rack + 1:00}_Branch", SupplyBranch, RackBranch(z), .20, SupplyColor);
                yield return new($"Outlet_{rack + 1:00}_Drop", RackBranch(z), RackDiffuser(z) + new Vector3(0, .10f, 0), .20, SupplyColor);
                yield return new($"Return_Grille_{rack + 1:00}_Neck", RackCollector(z), RackGrille(z) + new Vector3(0, .11f, 0), .24, ReturnColor);
            }
        }

        internal static Leg[] Route(int rack, int unit)
        {
            float z = (float)RackCenter(rack);
            var inlet = new Vector3(6.09f, RackFlowY, z);
            var outlet = new Vector3(7.34f, RackFlowY, z);
            var riser = new Vector3(ReturnGrilleX, 2.10f, z);
            return
            [
                new(SupplyUnitTop(unit), SupplyUnitBend(unit), Zone.UnitSupply, .10f),
                new(SupplyUnitBend(unit), SupplyJunction, Zone.MainSupply, .28f),
                new(SupplyJunction, SupplyBranch, Zone.MainSupply, .30f),
                new(SupplyBranch, RackBranch(z), Zone.RackSupply, .115f),
                new(RackBranch(z), RackDiffuser(z), Zone.RackSupply, .115f),
                new(RackDiffuser(z), new Vector3(5.78f, RackFlowY, z), Zone.ColdAisle, .40f),
                new(new Vector3(5.78f, RackFlowY, z), inlet, Zone.ColdAisle, .32f),
                new(inlet, outlet, Zone.Rack, .30f),
                new(outlet, riser, Zone.HotAisle, .36f),
                new(riser, RackGrille(z), Zone.HotAisle, .36f),
                new(RackGrille(z), RackCollector(z), Zone.RackReturn, .13f),
                new(RackCollector(z), ReturnCorner, Zone.MainReturn, .31f),
                new(ReturnCorner, ReturnJunction, Zone.MainReturn, .33f),
                new(ReturnJunction, ReturnUnitBend(unit), Zone.MainReturn, .31f),
                new(ReturnUnitBend(unit), ReturnUnitTop(unit), Zone.UnitReturn, .11f)
            ];
        }

        internal static void Ensure(Document room)
        {
            foreach (string obsolete in new[] { "CRAC_ReturnDrop", "CRAC_ReturnConnection", "Supply_Riser" })
                room.FindVisualByName(obsolete)?.Delete();
            foreach (var duct in Ducts)
            {
                var middle = (duct.Start + duct.End) / 2;
                var span = Vector3.Abs(duct.End - duct.Start);
                FinishBox(room, duct.Name, span.X + duct.Size, span.Z + duct.Size, span.Y + duct.Size,
                    middle.X, middle.Z, middle.Y, duct.Color);
            }
            for (int rack = 0; rack < 4; rack++)
            {
                float z = (float)RackCenter(rack);
                string prefix = $"Return_Grille_{rack + 1:00}";
                FinishBox(room, prefix, .027, .40, .035, ReturnGrilleX - .165, z, ReturnMouthY, Frame);
                FinishBox(room, prefix + "_Right", .027, .40, .035, ReturnGrilleX + .165, z, ReturnMouthY, Frame);
                // Keep the mouth open between the two side rails and the grille slats.
                for (int slat = -3; slat <= 3; slat++)
                    FinishBox(room, $"{prefix}_Slat_{slat + 3}", .303, .013, .019, ReturnGrilleX,
                        z + slat * .055, ReturnMouthY, Metal);
            }
        }

        internal static void SetCutaway(Document room, bool visible)
        {
            foreach (var duct in Ducts)
                if (room.FindVisualByName(duct.Name) is BoxVisual box)
                    box.Material.Transparency = visible ? .82 : 0;
        }
    }
}
