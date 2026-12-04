using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private RunHistory? runHistory;
    private const string HistoryFolderProperty = "Carpeta_del_historial";

    private void BeginRunHistory(Visual controller)
    {
        EndRunHistory(controller, "Nuevo Play");
        string? configured = Environment.GetEnvironmentVariable("OLYMPUS_HISTORY_ROOT");
        if (configured == "off" || (configured == null &&
            Environment.GetEnvironmentVariable("OLYMPUS_CLI_TEST") == "1")) return;

        try
        {
            string? project = Environment.GetEnvironmentVariable("OLYMPUS_ROOT");
            string root = configured ?? (string.IsNullOrEmpty(project)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Olympus", "Corridas")
                : Path.Combine(project, "output", "Corridas"));
            runHistory = new RunHistory(root);
            DefineInspection(controller, HistoryFolderProperty, runHistory.Folder);
            Trace("HISTORY_PLAY " + runHistory.Folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace("HISTORY_ERROR " + error.Message);
        }
    }

    private void EndRunHistory(Visual controller, string reason)
    {
        var history = runHistory;
        scenarios?.Finish(scenarioTime, LogScenarioEvent);
        scenarios = null;
        runHistory = null;
        if (history == null) return;
        try
        {
            history.Complete(reason);
            DefineInspection(controller, HistoryFolderProperty, history.Folder);
            Trace("HISTORY_STOP " + history.Folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace("HISTORY_ERROR " + error.Message);
        }
    }

    private void RecordCfdHistory(Visual visual)
    {
        if (runHistory == null) return;
        var readings = new Dictionary<string, object?>
        {
            ["MATLAB_Time_s"] = Get<double>(visual,"MATLAB_Time_s",0),
            ["External_Supply_C"] = Get<double>(visual,"CRAC_SupplyTemp_C",22),
            ["HVAC1_PWM_pct"] = Get<double>(visual,"CRAC_Fan_PWM",0),
            ["CRAC_Flow_m3s"] = Get<double>(visual,"CRAC_Flow_m3s",0),
            ["Sim_ThermalAlarm"] = Get<bool>(visual,"Sim_ThermalAlarm",false)
        };
        for(int rack=1;rack<=4;rack++)
            foreach(string signal in new[]{"CPU1_C","CPU2_C","Inlet_C","Outlet_C","Supply_m3s","Demand_m3s","Power_W","Recirculation"})
            {
                string name = $"R{rack}_{signal}";
                readings[name] = Get<double>(visual,name,0);
            }
        runHistory.Sample(Get<double>(visual,"CFD_Time_s",0),"MATLAB/Ubuntu CFD",true,readings);
    }
}

internal sealed class RunHistory
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly string log;
    private StreamWriter? writer;
    private double sampledAt = -1;
    public string Folder { get; }
    public double SampleInterval { get; set; } = 1;
    public bool ReadyForSample => writer != null && clock.Elapsed.TotalSeconds - sampledAt >= SampleInterval;

    public RunHistory(string root)
    {
        var start = DateTimeOffset.Now;
        Folder = Path.Combine(root, start.ToString("yyyy-MM-dd_HH-mm-ss-fff") + "_" +
            Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Folder);
        log = Path.Combine(Folder, "Eventos_y_muestras.jsonl");
        writer = new StreamWriter(log, append: false, new UTF8Encoding(false)) { AutoFlush = true };
        Write("Play", start, null);
    }

    public void Sample(double simulationSeconds, string mode, bool thermalValid, Dictionary<string, object?> values)
    {
        if (writer == null) return;
        try
        {
            sampledAt = clock.Elapsed.TotalSeconds;
            Write("Muestra", DateTimeOffset.Now, new { simulationSeconds, mode, thermalValid, values });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            writer?.Dispose();
            writer = null;
            Debug.WriteLine(error);
        }
    }

    public void Scenario(ScenarioEvent item, double simulationSeconds, string state, int seed)
    {
        if (writer == null) return;
        try
        {
            Write("Scenario", DateTimeOffset.Now, new {id = item.Id, type = item.Kind.ToString(), target = item.Target,
                amount = item.Amount, units = item.Units, users = item.Users,
                simulationSeconds, plannedEndSeconds = item.Due, state, seed});
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            writer?.Dispose();
            writer = null;
            Debug.WriteLine(error);
        }
    }

    public void Complete(string reason)
    {
        if (writer != null)
        {
            try { Write("Stop", DateTimeOffset.Now, new { reason }); }
            finally { writer.Dispose(); writer = null; }
        }
        // Export outside the simulator loop so stopping does not block navigation.
        _ = Task.Run(() =>
        {
            try { RunWorkbook.Create(log, Path.Combine(Folder, "Olympus_Corrida.xlsx")); }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(Folder, "Error_de_exportacion.txt"), error.ToString());
            }
        });
    }

    private void Write(string kind, DateTimeOffset time, object? payload) =>
        writer!.WriteLine(JsonSerializer.Serialize(new
        {
            kind, local = time.ToString("O"), utc = time.UtcDateTime.ToString("O"),
            elapsedSeconds = Math.Round(clock.Elapsed.TotalSeconds, 3), payload
        }));
}
