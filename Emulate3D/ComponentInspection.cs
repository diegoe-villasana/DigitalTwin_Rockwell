using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private const string InspectionCategory = "01 Operating data";
    private static readonly ConditionalWeakTable<Visual, Inspection> Inspections = new();

    private sealed class Inspection
    {
        internal readonly Dictionary<string, List<Visual>> Groups = new(StringComparer.Ordinal);
        internal int Count;
    }

    private static (string Group, string Role) IdentifyComponent(string name)
    {
        bool Starts(string prefix) => name.StartsWith(prefix, StringComparison.Ordinal);
        if (Starts("RackRow_Probe_") || (name.Length > 9 && name[0] == 'R' && name[1] is >= '1' and <= '4' &&
            name.AsSpan(2).StartsWith("_Probe_", StringComparison.Ordinal)))
            return (name, "Rack air temperature probe");
        var server = Regex.Match(name, @"^(?:R(?<rack>[1-4])_)?Server_U(?<unit>\d+)$|^R(?<rack>[1-4])_(?:CPU[12]_U|Handle_|LED_)(?<unit>\d+)$");
        if (server.Success)
        {
            string rack = server.Groups["rack"].Success ? server.Groups["rack"].Value : "1";
            return ($"Rack{rack}", $"Rack {rack} server {int.Parse(server.Groups["unit"].Value):00}");
        }
        var rackPart = Regex.Match(name, @"^R([1-4])_|^Finish_Rack[A-Za-z]+_([1-4])(?:_|$)");
        if (rackPart.Success)
        {
            string rack = rackPart.Groups[1].Success ? rackPart.Groups[1].Value : rackPart.Groups[2].Value;
            return ($"Rack{rack}", $"Rack {rack}");
        }
        var outlet = Regex.Match(name, @"^Outlet_0([1-4])(?:_|$)|^Finish_(?:Diffuser[A-Za-z]+|Grate(?:Slat)?)_([1-4])(?:_|$)");
        if (outlet.Success)
        {
            string rack = outlet.Groups[1].Success ? outlet.Groups[1].Value : outlet.Groups[2].Value;
            return ($"Outlet{rack}", $"Rack {rack} air outlet");
        }
        if (Starts("CRAC_02_") || Starts("HVAC2_") || name == "CRAC_Unit_02") return ("HVAC2", "Backup HVAC and fan");
        if (Starts("CRAC_") || Starts("HVAC1_")) return ("HVAC1", "Main HVAC and VFD");
        if (name=="UPS_Mechanical") return ("MechanicalUPS", "Mechanical controls UPS");
        if (Starts("UPS_")) return ("UPS", "IT UPS");
        if (name=="Facility_PUE_Meter") return ("Meter", "Facility energy meter");
        if (name=="Outdoor_Weather_Station") return ("Weather", "Outdoor climate boundary");
        if (Starts("Power_") || Starts("Finish_ElectricalCabinet")) return ("Power", "Utility, ATS and generator simulation");
        if (Starts("Smoke_") || name == "Room_Alarm_Beacon") return ("Alarm", "Smoke detector or room annunciator");
        if (Starts("AccessDoor") || Starts("Access_") || Starts("Finish_Door_") || name == "Finish_Entry_ExteriorReader")
            return ("Access", "Door and access control");
        if (Starts("Supply_") || Starts("Finish_Supply")) return ("Supply", "Common supply duct");
        if (Starts("Return_Grille_0") && name.Length > 15 && name[15] is >= '1' and <= '4')
            return ("ReturnIntake" + name[15], "Hot aisle return grille");
        if (Starts("Return_") || Starts("Overhead_Return") || Starts("Finish_Return")) return ("Return", "Common return duct");
        var zone = Regex.Match(name, @"^Floor(?:Heat|Flow|Tip|Wing|Value)_(\d{2})(?:_|$)");
        if (zone.Success) return ("Floor" + zone.Groups[1].Value, "CFD floor sample " + (int.Parse(zone.Groups[1].Value) + 1));
        if (Starts("Plenum_") || Starts("FloorPedestal_")) return ("Supply", "Raised-floor air plenum");
        if (Starts("CeilingLight_")) return ("Lighting", "Room lighting");
        if (name is "Olympus_Controller" or "Olympus_StructuredRoom_V2" or "SceneVisual") return ("Room", "Room and simulation controller");
        return ("Static", "Room geometry");
    }

    private static Inspection RegisterInspection(Visual controller)
    {
        var inspection = new Inspection();
        foreach (Visual part in controller.Document.Visuals.Cast<Visual>().Append(controller).Distinct())
        {
            var (group, role) = IdentifyComponent(part.Name ?? string.Empty);
            DefineInspection(part, "Component_Id", part.Name ?? part.GetType().Name);
            DefineInspection(part, "Component_Role", role);
            DefineInspection(part, "Operating_State", group == "Static" ? "Static geometry" : "Stopped");
            DefineInspection(part, "Data_Valid", false);
            DefineInspection(part, "Data_Source", group == "Static" ? "Geometry" : "Awaiting simulation");
            if (group != "Static")
            {
                if (!inspection.Groups.TryGetValue(group, out var members)) inspection.Groups.Add(group, members = new());
                members.Add(part);
            }
            inspection.Count++;
        }
        return inspection;
    }

    private static void DefineInspection(Visual part, string name, object value)
    {
        if (value is double numeric) value = (float)numeric;
        if (!part.CustomPropertyDefined(name)) part.AddCustomProperty(name, value.GetType(), value, InspectionCategory);
        var property = part.GetCustomProperty(name);
        if (!Equals(property.Value, value)) property.Value = value;
        if (!property.ReadOnly) property.ReadOnly = true;
    }

    private static void Inspect(Visual controller, string group, string source, string state, bool valid,
        params (string Name, object Value)[] readings)
    {
        var inspection = Inspections.GetValue(controller, RegisterInspection);
        if (!inspection.Groups.TryGetValue(group, out var parts)) return;
        foreach (var part in parts)
        {
            DefineInspection(part, "Operating_State", state);
            DefineInspection(part, "Data_Valid", valid);
            DefineInspection(part, "Data_Source", source);
            foreach (var (name, value) in readings) DefineInspection(part, name, value);
        }
    }

    private static void InspectRack(Visual v, int rack, string source, bool valid, double inlet, double outlet,
        double airflow, double powerKw, double supply, string state)
    {
        Inspect(v, $"Rack{rack}", source, state, valid, ("Rack_Number", rack), ("Rack_Inlet_C", inlet),
            ("Rack_Outlet_C", outlet), ("Rack_Airflow_m3s", airflow), ("Rack_Power_kW", powerKw),
            ("Rack_Load_pct", powerKw / 20 * 100), ("Estimated_Active_Servers", Math.Clamp((int)Math.Ceiling(powerKw), 0, 20)),
            ("Rack_Load_Estimates_Valid", valid && source != "MATLAB CFD"));
        Inspect(v, $"Outlet{rack}", source, valid && airflow > .05 ? "Air supplied" : state, valid,
            ("Rack_Number", rack), ("Outlet_Airflow_m3s", airflow), ("Outlet_Supply_C", supply));
    }

    private static void InspectHvac(Visual v, int unit, string source, bool valid, bool running, bool fault,
        double speed, double flow, double inlet, double outlet, double cooling, double commandHz)
    {
        Inspect(v, $"HVAC{unit}", source, fault ? "Fault" : running ? "Running" : valid ? "Standby" : "Stopped", valid,
            ("HVAC_Unit", unit), ("Fan_Running", running), ("HVAC_Fault", fault), ("Fan_Speed_pct", speed),
            ("Airflow_m3s", flow), ("Inlet_C", inlet), ("Outlet_C", outlet), ("Cooling_kW", cooling),
            ("VFD_Command_Hz", commandHz), ("Air_Temperatures_Valid", valid && flow > .05));
    }

    private static void InspectPower(Visual v, string source, bool valid, bool utility, string supply,
        string generator, string transfer, double battery, double servedKw, bool coolingReady, bool upsFault)
    {
        Inspect(v, "UPS", source, upsFault ? "Fault" : supply, valid, ("Battery_Charge_pct", battery),
            ("IT_Power_kW", servedKw), ("On_Battery", supply == "BATTERY"), ("UPS_Fault", upsFault));
        Inspect(v, "Power", source, supply, valid, ("Utility_Available", utility), ("IT_Source", supply),
            ("Generator_State", generator), ("ATS_Position", transfer), ("HVAC_Power_Ready", coolingReady),
            ("IT_Power_Served_kW", servedKw));
        Inspect(v, "Lighting", source, supply, valid, ("Bus_Energized", valid && (supply is "UTILITY" or "GENERATOR")));
    }

    private static void InspectSecurity(Visual v, string source, bool valid, bool open, bool granted, bool denied,
        bool forced, bool smoke, bool alarm, bool acknowledged)
    {
        Inspect(v, "Access", source, open ? "Open" : "Closed", valid, ("Door_Open", open), ("Access_Granted", granted),
            ("Access_Denied", denied), ("Door_Forced", forced));
        Inspect(v, "Alarm", source, !valid ? "Alarm evaluation unavailable" : alarm ? "Alarm" : "Normal", valid, ("Smoke_Input", smoke),
            ("Alarm_Active", alarm), ("Alarm_Acknowledged", acknowledged));
    }

    private static void InspectRoom(Visual v, string source, string state, bool valid, double time,
        double temperature, double humidity, double supply, double ret, double airflow, bool humidityValid)
    {
        Inspect(v, "Room", source, state, valid, ("Simulation_Time_s", time), ("Room_Temperature_C", temperature),
            ("Room_Humidity_pct", humidity), ("Humidity_Valid", valid && humidityValid),
            ("Room_Airflow_m3s", airflow), ("Supply_Air_C", supply), ("Return_Air_C", ret));
        Inspect(v, "Supply", source, state, valid, ("Air_Temperature_C", supply), ("Airflow_m3s", airflow));
        Inspect(v, "Return", source, state, valid, ("Air_Temperature_C", ret), ("Airflow_m3s", airflow));
    }

    private static void ResetInspection(Visual v)
    {
        const string source = "Awaiting simulation";
        for (int r = 1; r <= 4; r++) InspectRack(v, r, source, false, 0, 0, 0, 0, 0, "Stopped");
        for (int unit = 1; unit <= 2; unit++) InspectHvac(v, unit, source, false, false, false, 0, 0, 0, 0, 0, 0);
        InspectPower(v, source, false, false, "STOPPED", "Unavailable", "Unavailable", 0, 0, false, false);
        InspectSecurity(v, source, false, false, false, false, false, false, false, false);
        InspectRoom(v, source, "Stopped", false, 0, 0, 0, 0, 0, 0, false);
        Inspect(v,"Room",source,"Stopped",false,("Modeled_Outdoor_C",0d),("Estimated_Facility_Power_kW",0d),
            ("Estimated_PUE",0d),("Estimated_DCiE_pct",0d),("Energy_Ratio_Valid",false));
        Inspect(v,"Meter",source,"Stopped",false,("Facility_Energy_kWh",0d),("IT_Energy_kWh",0d),
            ("Facility_Power_kW",0d),("Electrical_Source_kW",0d),("PUE",0d),("DCiE_pct",0d),("Energy_Ratio_Valid",false));
        Inspect(v,"Weather",source,"Stopped",false,("Outdoor_Temperature_C",0d),("Outdoor_Humidity_pct",0d),
            ("Heat_Through_Envelope_kW",0d),("Infiltration_m3s",0d));
        Inspect(v,"MechanicalUPS",source,"Stopped",false,("Battery_Charge_pct",0d),("Autonomy_min",0d),("Output_Power_kW",0d));
        for(int rack=1;rack<=4;rack++)for(int unit=1;unit<=ExternalPlant.ServersPerRack;unit++)
        {
            if(v.Document.FindVisualByName(ServerName(rack,unit)) is not Visual part)continue;
            DefineInspection(part,"Server_Power_W",0d);
            DefineInspection(part,"Server_Temperature_C",22d);
            DefineInspection(part,"Server_Heat_To_Air_W",0d);
            DefineInspection(part,"Server_Active",false);
        }
        for (int zone = 0; zone < 12; zone++) Inspect(v,$"Floor{zone:00}",source,"Stopped",false,
            ("Temperature_C",0d),("Speed_m_s",0d),("Ux_m_s",0d),("Uy_m_s",0d),("Uz_m_s",0d));
    }

    private static bool LegacyDisplayTest => VerificationMode || RoomVerification ||
        Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_REPLAY") == "1" ||
        Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_LOCAL") == "1" ||
        Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_EXTERNAL") == "1";

    private static bool OperatingVisuals(Visual controller) => LegacyDisplayTest || Get<bool>(controller,"Show_Heat_And_Flow",true);

    private static void HideInspectionOverlays(Visual v)
    {
        if (LegacyDisplayTest) return;
        bool enabled=OperatingVisuals(v);
        if(v.CustomPropertyDefined("View_TelemetryPanel"))v.GetCustomProperty("View_TelemetryPanel").Hidden=false;
        foreach (var part in v.Document.Visuals.Cast<Visual>())
        {
            string name = part.Name ?? string.Empty;
            bool indicator=name.StartsWith("Power_")||name.Contains("Status_Light")||name.EndsWith("StatusLight")||
                name.EndsWith("_Readout")||name=="Room_Alarm_Beacon";
            if (indicator && part is TextVisual text) text.Visible=enabled;
            if (indicator && part is BoxVisual box)box.Visible=enabled;
        }
        ShowTelemetry(v);
    }

    private bool inspectionVerified;
    private static bool VerifyInspectionMode => Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_INSPECTION") == "1";

    private static void VerifyInspectionInventory(Visual controller)
    {
        var visualParts = controller.Document.Visuals.Cast<Visual>().ToArray();
        foreach (var part in visualParts)
            foreach (string property in new[] { "Component_Id", "Component_Role", "Operating_State", "Data_Valid", "Data_Source" })
                if (!part.CustomPropertyDefined(property) || !part.GetCustomProperty(property).ReadOnly)
                    throw new IOException($"Inspection property {property} missing on {part.Name}");
        if (controller.Document.FindVisualByName("Room_Roof") is not BoxVisual { Visible:true } ||
            controller.Document.FindVisualByName("Wall_South_Cutaway") is not BoxVisual { Visible:true, Height: >=3 } ||
            controller.Document.FindVisualByName("Wall_West_Cutaway") is not BoxVisual { Visible:true, Height: >=3 })
            throw new IOException("Room enclosure is incomplete");
        Trace($"INSPECTION_INVENTORY_PASS components={visualParts.Length}");
    }

    private void VerifyLiveInspection(Visual controller, LiveAirTracers airflow)
    {
        if (!VerifyInspectionMode || inspectionVerified || !airflow.ReturnedFromEachRack) return;
        var document = controller.Document;
        Visual Require(string name) => document.FindVisualByName(name) ?? throw new IOException($"Missing {name}");
        for (int rack = 1; rack <= 4; rack++)
        {
            var outlet = Require($"Outlet_{rack:00}_Diffuser");
            if (!Get<bool>(outlet,"Data_Valid",false) || Get<double>(outlet,"Outlet_Airflow_m3s",0) <= 0)
                throw new IOException($"No valid outlet inspection for rack {rack}");
            for (int unit = 1; unit <= 20; unit++)
            {
                var server = Require(ServerName(rack,unit));
                if (!Get<bool>(server,"Data_Valid",false) || Get<int>(server,"Rack_Number",0) != rack ||
                    Get<double>(server,"Rack_Power_kW",0) <= 0)
                    throw new IOException($"No valid inspection for rack {rack}, server {unit}");
            }
        }
        var hvac = Require("CRAC_Front");
        var backup = Require("CRAC_02_Front");
        var ups = Require("UPS_01_Front");
        var cabinet = Require("Finish_ElectricalCabinet_Door");
        var meter = Require("Facility_PUE_Meter");
        var climate = Require("Outdoor_Weather_Station");
        var probes = RackProbes.Select(probe => Require(probe.Name)).ToArray();
        var installedProbes = document.Visuals.Cast<Visual>().Count(part => IdentifyComponent(part.Name ?? "").Role == "Rack air temperature probe");
        if (installedProbes != 18 || probes.Length != installedProbes ||
            RackProbes.Count(probe => probe.Face == ProbeFace.Side && probe.AdjacentRack >= 0) != 3)
            throw new IOException("Expected 18 physical rack probes with one per shared gap");
        if (!Get<bool>(controller,ProbeValidTag,false) || probes.Any(probe => !Get<bool>(probe,"Data_Valid",false) ||
            Get<double>(probe,"Air_Temperature_C",-999) != Get<double>(controller,probe.Name,-998)))
            throw new IOException("A rack probe did not match its live tag");
        if (probes.Select(probe => Get<double>(probe,"Air_Temperature_C",0)).Distinct().Count() < 5)
            throw new IOException("Rack probe temperatures did not vary by position");
        if (Get<double>(hvac,"Airflow_m3s",0) <= 0 || !backup.CustomPropertyDefined("Fan_Running") ||
            Get<double>(ups,"Battery_Charge_pct",0) <= 0 || Get<string>(cabinet,"IT_Source","") != "UTILITY" ||
            !Get<bool>(meter,"Energy_Ratio_Valid",false) || Get<double>(meter,"PUE",0)<1 ||
            !Get<bool>(climate,"Data_Valid",false) || !double.IsFinite(Get<double>(climate,"Heat_Through_Envelope_kW",double.NaN)) ||
            Get<double>(Require(ServerName(1,1)),"Server_Temperature_C",0)<=22)
            throw new IOException("Equipment or room inspection did not update");
        airflow.Verify(document);
        Trace($"INSPECTION_LIVE_PASS servers=80 outlets=4 hvac1_airflow={Get<double>(hvac,"Airflow_m3s",0):F3} pue={Get<double>(controller,"Estimated_PUE",0):F3}");
        Trace($"RACK_PROBES_PASS count={probes.Length} shared=3 front1={Get<double>(controller,"R1_Probe_Front_C",0):F4} rear1={Get<double>(controller,"R1_Probe_Rear_C",0):F4} gap12={Get<double>(controller,"RackRow_Probe_Gap_12_C",0):F4} top={Get<double>(controller,"R1_Probe_Top_C",0):F4}");
        inspectionVerified = true;
    }
}
