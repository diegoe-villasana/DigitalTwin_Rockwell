namespace Demo3D.Components;

// Reduced-order, synthetic room plant. No controller/PI logic is implemented here.
public sealed class ExternalPlant
{
    // Vertiv Liebert DSE DA150D, 60 Hz downflow. Installer/User Guide, Table 2.1.
    public const double NominalFlow = 20000 * .00047194745;
    public const double RhoCp = 1.204 * 1004.4;
    public const int ServersPerRack = 20;
    public const double RackRatedKw = 20;
    public const double VfdFullScaleHz = 60;
    public const double ServerRatedW = 1000;
    private const double RoomHeatCapacity = 1.2e6;
    private const double ServerHeatCapacity = 4500;
    private const double RackAirHeatCapacity = 30000;
    private const double RoomAirMass = 210;
    private const double EnvelopeConductance = 180;
    private const double LatentHeat = 2.45e6;
    private double humidityRatio = HumidityRatio(22, 40);
    public double Time { get; private set; }
    public double Temperature { get; private set; } = 22;
    public double Humidity => Math.Clamp(100 * (1013.25 * humidityRatio / (.62198 + humidityRatio)) / Saturation(Temperature), 0, 100);
    public double OutdoorTemperature { get; set; } = 29;
    public double OutdoorHumidity { get; set; } = 50;
    public bool DoorOpen { get; set; }
    public double EnvelopeHeatKw { get; private set; }
    public double InfiltrationAirflow => DoorOpen ? .30 : .025;
    public double CondensateKgPerHour { get; private set; }
    public double CoolingCop => Math.Clamp(3 - .045 * Math.Max(0, OutdoorTemperature - 30), 1.6, 3);
    public double[] Speed { get; } = new double[2];
    public double[] Flow { get; } = new double[2];
    public double[] Cooling { get; } = new double[2];
    public double[] LatentCooling { get; } = new double[2];
    public double[] OutletFlow { get; } = new double[4];
    public double[] Exhaust { get; } = {22,22,22,22};
    internal RackAirField[] RackAir { get; } = { new(), new(), new(), new() };
    internal CeilingAirLayer CeilingAirRacks23 { get; } = new();
    public double CeilingTemperatureRacks23 => CeilingAirRacks23.Temperature;
    private const double DesignRiseK = 12;
    public ServerThermalState[][] Servers { get; } = Enumerable.Range(0,4)
        .Select(_ => Enumerable.Range(0,ServersPerRack).Select(_ => new ServerThermalState()).ToArray()).ToArray();
    public double Supply { get; private set; } = 22;
    public double Return { get; private set; } = 22;
    public double Recirculation { get; private set; }
    public static double Saturation(double t) => 6.112 * Math.Exp(17.67*t/(t+243.5));

    public sealed class ServerThermalState
    {
        public double LoadFraction { get; set; } = 1;
        public bool Available { get; set; } = true;
        public double PowerW { get; internal set; }
        public double TemperatureC { get; internal set; } = 22;
        public double HeatToAirW { get; internal set; }
    }

    private static double HumidityRatio(double temp, double relativeHumidity)
    {
        double vapor = Saturation(temp) * relativeHumidity / 100;
        return .62198 * vapor / (1013.25 - vapor);
    }

    public double RequestedRackPower(int rack, double fullLoadKw, double extraKw = 0) =>
        Servers[rack].Sum(server => ServerDemand(server, fullLoadKw, extraKw));

    private static double ServerDemand(ServerThermalState server, double fullLoadKw, double extraKw) =>
        server.Available ? Math.Min(ServerRatedW / 1000, (Math.Min(RackRatedKw, fullLoadKw) * server.LoadFraction + extraKw) / ServersPerRack) : 0;

    internal void SetRoomTemperature(double temperature) => Temperature = temperature;

    internal void SetRoomHumidity(double relativeHumidity) => humidityRatio = HumidityRatio(Temperature, relativeHumidity);

