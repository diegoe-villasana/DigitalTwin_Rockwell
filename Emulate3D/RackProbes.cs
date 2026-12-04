using System.Drawing;
using Demo3D.TagServer;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private const string ProbeValidTag = "Olympus_Rack_Probes_Valid";
    private const string ProbeEchoEnabled = "Rack_Probes_To_Echo";
    private const string ProbeCategory = "Rack temperature probes";

    private const int FaceBand = 1;
    private const double FaceHeight = (FaceBand + .5) * RackAirField.BandHeightM;
    private enum ProbeFace { Front, Rear, Top, Side, Above, Ceiling }
    // Underside of Room_Roof (centre 3.92 m, 0.14 m thick) in Emulate3D Y.
    private const double CeilingUndersideY = 3.85;
    private const double ProbeBodyHeight = .078;
    // The probe body hangs flush against the slab, above the row between racks 2 and 3.
    private const double CeilingProbeHeight = CeilingUndersideY - ProbeBodyHeight / 2 - FinishedFloor;

    private sealed record RackProbe(string Name, ProbeFace Face, int Rack, int AdjacentRack,
        double X, double RowPosition, double Height)
    {
        public double Temperature(ExternalPlant plant) => Face switch
        {
            ProbeFace.Front => plant.RackAir[Rack].Front[FaceBand],
            ProbeFace.Rear => plant.RackAir[Rack].Rear[FaceBand],
            ProbeFace.Top => plant.RackAir[Rack].Top,
            ProbeFace.Above => .25 * (plant.RackAir[Rack].Top + plant.RackAir[AdjacentRack].Top) + .5 * plant.Temperature,
            ProbeFace.Ceiling => plant.CeilingTemperatureRacks23,
            _ when AdjacentRack >= 0 => .5 * (SideAir(plant.RackAir[Rack]) + SideAir(plant.RackAir[AdjacentRack])),
            _ => .5 * (SideAir(plant.RackAir[Rack]) + plant.Temperature)
        };

        private static double SideAir(RackAirField air) => .5 * (air.Front[FaceBand] + air.Rear[FaceBand]);
    }

    private static readonly RackProbe[] RackProbes = Enumerable.Range(0, 4)
        .SelectMany(r => new[]
        {
            new RackProbe($"R{r + 1}_Probe_Front_C", ProbeFace.Front, r, -1, 6.041, RackCenter(r), FaceHeight),
            new RackProbe($"R{r + 1}_Probe_Rear_C", ProbeFace.Rear, r, -1, 7.298, RackCenter(r), FaceHeight),
            new RackProbe($"R{r + 1}_Probe_Top_C", ProbeFace.Top, r, -1, 6.48, RackCenter(r), 2.14)
        })
        // The 2–3 probe keeps its tag name for existing Studio 5000/OPC UA bindings but is ceiling-mounted.
        .Concat(Enumerable.Range(0, 3).Select(r => new RackProbe($"RackRow_Probe_Gap_{r + 1}{r + 2}_C",
            r == 1 ? ProbeFace.Ceiling : ProbeFace.Side, r, r + 1, 6.63, (RackCenter(r) + RackCenter(r + 1)) / 2,
            r == 1 ? CeilingProbeHeight : FaceHeight)))
        .Append(new RackProbe("RackRow_Probe_Left_C", ProbeFace.Side, 0, -1, 6.63, RackCenter(0) - .40, FaceHeight))
        .Append(new RackProbe("RackRow_Probe_Right_C", ProbeFace.Side, 3, -1, 6.63, RackCenter(3) + .40, FaceHeight))
        .Append(new RackProbe("RackRow_Probe_Above_C", ProbeFace.Above, 1, 2, 6.40, 0, 2.55))
        .ToArray();

    private static double RackCenter(int rack) => -1.2 + rack * .8;

    private static void EnsureRackProbes(Visual controller)
    {
        RemoveLegacyRackProbes(controller);
        Add(controller, ProbeEchoEnabled, typeof(bool), false, "Logix Echo I/O");
        Add(controller, ProbeValidTag, typeof(bool), false, ProbeCategory);
        foreach (var probe in RackProbes)
        {
            Add(controller, probe.Name, typeof(float), 22f, ProbeCategory);
            var part = FinishBox(controller.Document, probe.Name, .055, .072, ProbeBodyHeight, probe.X, probe.RowPosition,
                FinishedFloor + probe.Height, Color.Gray);
            DefineInspection(part, "Rack_Number", probe.Rack + 1);
            DefineInspection(part, "Adjacent_Rack_Number", probe.AdjacentRack + 1);
            DefineInspection(part, "Probe_Position", probe.AdjacentRack >= 0 && probe.Face == ProbeFace.Side ? "Shared side" : probe.Face.ToString());
            DefineInspection(part, "Height_Above_Floor_m", probe.Height);
            DefineInspection(part, "Air_Temperature_C", 22f);
            DefineInspection(part, "Studio5000_Tag", probe.Name);
        }
    }

    private static void RemoveLegacyRackProbes(Visual controller)
    {
        var connections = controller.Document.Connections;
        var server = connections?.FindServer(EchoLink.Name);
        for (int rack = 1; rack <= 4; rack++)
        foreach (string face in new[] { "Front", "Rear" })
        for (int band = 1; band <= RackAirField.Bands; band++)
        {
            string name = $"R{rack}_Probe_{face}_{band}_C";
            if (server?[name] is { } item)
                foreach (var binding in connections!.FindAllBindings(item).ToArray())
                    connections.Unbind(binding, true, true, Connections.UpdateType.Restore);
            if (controller.CustomPropertyDefined(name))
                controller.RemoveCustomProperty(name);
            controller.Document.FindVisualByName(name)?.Delete();
        }
    }

    private static void PublishRackProbes(Visual controller, ExternalPlant plant, bool valid)
    {
        bool showHeat = Get<bool>(controller, "Show_Heat_And_Flow", true);
        foreach (var probe in RackProbes)
        {
            float celsius = (float)probe.Temperature(plant);
            Set(controller, probe.Name, celsius);
            Inspect(controller, probe.Name, "Emulate3D rack air model", valid ? "Sampling" : "Held",
                valid, ("Air_Temperature_C", celsius));
            if (controller.Document.FindVisualByName(probe.Name) is BoxVisual part)
                part.Color = !showHeat || !valid ? Color.Gray : TemperatureColor(celsius);
        }
        Set(controller, ProbeValidTag, valid);
    }

    private static void ResetRackProbes(Visual controller)
    {
        Set(controller, ProbeValidTag, false);
        foreach (var probe in RackProbes)
            if (controller.Document.FindVisualByName(probe.Name) is BoxVisual part)
                part.Color = Color.Gray;
    }
}
