namespace Demo3D.Components;

public enum PowerSource { Off, Utility, Battery, Generator }

// Scenario parameters match the normal electrical profile in generate_stress_suite.py.
public sealed class BackupPower
{
    private const double BatteryCapacity = 18;
    private const double MechanicalBatteryCapacity = 2;
    private const double DischargeEfficiency = .94;
    private const double ChargeEfficiency = .91;
    private const double ConversionEfficiency = .95;
    private const double MechanicalControlKw = .5;
    private const double ItRatedKw = 80;
    private const double MechanicalRatedKw = 5;
    private double batteryKWh = BatteryCapacity;
    private double mechanicalKWh = MechanicalBatteryCapacity;
    private double utilityStableSeconds = 60;
    private double generatorSeconds;
    private double coolingSeconds = 15;
    private bool itBatteryPathEnabled = true;
    private bool mechanicalBatteryPathEnabled = true;

    public bool UtilityAvailable { get; private set; } = true;
    public bool GeneratorRequested { get; private set; }
    public bool GeneratorReady => generatorSeconds >= 25;
    public bool GeneratorOnLoad { get; private set; }
    public bool CoolingReady => coolingSeconds >= 15;
    public double BatteryPercent => 100 * batteryKWh / BatteryCapacity;
    public double MechanicalBatteryPercent => 100 * mechanicalKWh / MechanicalBatteryCapacity;
    public double ServedFraction { get; private set; } = 1;
    public PowerSource Source { get; private set; } = PowerSource.Utility;
    public bool TransferInProgress => GeneratorRequested && !GeneratorOnLoad && Source != PowerSource.Utility;
    public bool MechanicalOnBattery { get; private set; }
    public bool ItBackupAvailable => batteryKWh > 0 && itBatteryPathEnabled;
    public bool MechanicalBackupAvailable => mechanicalKWh > 0 && mechanicalBatteryPathEnabled;
    public double MechanicalOutputKw { get; private set; }
    public double ItOutputKw { get; private set; }
    public double ItLoadPercent => 100 * ItOutputKw / ItRatedKw;
    public double MechanicalLoadPercent => 100 * MechanicalOutputKw / MechanicalRatedKw;
    public double ItAutonomyMinutes { get; private set; }
    public double MechanicalAutonomyMinutes => mechanicalKWh * DischargeEfficiency * 60 / MechanicalControlKw;
    public double UpsLossesKw { get; private set; }
    public double BatteryStorageRateKw { get; private set; }

    internal void SetBatteryCharge(double itPercent, double mechanicalPercent)
    {
        batteryKWh = BatteryCapacity * itPercent / 100;
        mechanicalKWh = MechanicalBatteryCapacity * mechanicalPercent / 100;
    }

    public void Step(double dt, double requestedKW, bool outage, bool generatorFault,
        bool transferFault, bool batteryFault, bool mechanicalFault = false,
        bool? commandedStart = null, bool commandedStop = false, bool itBypass = false, bool mechanicalBypass = false)
    {
        UtilityAvailable = !outage;
        utilityStableSeconds = outage ? 0 : Math.Min(60, utilityStableSeconds + dt);
        bool gridConnected = utilityStableSeconds >= 60;
        GeneratorRequested = commandedStart == null ? !gridConnected :
            commandedStart.Value || (GeneratorRequested && !(commandedStop && gridConnected));
        generatorSeconds = GeneratorRequested && !generatorFault ? generatorSeconds + dt : 0;
        GeneratorOnLoad = GeneratorReady && generatorSeconds >= 35 && !transferFault;
        bool busPowered = gridConnected || GeneratorOnLoad;
        coolingSeconds = busPowered && !mechanicalFault ? Math.Min(15, coolingSeconds + dt) : 0;

        double hours = dt / 3600;
        itBatteryPathEnabled = !batteryFault && !itBypass;
        mechanicalBatteryPathEnabled = !mechanicalFault && !mechanicalBypass;
        Source = gridConnected ? PowerSource.Utility : GeneratorOnLoad ? PowerSource.Generator :
            ItBackupAvailable ? PowerSource.Battery : PowerSource.Off;
        ServedFraction = Source switch
        {
            PowerSource.Off => 0,
            PowerSource.Battery when requestedKW > 0 => Math.Min(1, DischargeEfficiency * batteryKWh / (requestedKW * hours)),
            _ => 1
        };
        ItOutputKw = requestedKW * ServedFraction;
        ItAutonomyMinutes = !batteryFault && !itBypass && ItOutputKw > 0 ? batteryKWh * DischargeEfficiency * 60 / ItOutputKw : 0;
        MechanicalOnBattery = !busPowered && MechanicalBackupAvailable;
        MechanicalOutputKw = mechanicalFault ? 0 : busPowered ? MechanicalControlKw :
            MechanicalOnBattery ? Math.Min(MechanicalControlKw, mechanicalKWh*DischargeEfficiency/hours) : 0;
        UpsLossesKw = BatteryStorageRateKw = 0;
        UpdateBattery(ref batteryKWh, BatteryCapacity, ItOutputKw, 4, batteryFault, itBypass);
        UpdateBattery(ref mechanicalKWh, MechanicalBatteryCapacity, MechanicalOutputKw, .5, mechanicalFault, mechanicalBypass);

        void UpdateBattery(ref double stored, double capacity, double output, double maxCharge, bool fault, bool bypass)
        {
            double input = 0;
            double old = stored;
            if (busPowered)
            {
                input = bypass ? output : output / ConversionEfficiency;
                if (!fault)
                {
                    double charge = Math.Min(maxCharge, (capacity-stored)/(ChargeEfficiency*hours));
                    stored = Math.Min(capacity, stored+charge*ChargeEfficiency*hours);
                    input += charge;
                }
            }
            else stored = Math.Max(0, stored-output*hours/DischargeEfficiency);
            double storageRate = (stored-old)/hours;
            BatteryStorageRateKw += storageRate;
            UpsLossesKw += Math.Max(0, input-output-storageRate);
        }
    }
}

public sealed class FacilityEnergyMeter
{
    public double ItKWh { get; private set; }
    public double FacilityKWh { get; private set; }
    public double FacilityKw { get; private set; }
    public double SourceKw { get; private set; }
    public double CoolingKw { get; private set; }
    public double FanKw { get; private set; }
    public bool Valid => ItKWh > 0;
    public double Pue => Valid ? FacilityKWh / ItKWh : 0;
    public double DciePercent => Valid ? 100 / Pue : 0;

    public void Step(double dt, ExternalPlant plant, BackupPower power)
    {
        FanKw = plant.Speed.Sum(speed => 6*Math.Pow(speed/100,3));
        CoolingKw = (plant.Cooling.Sum()+plant.LatentCooling.Sum())/plant.CoolingCop;
        double lighting = power.Source is PowerSource.Utility or PowerSource.Generator ? .5 : 0;
        FacilityKw = power.ItOutputKw+power.MechanicalOutputKw+power.UpsLossesKw+FanKw+CoolingKw+lighting;
        SourceKw = Math.Max(0, FacilityKw+power.BatteryStorageRateKw);
        ItKWh += power.ItOutputKw*dt/3600;
        FacilityKWh += FacilityKw*dt/3600;
    }
}
