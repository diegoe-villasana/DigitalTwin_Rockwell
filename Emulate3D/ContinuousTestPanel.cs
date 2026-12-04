using System.Drawing;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private const string ContinuousPanelName = "Continuous_Test_Panel";
    private const string ContinuousMaster = "Enable_random_tests";
    private ContinuousScenario? scenarios;
    private double scenarioTime;
    private static readonly string[] ScenarioSwitches =
        ["User_spikes", "Server_fails", "Door_left_open", "Outdoor_heat_influx", "Both_HVACs_fail"];

    private static Visual EnsureContinuousPanel(Visual controller)
    {
        var document = controller.Document;
        var panel = document.FindVisualByName(ContinuousPanelName) as BoxVisual ??
            Box(document, ContinuousPanelName, .01, .01, .01, 0, 0, 0, Color.Transparent);
        panel.Visible = false;
        Add(panel, ContinuousMaster, typeof(bool), false, "00 Master");
        foreach (string name in ScenarioSwitches) Add(panel, name, typeof(bool), false, "01 Event switches");
        Add(panel, "Gap_min_minutes", typeof(float), 1f, "02 Timing in simulation minutes");
        Add(panel, "Gap_max_minutes", typeof(float), 1000f, "02 Timing in simulation minutes");
        Add(panel, "Duration_min_minutes", typeof(float), 1f, "02 Timing in simulation minutes");
        Add(panel, "Duration_max_minutes", typeof(float), 30f, "02 Timing in simulation minutes");
        Add(panel, "Server_duration_max_minutes", typeof(float), 1000f, "02 Timing in simulation minutes");
        Add(panel, "Extra_users", typeof(int), 500, "03 Event size and recording");
        Add(panel, "Extra_IT_load_kW", typeof(float), 12f, "03 Event size and recording");
        Add(panel, "Outdoor_temperature_increase_C", typeof(float), 8f, "03 Event size and recording");
        Add(panel, "Random_seed_0_for_new_seed", typeof(int), 0, "03 Event size and recording");
        Add(panel, "History_sample_seconds", typeof(float), 10f, "03 Event size and recording");
        ResetContinuousReadouts(panel);
        return panel;
    }

    private static void ResetContinuousReadouts(Visual panel)
    {
        Readout(panel, "Status", "Ready for Play in Local or Echo mode");
        Readout(panel, "Active_events", "None");
        Readout(panel, "Minutes_until_next_event", "--");
        Readout(panel, "Events_started", 0);
        Readout(panel, "Seed_used", "--");
    }

    private void AdvanceContinuousTests(Visual panel, ExternalPlant plant, bool live, bool local)
    {
        var sequence = scenarios!;
        bool enabled = Get<bool>(panel, ContinuousMaster, false);
        var switches = ScenarioSwitches.Select(name => Get<bool>(panel, name, false)).ToArray();
        double Number(string name, double min, double max, double fallback) => PanelNumber(panel, name, min, max, fallback);
        double gap = Number("Gap_min_minutes", 1, 1000, 1);
        double duration = Number("Duration_min_minutes", 1, 1000, 1);
        sequence.Advance(plant.Time, enabled, switches, Get<int>(panel, "Random_seed_0_for_new_seed", 0),
            gap, Number("Gap_max_minutes", 1, 1000, 1000), duration, Number("Duration_max_minutes", 1, 1000, 30),
            Number("Server_duration_max_minutes", 1, 1000, 1000), Number("Extra_IT_load_kW", 0, 80, 12),
            Math.Clamp(Get<int>(panel, "Extra_users", 500), 0, 1000000),
            Number("Outdoor_temperature_increase_C", 0, 30, 8), LogScenarioEvent);
        if (runHistory is { } history)
            history.SampleInterval = enabled ? Number("History_sample_seconds", 1, 60, 10) : 1;
        bool any = switches.Any(value => value);
        string mode = local ? "Local" : "Echo";
        Readout(panel, "Status", !enabled ? "Panel off" : !any ? "Enable at least one event switch" :
            !live ? $"Waiting for {mode} plant clock" : $"Scheduling continuously - {mode}");
        string active = sequence.ActiveText;
        Readout(panel, "Active_events", active.Length == 0 ? "None" : active);
        Readout(panel, "Minutes_until_next_event", sequence.NextStart is double next ?
            FormattableString.Invariant($"{Math.Max(0, next - plant.Time) / 60:F2}") : "--");
        Readout(panel, "Events_started", sequence.Started);
        Readout(panel, "Seed_used", sequence.Seed == 0 ? "--" : sequence.Seed.ToString());
    }

    private bool HvacFault(Visual controller, Visual panel, int hvac) =>
        scenarios?.HvacFault == true || ScenarioFlag(controller, panel, $"Test_HVAC{hvac}_Fault");

    private void LogScenarioEvent(ScenarioEvent scenario, double time, string state) =>
        runHistory?.Scenario(scenario, time, state, scenarios?.Seed ?? 0);

    private void AddScenarioReadings(Dictionary<string, object?> readings)
    {
        var sequence = scenarios;
        readings["Extra_Simulated_Users"] = sequence?.Users ?? 0;
        readings["Random_IT_Load_Request_kW"] = sequence?.Load ?? 0;
        readings["Random_Server_Failed"] = sequence?.FailedServer >= 0 ? 1 : 0;
        readings["Random_Door_Open"] = sequence?.DoorOpen == true ? 1 : 0;
        readings["Random_Both_HVAC_Failed"] = sequence?.HvacFault == true ? 1 : 0;
        readings["Random_Outdoor_Heat_Increase_C"] = sequence?.Heat ?? 0;
    }
}
