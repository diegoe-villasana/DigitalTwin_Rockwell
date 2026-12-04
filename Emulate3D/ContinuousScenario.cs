namespace Demo3D.Components;

internal enum ScenarioKind { UserSpike, ServerFails, DoorLeftOpen, OutdoorHeat, BothHvacFail }

internal readonly record struct ScenarioEvent(long Id, ScenarioKind Kind, double Start, double Due, int Server,
    double Amount, int Users)
{
    public string Target => Kind switch
    {
        ScenarioKind.ServerFails => $"Rack {Server / ExternalPlant.ServersPerRack + 1}, Server {Server % ExternalPlant.ServersPerRack + 1:00}",
        ScenarioKind.UserSpike => "IT load across four racks",
        ScenarioKind.DoorLeftOpen => "Room access door",
        ScenarioKind.OutdoorHeat => "Outdoor air",
        _ => "HVAC 1 and HVAC 2"
    };
    public string Units => Kind == ScenarioKind.UserSpike ? "kW requested" : Kind == ScenarioKind.OutdoorHeat ? "°C added" : "";
}

internal sealed class ContinuousScenario
{
    internal static readonly ScenarioKind[] Kinds = Enum.GetValues<ScenarioKind>();
    private readonly ScenarioEvent?[] active = new ScenarioEvent?[Kinds.Length];
    private readonly double?[] next = new double?[Kinds.Length];
    private readonly int[] serverOrder = Enumerable.Range(0, 4 * ExternalPlant.ServersPerRack).ToArray();
    private int serverCursor;
    private Random? random;
    private long serial;
    public double Time { get; private set; }
    public int Seed { get; private set; }
    public int Started => checked((int)Math.Min(serial, int.MaxValue));
    public int FailedServer => Current(ScenarioKind.ServerFails)?.Server ?? -1;
    public bool DoorOpen => Current(ScenarioKind.DoorLeftOpen).HasValue;
    public bool HvacFault => Current(ScenarioKind.BothHvacFail).HasValue;
    public double Heat => Current(ScenarioKind.OutdoorHeat)?.Amount ?? 0;
    public double Load => Current(ScenarioKind.UserSpike)?.Amount ?? 0;
    public int Users => Current(ScenarioKind.UserSpike)?.Users ?? 0;
    public double? NextStart => next.Min();
    public string ActiveText => string.Join(" | ", active.OfType<ScenarioEvent>().Select(e => $"{e.Kind}: {e.Target}"));
    private ScenarioEvent? Current(ScenarioKind kind) => active[(int)kind];

    public void Advance(double time, bool master, bool[] enabled, int seed, double minimumGap, double maximumGap,
        double minimumDuration, double maximumDuration, double maximumServerDuration, double load, int users, double heat,
        Action<ScenarioEvent, double, string> record)
    {
        Time = time;
        if (master && random == null)
        {
            Seed = seed == 0 ? Random.Shared.Next(1, int.MaxValue) : seed;
            random = new Random(Seed);
        }
        foreach (var kind in Kinds)
        {
            int i = (int)kind;
            if (!master || !enabled[i])
            {
                Clear(i, master ? "Switch off" : "Panel off", record);
                continue;
            }
            if (active[i] is ScenarioEvent current)
            {
                if (time < current.Due) continue;
                Clear(i, "Completed", record);
            }
            next[i] ??= time + Draw(minimumGap, maximumGap);
            if (time < next[i]) continue;
            double duration = Draw(minimumDuration, kind == ScenarioKind.ServerFails ? maximumServerDuration : maximumDuration);
            int server = kind == ScenarioKind.ServerFails ? DrawServer() : -1;
            double amount = kind == ScenarioKind.UserSpike ? load : kind == ScenarioKind.OutdoorHeat ? heat : 0;
            var started = new ScenarioEvent(++serial, kind, time, time + duration, server, amount,
                kind == ScenarioKind.UserSpike ? users : 0);
            active[i] = started;
            next[i] = null;
            record(started, time, "Started");
        }
    }

    public void Finish(double time, Action<ScenarioEvent, double, string> record)
    {
        Time = time;
        foreach (var kind in Kinds) Clear((int)kind, "Run stopped", record);
    }

    private double Draw(double minimum, double maximum) => 60 * (minimum + (Math.Max(minimum, maximum) - minimum) * random!.NextDouble());

    private int DrawServer()
    {
        if (serverCursor == 0) random!.Shuffle(serverOrder.AsSpan());
        int server = serverOrder[serverCursor];
        serverCursor = (serverCursor + 1) % serverOrder.Length;
        return server;
    }

    private void Clear(int index, string reason, Action<ScenarioEvent, double, string> record)
    {
        if (active[index] is ScenarioEvent current) record(current, Time, reason);
        active[index] = null;
        next[index] = null;
    }
}
