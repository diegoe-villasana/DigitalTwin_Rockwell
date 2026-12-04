using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private const double RackRearDoorX = 7.225;
    private const double RackRearDoorWidth = .56;

    private static double RackCenterZ(int rack) => -1.2 + (rack - 1) * .8;
    private static string RackDoorName(int rack) => $"Finish_RackRearDoor_{rack}";

    private static void EnsureRackDoorControls(Document document)
    {
        for (int rack = 1; rack <= 4; rack++)
        {
            if (document.FindVisualByName(RackDoorName(rack)) is not BoxVisual door) continue;
            if (!door.CustomPropertyDefined("Open_Command"))
                door.AddCustomProperty("Open_Command", typeof(bool), false, "02 Simulation inputs");
            DefineInspection(door, "Door_Open", false);
        }
    }

    private sealed class RackRearDoor
    {
        private const double OpenAngle = 90;
        private readonly BoxVisual leaf;
        private readonly double hingeZ;
        private readonly List<(BoxVisual Part, double X, double Z)> parts;
        private bool? positionedOpen;

        private RackRearDoor(Document document, BoxVisual leaf, int rack)
        {
            this.leaf = leaf;
            double center = RackCenterZ(rack);
            hingeZ = center - RackRearDoorWidth / 2;
            parts = [(leaf, RackRearDoorX, center)];
            AddPart($"Finish_RackRearInset_{rack}", 7.253, center);
            AddPart($"Finish_RackRearLatch_{rack}", 7.268, center + .23);
            for (int vent = 0; vent < 10; vent++)
                AddPart($"Finish_RackRearVent_{rack}_{vent}", 7.263, center);

            void AddPart(string name, double x, double z)
            {
                if (document.FindVisualByName(name) is BoxVisual part) parts.Add((part, x, z));
            }
        }

        public static RackRearDoor? Find(Document document, int rack) =>
            document.FindVisualByName(RackDoorName(rack)) is BoxVisual leaf ? new(document, leaf, rack) : null;

        public bool Update()
        {
            bool open = Get<bool>(leaf, "Open_Command", false);
            if (positionedOpen != open)
            {
                // Rotate the leaf and its hardware together about the fixed hinge at the rack edge.
                foreach (var (part, x, z) in parts)
                {
                    part.LocationX = open ? RackRearDoorX + (z - hingeZ) : x;
                    part.LocationZ = open ? hingeZ - (x - RackRearDoorX) : z;
                    part.RotationYDegrees = open ? OpenAngle : 0;
                }
                DefineInspection(leaf, "Door_Open", open);
                positionedOpen = open;
            }
            return Get<bool>(leaf, "Door_Open", false);
        }
    }
}
