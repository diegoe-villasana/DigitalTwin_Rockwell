namespace Demo3D.Components;

// Estimates local air temperatures in four vertical bands at each rack.
internal sealed class RackAirField
{
    internal const int Bands = 4;
    internal const double BandHeightM = .5;
    internal const double FirstServerCenterM = .104725; // U1 center relative to the finished floor.
    internal const double RackUnitM = .04445;
    private const double BandHeatCapacity = 7500;
    private static readonly double[] SupplyShares = { .19, .22, .26, .33 };
    internal double[] Front { get; } = { 22, 22, 22, 22 };
    internal double[] Rear { get; } = { 22, 22, 22, 22 };
    internal double Top { get; private set; } = 22;

    internal void Step(double dt, double room, double supply, double flow, double recirculation,
        ReadOnlySpan<double> heatW)
    {
        double topRear = Rear[^1];
        // Traverse downward so each band uses the previous step's rising plume temperature.
        for (int band = Bands - 1; band >= 0; band--)
        {
            double front = Front[band], rear = Rear[band];
            double lowerRear = band > 0 ? Rear[band - 1] : room;
            double delivered = Math.Min(flow, ExternalPlant.NominalFlow) * SupplyShares[band];
            double bypass = (delivered * recirculation + .025) * (band + 1) / Bands;
            double rise = .065 + .013 * Math.Sqrt(Math.Max(0, lowerRear - room));
            Front[band] += dt * ExternalPlant.RhoCp / BandHeatCapacity *
                (delivered * (supply - front) + .10 * (room - front) + bypass * (rear - front));
            Rear[band] += dt / BandHeatCapacity * (heatW[band] + ExternalPlant.RhoCp *
                ((delivered + .07) * (front - rear) + .075 * (room - rear) + rise * (lowerRear - rear)));
        }
        Top += dt * ExternalPlant.RhoCp / BandHeatCapacity *
            (.14 * (topRear - Top) + (.07 + .14 * flow) * (room - Top));
    }

    internal static int BandForServer(int zeroBasedUnit) =>
        Math.Min(Bands - 1, (int)((FirstServerCenterM + zeroBasedUnit * RackUnitM) / BandHeightM));
}

// Stratified air pocket under the ceiling slab above the rack row between racks 2 and 3.
// Reduced-order observer: it estimates what a ceiling-mounted probe reads and does not
// feed heat back into the room node (its air volume is about 0.2% of the room inventory).
internal sealed class CeilingAirLayer
{
    // About 1.6 m (along the row) x 2.4 m (cold to hot aisle) x 0.5 m below the slab.
    internal const double VolumeM3 = 1.9;
    private const double HeatCapacity = ExternalPlant.RhoCp * VolumeM3;
    // Share of the 180 W/K room envelope conductance that belongs to this patch of roof.
    private const double RoofConductance = 3.5;
    internal double Temperature { get; private set; } = 22;
    internal double RisingAirflow { get; private set; }

    // plume: mixed exhaust of racks 2 and 3 rising in the hot aisle, °C.
    // uncaptured: exhaust flow the return grilles do not collect, m³/s.
    // hvacFlow: total supply airflow, m³/s; diffuser jets stir the ceiling air.
    internal void Step(double dt, double room, double outdoor, double plume, double hvacFlow, double uncaptured)
    {
        // Free buoyant plume (grows with the temperature excess) plus exhaust that spills upward.
        RisingAirflow = .02 + .03 * Math.Sqrt(Math.Max(0, plume - Temperature)) + Math.Max(0, uncaptured);
        double mixing = .04 + .06 * Math.Min(1, Math.Max(0, hvacFlow) / ExternalPlant.NominalFlow);
        double toPlume = ExternalPlant.RhoCp * RisingAirflow, toRoom = ExternalPlant.RhoCp * mixing;
        // Implicit update keeps the node stable for any plant step up to 0.25 s.
        double a = dt / HeatCapacity;
        Temperature = (Temperature + a * (toPlume * plume + toRoom * room + RoofConductance * outdoor)) /
            (1 + a * (toPlume + toRoom + RoofConductance));
    }
}