    public void Step(double dt, double[] loads, double[] commands, bool[] run,
                     bool[] fault, double supplySetpoint, bool coolingPowered = true,
                     double[]? rackSettings = null, double extraKwPerRack = 0)
    {
        if (!double.IsFinite(dt) || dt <= 0 || dt > .25 || loads.Length != 4 ||
            commands.Length != 2 || run.Length != 2 || fault.Length != 2 ||
            loads.Any(x=>!double.IsFinite(x)||x<0||x>RackRatedKw+1e-9) || loads.Sum()>80+1e-9 ||
            commands.Any(x=>!double.IsFinite(x)||x<0||x>100) ||
            !double.IsFinite(supplySetpoint)||supplySetpoint<15||supplySetpoint>30 ||
            !double.IsFinite(OutdoorTemperature)||OutdoorTemperature< -20||OutdoorTemperature>60 ||
            !double.IsFinite(OutdoorHumidity)||OutdoorHumidity<0||OutdoorHumidity>100)
            throw new ArgumentException("Invalid plant input");
        double power=loads.Sum();
        for(int j=0;j<2;j++)
        {
            double target=run[j]&&!fault[j]?commands[j]:0;
            Speed[j]=coolingPowered?Speed[j]+(target-Speed[j])*(1-Math.Exp(-dt/8)):0;
            Flow[j]=NominalFlow*Speed[j]/100;
        }
        double q=Flow.Sum();
        double passiveRackHeat = 0;
        Span<double> localHeat = stackalloc double[4 * RackAirField.Bands];
        localHeat.Clear();
        for(int r=0;r<4;r++)
        {
            OutletFlow[r]=q*(loads[r]+2)/(power+8);
            double serverHeat = 0;
            double Weight(ServerThermalState server) => rackSettings != null ? ServerDemand(server, rackSettings[r], extraKwPerRack) :
                server.Available ? server.LoadFraction : 0;
            double totalWeight = Servers[r].Sum(Weight);
            double conductance = 8 + 24 * Math.Min(1,OutletFlow[r] / 1.2);
            for (int unit=0;unit<ServersPerRack;unit++)
            {
                var server=Servers[r][unit];
                server.PowerW = totalWeight > 0 ? loads[r]*1000*Weight(server)/totalWeight : 0;
                server.HeatToAirW = conductance*(server.TemperatureC-Temperature);
                server.TemperatureC += dt*(server.PowerW-server.HeatToAirW)/ServerHeatCapacity;
                serverHeat += server.HeatToAirW;
                localHeat[r*RackAirField.Bands+RackAirField.BandForServer(unit)] += server.HeatToAirW;
            }
            double passive = RhoCp*.06*(Exhaust[r]-Temperature);
            passiveRackHeat += passive;
            Exhaust[r]+=dt*(serverHeat-passive-RhoCp*OutletFlow[r]*(Exhaust[r]-Temperature))/RackAirHeatCapacity;
        }
        Return=q>.05?Enumerable.Range(0,4).Sum(r=>Exhaust[r]*OutletFlow[r])/q:Exhaust.Average();
        double condensation = 0;
        // Net DX capacities at 35 C outdoor ambient. Interpolate published return-air
        // ratings and clamp outside the table. Retain the model's hot-weather derating.
        double ratingFraction = Return <= 29.4 ? Math.Clamp((Return - 23.9) / (29.4 - 23.9), 0, 1)
            : Math.Clamp((Return - 29.4) / (35 - 29.4), 0, 1);
        double sensibleRating = Return <= 29.4 ? 133 + (162 - 133) * ratingFraction : 162 + (187 - 162) * ratingFraction;
        double totalRating = Return <= 29.4 ? 156 + (171 - 156) * ratingFraction : 171 + (187 - 171) * ratingFraction;
        double ambientFactor = 1 - .006 * Math.Max(0, OutdoorTemperature - 35);
        for(int j=0;j<2;j++)
        {
            bool coolingAvailable = coolingPowered && run[j] && !fault[j];
            double totalCapacity = coolingAvailable ? totalRating * ambientFactor : 0;
            double sensibleCapacity = coolingAvailable ? sensibleRating * ambientFactor : 0;
            double moisture = 1.204*Flow[j]*Math.Max(0,humidityRatio-HumidityRatio(supplySetpoint,100));
            LatentCooling[j] = Math.Min(totalCapacity * .25, moisture * LatentHeat / 1000);
            condensation += LatentCooling[j]*1000/LatentHeat;
            double sensibleAvailable = Math.Min(sensibleCapacity, totalCapacity - LatentCooling[j]);
            Cooling[j] = Math.Min(sensibleAvailable, Math.Max(0, RhoCp * Flow[j] * (Return - supplySetpoint) / 1000));
        }
        Supply=q>.05?Return-Cooling.Sum()*1000/(RhoCp*q):Temperature;
        // Provisional 12 K rack air-rise design point. Insufficient delivery
        // mixes hot return into the cold aisle; a fan-only command must affect inlet temperature.
        double demand=power*1000/(RhoCp*DesignRiseK);
        Recirculation=demand>0?Math.Clamp(1-q/demand,0,.8):0;
        double mixedSupply=(1-Recirculation)*Supply+Recirculation*Return;
        EnvelopeHeatKw=(EnvelopeConductance+RhoCp*InfiltrationAirflow)*(OutdoorTemperature-Temperature)/1000;
        Temperature+=dt*(RhoCp*q*(mixedSupply-Temperature)+passiveRackHeat+EnvelopeHeatKw*1000)/RoomHeatCapacity;
        for (int r=0;r<RackAir.Length;r++)
            RackAir[r].Step(dt,Temperature,Supply,OutletFlow[r],Recirculation,
                localHeat.Slice(r*RackAirField.Bands,RackAirField.Bands));
        // Rack 2 and 3 exhaust rises in the hot aisle toward the grilles. Half of the exhaust the grilles
        // miss spills up to the ceiling; the rest wraps back to the cold aisle.
        double spill=.5*Recirculation*(loads[1]+loads[2])*1000/(RhoCp*DesignRiseK);
        CeilingAirRacks23.Step(dt,Temperature,OutdoorTemperature,.5*(Exhaust[1]+Exhaust[2]),q,spill);
        humidityRatio=Math.Max(0,humidityRatio+dt*(1.204*InfiltrationAirflow*(HumidityRatio(OutdoorTemperature,OutdoorHumidity)-humidityRatio)-condensation)/RoomAirMass);
        CondensateKgPerHour=condensation*3600;
        Time+=dt;
    }
}

// Sequence is the commit and liveness token. Repeat commits do not renew the lease.
public sealed class ExternalCommandLease
{
    public int Sequence { get; private set; }
    public double AcceptedAt { get; private set; } = double.NegativeInfinity;
    public bool Live(double now) => now-AcceptedAt<=2;
    public void Invalidate() => AcceptedAt=double.NegativeInfinity;
    public bool Commit(int sequence, double now, double[] pwm, double supply)
    {
        if(sequence<=0){Invalidate();throw new ArgumentException("Sequence must be positive");}
        if(sequence==Sequence)return false;
        Sequence=sequence;
        if(pwm.Length!=2||pwm.Any(x=>!double.IsFinite(x)||x<0||x>100)||
            !double.IsFinite(supply)||supply<15||supply>30)
        { Invalidate(); throw new ArgumentException("PWM must be 0..100; supply 15..30 C"); }
        AcceptedAt=now; return true;
    }
}
