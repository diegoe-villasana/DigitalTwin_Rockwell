using System.Text.Json;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private bool optixExportFailed;

    private void PublishOptixTelemetry(Visual v, ExternalPlant plant, BackupPower power, FacilityEnergyMeter meter,
        bool local, bool running, bool thermalValid, bool equipmentRunning, bool powerValid, bool?[] doorStates)
    {
        var path = Environment.GetEnvironmentVariable("OLYMPUS_OPTIX_SNAPSHOT");
        if (string.IsNullOrWhiteSpace(path) && runHistory == null) return;

        var hvac1Fault = Get<bool>(v, "External_HVAC1_Fault", false);
        var hvac1Running = Get<bool>(v, "External_HVAC1_Running", false);
        var hvac1Speed = Get<double>(v, "External_HVAC1_Speed_pct", 0);
        var values = new Dictionary<string, object?>
        {
            ["Mode"] = local ? "Local" : "External",
            ["SimulationTime_s"] = Get<double>(v, "External_Time_s", 0),
            ["External_Return_C"] = Get<double>(v, "External_Return_C", 0),
            ["External_Supply_C"] = Get<double>(v, "External_Supply_C", 0),
            ["Weather_Temperature_C"] = plant.OutdoorTemperature,
            ["Weather_Humidity_pct"] = plant.OutdoorHumidity,
            ["Weather_Source"] = weatherSource,
            ["Weather_Value_UTC"] = weatherTime?.ToString("u"),
            ["Envelope_Heat_kW"] = plant.EnvelopeHeatKw,
            ["Total_Facility_Power_kW"] = meter.FacilityKw,
            ["Facility_Energy_kWh"] = meter.FacilityKWh,
            ["IT_Energy_kWh"] = meter.ItKWh,
            ["PUE"] = meter.Valid ? meter.Pue : null,
            ["DCiE"] = meter.Valid ? meter.DciePercent : null,
            ["UPS_TI_Autonomy_min"] = power.ItAutonomyMinutes,
            ["UPS_TI_Load_pct"] = power.ItLoadPercent,
            ["UPS_Mechanical_SOC_pct"] = power.MechanicalBatteryPercent,
            ["UPS_Mechanical_Autonomy_min"] = power.MechanicalAutonomyMinutes,
            ["UPS_Mechanical_Load_pct"] = power.MechanicalLoadPercent,
            ["UPS_TI_Backup_Available"] = powerValid ? power.ItBackupAvailable : null,
            ["UPS_Mechanical_Backup_Available"] = powerValid ? power.MechanicalBackupAvailable : null,
            ["VFD_Status"] = hvac1Fault ? "FAULT" : hvac1Running ? "RUNNING" : "STOPPED",
            ["VFD_ActualFrequency_Hz"] = hvac1Speed * ExternalPlant.VfdFullScaleHz / 100
        };
        foreach (var name in new[] { "Power_IT_Source", "Power_Generator_State", "Power_ATS_Position" })
            values[name] = Get<string>(v, name, "--");
        foreach (var name in new[] { "Power_UtilityAvailable", "Power_HVAC_Ready" })
            values[name] = Get<bool>(v, name, false);
        foreach (var name in new[] { "Power_UPS_SOC_pct", "Power_IT_Served_kW" })
            values[name] = Get<double>(v, name, 0);
        values[ProbeValidTag] = thermalValid && Get<bool>(v, ProbeValidTag, false);
        foreach (var probe in RackProbes)
            values[probe.Name] = Get<float>(v, probe.Name, 22f);

        for (var rack = 1; rack <= 4; rack++)
        {
            values[$"Rack{rack}_Door_Open"] = doorStates[rack-1];
            var equipment=plant.Servers[rack-1];
            values[$"R{rack}_Load_pct"]=equipment.Sum(server=>server.PowerW)/1000/ExternalPlant.RackRatedKw*100;
            values[$"R{rack}_Servers_Active"]=equipment.Count(server=>server.PowerW>0);
            for(int unit=1;unit<=equipment.Length;unit++)
            {
                var server=equipment[unit-1];
                values[$"R{rack}_Server{unit:00}_Temperature_C"]=server.TemperatureC;
                values[$"R{rack}_Server{unit:00}_Power_W"]=server.PowerW;
                values[$"R{rack}_Server{unit:00}_Heat_To_Air_W"]=server.HeatToAirW;
            }
            foreach (var signal in new[] { "Inlet_C", "Outlet_C", "Supply_m3s", "Power_W" })
            {
                var name = $"R{rack}_{signal}";
                values[name] = Get<double>(v, name, 0);
            }
        }
        for (var hvac = 1; hvac <= 2; hvac++)
        {
            double flow=plant.Flow[hvac-1];
            values[$"HVAC{hvac}_Inlet_C"]=flow>.05 ? plant.Return : null;
            values[$"HVAC{hvac}_Outlet_C"]=flow>.05 ? plant.Return-plant.Cooling[hvac-1]*1000/(ExternalPlant.RhoCp*flow) : null;
            values[$"External_HVAC{hvac}_Running"] = Get<bool>(v, $"External_HVAC{hvac}_Running", false);
            foreach (var signal in new[] { "Speed_pct", "Flow_m3s" })
            {
                var name = $"External_HVAC{hvac}_{signal}";
                values[name] = Get<double>(v, name, 0);
            }
        }

        if (runHistory is { ReadyForSample: true } history)
        {
            var readings = new Dictionary<string, object?>(values);
            readings["Room_Temperature_C"] = thermalValid ? plant.Temperature : null;
            readings["Room_Humidity_pctRH"] = thermalValid ? plant.Humidity : null;
            readings["Cooling_Electric_kW"] = thermalValid ? meter.CoolingKw : null;
            readings["Fan_Electric_kW"] = thermalValid ? meter.FanKw : null;
            readings["UPS_TI_On_Battery"] = powerValid ? power.Source == PowerSource.Battery : null;
            readings["UPS_Mechanical_On_Battery"] = powerValid ? power.MechanicalOnBattery : null;
            readings["UPS_Mechanical_Output_kW"] = powerValid ? power.MechanicalOutputKw : null;
            readings["Echo_VFD_Cmd_Hz"] = !local && Get<bool>(v,"External_CommandValid",false) ?
                Get<float>(v,"Echo_VFD_Cmd_Hz",0f) : null;
            // Value last written to Program:Prog_Termico.Temp_PV, for checking against the four top probes.
            float sentPv = Get<float>(v,"Echo_Temp_PV",float.NaN);
            readings["Echo_Temp_PV_Sent_C"] = !local && !Get<bool>(v,"Fala_SensorTemp",true) && float.IsFinite(sentPv) ?
                sentPv : null;
            readings["Room_Door_Open"] = plant.DoorOpen;
            readings["Room_Smoke"] = Get<bool>(v, "External_Smoke", false);
            AddScenarioReadings(readings);
            foreach (var probe in RackProbes)
                if (readings[ProbeValidTag] is false) readings[probe.Name] = null;
            readings.Remove("Mode");
            readings.Remove("SimulationTime_s");
            history.Sample(plant.Time, local ? "Local" : "Echo", thermalValid, readings);
        }
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Environment.ProcessId + ".tmp";
            var snapshot = new { version = 2, utc = DateTime.UtcNow, running, thermalValid, equipmentRunning, values };
            File.WriteAllText(temporary, JsonSerializer.Serialize(snapshot));
            File.Move(temporary, path, overwrite: true);
            optixExportFailed = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!optixExportFailed) Trace("OPTIX_SNAPSHOT_ERROR " + error.Message);
            optixExportFailed = true;
        }
    }
}
