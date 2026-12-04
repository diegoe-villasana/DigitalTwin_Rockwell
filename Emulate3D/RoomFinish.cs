using System.Drawing;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private const double FinishedFloor = .6175;
    private static readonly Color WallFinish = Color.FromArgb(198, 207, 214);
    private static readonly Color Plinth = Color.FromArgb(63, 78, 90);
    private static readonly Color Trim = Color.FromArgb(132, 151, 163);
    private static readonly Color Tread = Color.FromArgb(88, 102, 112);
    private static readonly Color Safety = Color.FromArgb(228, 184, 80);
    private static readonly (string Name, double Offset)[] MovingDoorParts =
    {
        ("AccessDoor", 0), ("AccessDoor_Window", 0), ("Finish_Door_WindowTrim", 0),
        ("Finish_Door_KickPlate", 0), ("Finish_Door_Handle", -.32), ("Finish_Door_HandleMount", -.32)
    };
    private static readonly (string Name, double AlongWall, double Height, double Size)[] TelemetryLabels =
    {
        ("Room_Title", -2.43, 2.58, .15), ("Dashboard_Status", -2.43, 2.36, .095),
        ("Dashboard_Temperatures", -2.43, 2.14, .10), ("Dashboard_Airflow", .32, 2.14, .10),
        ("Dashboard_Sequence", -2.43, 1.59, .075), ("Dashboard_PLC", -2.43, 1.42, .075),
        ("Map_Legend", -2.43, 1.16, .065)
    };
    private static readonly string[] TelemetryPieces =
        { "Telemetry_Panel", "Telemetry_Accent", "Telemetry_Base", "Finish_Telemetry_MountLeft", "Finish_Telemetry_MountRight" };

    private static BoxVisual FinishBox(Document d, string name, double width, double depth, double height,
        double x, double y, double z, Color color)
    {
        var box = d.FindVisualByName(name) as BoxVisual ?? Box(d, name, width, depth, height, x, y, z, color);
        box.Width = width;
        box.Depth = depth;
        box.Height = height;
        box.LocationX = x;
        box.LocationZ = y;
        box.LocationY = z;
        box.Color = color;
        return box;
    }

    private static void FinishRoom(Document d)
    {
        foreach (string name in new[] { "Finish_ServiceBench_Top", "Finish_BenchLeg_0", "Finish_BenchLeg_1",
            "Finish_BenchShelf", "Finish_ServiceToolCase", "Finish_ServiceToolCase_Handle", "Finish_ServiceTerminal_Base",
            "Finish_ServiceTerminal_Stem", "Finish_ServiceTerminal_Housing", "Finish_ServiceTerminal_Screen" })
            d.FindVisualByName(name)?.Delete();
        EnsurePowerDisplay(d);
        if (d.FindVisualByName("Finish_ArchitectureComplete") != null) return;
        FinishRaisedFloor(d);
        FinishEntrance(d);
        FinishServices(d);
        FinishRackFaces(d);
        RelocateTelemetry(d);

        // The sign is also the migration marker for older saved room models.
        var sign = Label(d, "Finish_ArchitectureComplete", "OLYMPUS  /  DATA CENTER", 3.20, 2.947, 3.18, .175);
        sign.Color = Color.FromArgb(221, 234, 240);
        sign.HorizontalAlign = HorizontalAlign.Left;
        sign.VerticalAlign = VerticalAlign.Top;
    }

    private static void FinishRaisedFloor(Document d)
    {
        Color[] tiles = { Color.FromArgb(157, 171, 181), Color.FromArgb(164, 178, 187), Color.FromArgb(171, 184, 192) };
        for (int col = 0; col < 16; col++)
        for (int row = 0; row < 10; row++)
        {
            var tile = d.FindVisualByName($"FloorCover_{col:00}_{row:00}") ?? d.FindVisualByName($"RoomTile_{col:00}_{row:00}");
            if (tile is BoxVisual box) box.Color = tiles[(col * 7 + row * 11) % tiles.Length];
        }

        // The perimeter closes the platform while the existing removable tiles still expose the CFD cutaway.
        foreach (int side in new[] { -1, 1 })
        {
            FinishBox(d, $"Finish_Plinth_Long_{side}", 9.68, .105, .61, 3.6, side * 3.025, .275, Plinth);
            FinishBox(d, $"Finish_Plinth_End_{side}", .105, 5.95, .61, 3.6 + side * 4.85, 0, .275, Plinth);
            FinishBox(d, $"Finish_FloorEdge_Long_{side}", 9.72, .075, .055, 3.6, side * 3.035, .59, Trim);
            FinishBox(d, $"Finish_FloorEdge_End_{side}", .075, 6.03, .055, 3.6 + side * 4.85, 0, .59, Trim);
            for (int i = 1; i < 8; i++)
                FinishBox(d, $"Finish_PlatformSeam_{side}_{i}", .009, .012, .48, -1.22 + i * 1.205, side * 3.081, .285, Frame);
        }
        if (d.FindVisualByName("ColdAisle_Band") is BoxVisual cold)
        {
            cold.Width = 1.16;
            cold.Color = Color.FromArgb(87, 137, 156);
        }
        if (d.FindVisualByName("HotAisle_Band") is BoxVisual hot)
            hot.Color = Color.FromArgb(157, 116, 90);
        for (int i = 0; i < 3; i++)
        for (int slat = 0; slat < 9; slat++)
            if (d.FindVisualByName($"Grille_{i}_{slat}") is BoxVisual old) old.Visible = false;
        foreach (string sign in new[] { "ColdAisle_Sign", "HotAisle_Sign", "ServiceArea_Sign" })
            if (d.FindVisualByName(sign) is TextVisual old) old.Visible = false;
        for (int rack = 1; rack <= 4; rack++)
        {
            double y = -1.2 + (rack - 1) * .8;
            FinishBox(d, $"Finish_Grate_{rack}", .54, .52, .016, 5.43, y, .629, Frame);
            for (int slat = 0; slat < 8; slat++)
                FinishBox(d, $"Finish_GrateSlat_{rack}_{slat}", .46, .022, .012, 5.43, y - .203 + slat * .058, .638, Trim);
        }
    }

    private static void FinishEntrance(Document d)
    {
        FinishBox(d, "AccessDoor", .955, .062, 2.179, .05, 2.913, FinishedFloor + 1.0895, Color.FromArgb(63, 82, 97));
        FinishBox(d, "AccessDoor_Frame", 1.02, .10, .07, .05, 2.97, 2.835, Frame);
        FinishBox(d, "Finish_Door_WindowTrim", .55, .082, .66, .05, 2.91, 2.16, Frame);
        FinishBox(d, "AccessDoor_Window", .46, .087, .56, .05, 2.91, 2.16, Color.FromArgb(127, 174, 191));
        FinishBox(d, "Finish_Door_KickPlate", .83, .071, .22, .05, 2.913, .77, Trim);
        FinishBox(d, "Finish_Door_HandleMount", .065, .09, .17, -.27, 2.913, 1.61, Frame);
        FinishBox(d, "Finish_Door_Handle", .15, .09, .035, -.27, 2.887, 1.64, Trim);
        FinishBox(d, "Finish_Door_Sill", 1.00, .27, .025, .05, 3.015, .605, Trim);
        FinishBox(d, "Finish_Door_Track", 2.09, .15, .11, .58, 2.865, 2.87, Frame);
        FinishBox(d, "Finish_Entry_SignBack", .71, .06, .19, .05, 2.946, 3.09, Frame);
        FinishBox(d, "Finish_Entry_ExteriorPlaque", .92, .052, .22, .05, 3.143, 3.10, Frame);
        var exteriorSign = Label(d, "Finish_Entry_ExteriorLabel", "DC-01   /   ACCESS", .05, 3.174, 3.10, .087);
        exteriorSign.RotationYDegrees = 180;
        FinishBox(d, "Finish_Entry_ExteriorReader", .105, .055, .19, -.60, 3.143, 1.73, Frame);
        if (d.FindVisualByName("AccessDoor_Label") is TextVisual sign)
        {
            sign.LocationX = .05;
            sign.LocationY = 3.09;
            sign.LocationZ = 2.909;
            sign.LineHeight = .093;
            sign.Text = "ACCESS 01";
        }
        // Three treads and an exterior landing rise in four equal steps to the threshold.
        const double ground = -.03;
        const double depth = .31;
        double rise = (FinishedFloor - ground) / 4;
        FinishBox(d, "Finish_Entry_Landing", 1.48, .895, FinishedFloor - ground, .05, 3.5975,
            (FinishedFloor + ground) / 2, Tread);
        for (int i = 0; i < 3; i++)
        {
            double height = (3 - i) * rise;
            double y = 4.045 + (i + .5) * depth;
            FinishBox(d, $"Finish_Entry_Step_{i}", 1.48, depth, height, .05, y, ground + height / 2, Tread);
            FinishBox(d, $"Finish_Entry_Nosing_{i}", 1.39, .045, .010, .05, y + depth / 2 - .031,
                ground + height + .005, Safety);
        }
        foreach (int side in new[] { -1, 1 })
        {
            double x = .05 + side * .69;
            foreach (double y in new[] { 3.27, 3.96 })
                FinishBox(d, $"Finish_Entry_RailPost_{side}_{y:F2}", .046, .046, .91, x, y, FinishedFloor + .455, Frame);
            FinishBox(d, $"Finish_Entry_Handrail_{side}", .060, .77, .055, x, 3.615, FinishedFloor + .92, Trim);
            FinishBox(d, $"Finish_Entry_Midrail_{side}", .035, .70, .035, x, 3.615, FinishedFloor + .48, Trim);
            double lowestTread = ground + rise;
            FinishBox(d, $"Finish_Entry_StairPost_{side}", .046, .046, .91, x, 4.84, lowestTread + .455, Frame);
            double upperRail = FinishedFloor + .92;
            double lowerRail = lowestTread + .92;
            double run = 4.84 - 3.99;
            var rail = FinishBox(d, $"Finish_Entry_StairRail_{side}", .060,
                Math.Sqrt(run * run + (upperRail - lowerRail) * (upperRail - lowerRail)), .055,
                x, (3.99 + 4.84) / 2, (upperRail + lowerRail) / 2, Trim);
            rail.RotationXDegrees = Math.Atan2(upperRail - lowerRail, run) * 180 / Math.PI;
        }
        PositionDoor(d, false);
    }

    private static void PositionDoor(Document d, bool open)
    {
        double center = open ? 1.10 : .05;
        foreach (var (name, offset) in MovingDoorParts)
            if (d.FindVisualByName(name) is BoxVisual part) part.LocationX = center + offset;
    }

    private static void FinishServices(Document d)
    {
        foreach (string wall in new[] { "Wall_North", "Wall_East", "Access_Wall_Left", "Access_Wall_Lintel" })
            if (d.FindVisualByName(wall) is BoxVisual panel) panel.Color = WallFinish;
        FinishBox(d, "Finish_North_BaseTrim", 7.86, .04, .14, 4.51, 2.975, .688, Plinth);
        FinishBox(d, "Finish_East_BaseTrim", .04, 6.0, .14, 8.375, 0, .688, Plinth);
        FinishBox(d, "Finish_North_PanelBand", 7.86, .035, .43, 4.51, 2.975, 3.105, Plinth);
        for (int i = 0; i < 5; i++)
            FinishBox(d, $"Finish_WallPanelSeam_{i}", .016, .014, 1.89, 1.25 + i * 1.40, 2.99, 1.69, Trim);

        FinishBox(d, "Finish_ElectricalCabinet", .65, .45, 1.73, 4.02, 2.69, 1.4825, Color.FromArgb(122, 142, 154));
        FinishBox(d, "Finish_ElectricalCabinet_Door", .60, .038, 1.61, 4.02, 2.45, 1.49, Color.FromArgb(150, 167, 177));
        FinishBox(d, "Finish_ElectricalCabinet_Handle", .04, .041, .21, 3.79, 2.415, 1.48, Frame);
        FinishBox(d, "Finish_ElectricalCabinet_Plate", .37, .015, .115, 4.05, 2.424, 2.04, Frame);
        Label(d, "Finish_ElectricalCabinet_Label", "POWER", 4.05, 2.414, 2.04, .063);

        // Put each light against a rail and tie the rails back to the perimeter.
        FinishBox(d, "Finish_LightingRail", 8.90, .13, .09, 3.58, 2.24, 3.83, Trim);
        foreach (double x in new[] { -.82, 3.64, 7.98 })
            FinishBox(d, $"Finish_LightingRailSupport_{x:F2}", .10, .79, .09, x, 2.66, 3.83, Metal);
        for (int n = 0; n < 4; n++)
            FinishBox(d, $"CeilingLight_{n}", 1.43, .115, .035, .53 + n * 2, 2.24, 3.77, Color.FromArgb(231, 244, 250));
        foreach (double x in new[] { 1.44, 4.68 })
        {
            FinishBox(d, $"Finish_ReturnHanger_{x:F2}", .055, .055, .30, x, 2.24, 3.65, Metal);
            FinishBox(d, $"Finish_SupplySupport_{x:F2}", .075, .075, 2.68, x, -2.90, 1.9575, Metal);
            FinishBox(d, $"Finish_SupplyArm_{x:F2}", .075, .67, .065, x, -2.60, 3.2375, Metal);
        }
        // Support and finish the existing branch ducts without moving their four diffusers.
        for (int rack = 1; rack <= 4; rack++)
        {
            double y = -1.2 + (rack - 1) * .8;
            FinishBox(d, $"Finish_DiffuserCollar_{rack}", .305, .355, .035, 5.45, y, 2.955, Trim);
            for (int slat = 0; slat < 5; slat++)
                FinishBox(d, $"Finish_DiffuserSlat_{rack}_{slat}", .266, .013, .015, 5.45, y - .112 + slat * .056, 2.821, Frame);
        }
        if (d.FindVisualByName("Return_Label") is TextVisual label)
        {
            label.LocationZ = 2.151;
            label.LocationY = 3.40;
        }
    }

    private static void FinishRackFaces(Document d)
    {
        for (int rack = 1; rack <= 4; rack++)
        {
            double y = RackCenterZ(rack);
            FinishBox(d, $"Finish_RackPlinth_{rack}", 1.16, .63, .061, 6.63, y, FinishedFloor + .0305, Plinth);
            FinishBox(d, $"Finish_RackTop_{rack}", 1.17, .65, .047, 6.63, y, 2.68, Plinth);
            FinishBox(d, $"Finish_RackTrayPost_{rack}", .07, .07, .373, 6.65, y, 2.882, Metal);
            FinishBox(d, RackDoorName(rack), .048, RackRearDoorWidth, 1.92, RackRearDoorX, y, 1.65, Frame);
            FinishBox(d, $"Finish_RackRearInset_{rack}", .012, .455, 1.63, 7.253, y, 1.64, Plinth);
            FinishBox(d, $"Finish_RackRearLatch_{rack}", .033, .035, .16, 7.268, y + .23, 1.74, Trim);
            foreach (int side in new[] { -1, 1 })
                FinishBox(d, $"Finish_RackFrontStile_{rack}_{side}", .052, .036, 1.97, 6.067, y + side * .296, 1.66, Trim);
            for (int vent = 0; vent < 10; vent++)
            {
                FinishBox(d, $"Finish_RackRearVent_{rack}_{vent}", .009, .365, .035, 7.263, y, .94 + vent * .145, Frame);
                FinishBox(d, $"Finish_RackBlankVent_{rack}_{vent}", .012, .38, .015, 6.115, y, 1.64 + vent * .089, Plinth);
            }
        }
    }

    private static void RelocateTelemetry(Document d)
    {
        const double wallFace = 8.52;
        foreach (var (name, width, depth, height, z, color) in new[]
        {
            ("Telemetry_Panel", 5.40, .075, 1.80, 1.78, Color.FromArgb(18, 29, 40)),
            ("Telemetry_Accent", 5.40, .08, .025, 2.69, Cyan),
            ("Telemetry_Base", 5.46, .14, .10, .86, Metal)
        })
        {
            var box = FinishBox(d, name, width, depth, height, wallFace + .10, 0, z, color);
            box.RotationYDegrees = -90;
        }
        FinishBox(d, "Finish_Telemetry_MountLeft", .14, .12, 1.54, wallFace + .035, -2.04, 1.78, Frame);
        FinishBox(d, "Finish_Telemetry_MountRight", .14, .12, 1.54, wallFace + .035, 2.04, 1.78, Frame);
        foreach (var (name, alongWall, height, size) in TelemetryLabels)
        {
            if (d.FindVisualByName(name) is not TextVisual label) continue;
            label.LocationX = wallFace + .165;
            label.LocationZ = alongWall;
            label.LocationY = height;
            label.RotationYDegrees = -90;
            label.LineHeight = size;
            label.HorizontalAlign = HorizontalAlign.Left;
            label.VerticalAlign = VerticalAlign.Top;
        }
        for (int i = 0; i < 16; i++)
        {
            if (d.FindVisualByName($"Temperature_Key_{i}") is not BoxVisual key) continue;
            key.LocationX = wallFace + .174;
            key.LocationZ = .28 + i * .105;
            key.LocationY = 1.10;
            key.RotationYDegrees = -90;
        }
    }

    private static void ShowTelemetry(Visual controller)
    {
        bool visible = OperatingVisuals(controller) && Get<bool>(controller, "View_TelemetryPanel", false);
        var d = controller.Document;
        void SetVisible(string name)
        {
            switch (d.FindVisualByName(name))
            {
                case BoxVisual box when box.Visible != visible: box.Visible = visible; break;
                case TextVisual label when label.Visible != visible: label.Visible = visible; break;
            }
        }
        foreach (string name in TelemetryPieces) SetVisible(name);
        foreach (var entry in TelemetryLabels) SetVisible(entry.Name);
        for (int i = 0; i < 16; i++) SetVisible($"Temperature_Key_{i}");
    }

    private static void SetRoomCamera(Camera camera, bool entrance)
    {
        var position = entrance ? (-4.3f, 4.0f, 8.3f) : (-7.0f, 9.2f, -14.0f);
        var target = entrance ? (.2f, 1.25f, 3.1f) : (3.6f, 1.65f, .30f);
        SetCameraPose(camera, position, target);
    }

    private static void SetCameraPose(Camera camera, (float, float, float) position, (float, float, float) target)
    {
        foreach (var (name, point) in new[] { ("Position", position), ("Target", target) })
        {
            var property = camera.GetType().GetProperty(name)!;
            property.SetValue(camera, Activator.CreateInstance(property.PropertyType, point.Item1, point.Item2, point.Item3));
        }
    }

    private static void FrameRoomPhoto(Document d, bool entrance = false) => SetRoomCamera(d.App.Camera, entrance);

    private static void SaveRoomPhotoViews(Document d)
    {
        foreach (var (name, entrance) in new[] { ("Default View", false), ("Entrance detail", true) })
        {
            var camera = new Camera();
            SetRoomCamera(camera, entrance);
            d.Cameras[name] = camera;
        }
        var powerCamera = new Camera();
        SetCameraPose(powerCamera, (4.02f, 1.74f, .91f), (4.02f, 1.69f, 2.39f));
        d.Cameras["Power cabinet"] = powerCamera;
        FrameRoomPhoto(d);
    }
}
