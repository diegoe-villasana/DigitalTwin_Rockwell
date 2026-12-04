using System.Drawing;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private SiteWeather? siteWeather;
    private string weatherSource = "SYNTHETIC";
    private DateTimeOffset? weatherTime;
    private static bool CacheOnlyWeather(Visual station) =>
        Get<bool>(station,"Weather_Cache_Only",false) || Environment.GetEnvironmentVariable("OLYMPUS_WEATHER_CACHE_ONLY") == "1";

    private static void EnsureOfflineRoom(Visual controller)
    {
        var room = controller.Document;
        var wall = Color.FromArgb(181,190,198);
        FinishBox(room,"Wall_South_Cutaway",9.72,.12,3.25,3.60,-3.06,2.23,wall);
        FinishBox(room,"Wall_West_Cutaway",.12,6.0,3.25,-1.26,0,2.23,wall);
        FinishBox(room,"Room_Roof",9.84,6.24,.14,3.60,0,3.92,Color.FromArgb(126,140,152));
        var weather = FinishBox(room,"Outdoor_Weather_Station",.28,.22,.27,8.67,-2.35,2.24,Metal);
        FinishBox(room,"Facility_PUE_Meter",.25,.055,.18,4.04,2.34,2.04,Metal);
        FinishBox(room,"UPS_Mechanical",.48,.53,1.10,-.68,2.61,1.15,Metal);
        RoomAirCircuit.Ensure(room);
        LiveAirTracers.Ensure(room);
        Add(controller,"Interior_Cutaway",typeof(bool),false,"00 Display");
        Add(controller,"Show_Heat_And_Flow",typeof(bool),true,"00 Display");
        Add(controller,"Offline_Auto_Cooling",typeof(bool),true,"01 Local test");
        Add(controller,"Offline_Room_Setpoint_C",typeof(float),22f,"01 Local test");
        Add(controller,"Test_MechanicalUPSFault",typeof(bool),false,"Local scenario inputs");
        Add(controller,"Test_UPSTIBypass",typeof(bool),false,"Local scenario inputs");
        Add(controller,"Test_UPSMechanicalBypass",typeof(bool),false,"Local scenario inputs");
        Add(controller,"Test_AccessForced",typeof(bool),false,"Local scenario inputs");
        Add(controller,"Alarm_Acknowledge",typeof(bool),false,"Local scenario inputs");
        Add(controller,"Alarm_Reset",typeof(bool),false,"Local scenario inputs");
        Editable(weather,"Use_Site_Weather",true);
        Editable(weather,"Weather_Cache_Only",false);
        Editable(weather,"Use_Synthetic_Day",true);
        Editable(weather,"Manual_Outside_C",33f);
        Editable(weather,"Manual_Outside_RH_pct",60f);
        Editable(weather,"Weather_Start_Hour",12f);
        Editable(room.FindVisualByName("AccessDoor")!,"Open_Command",false);
        for(int rack=1;rack<=4;rack++)for(int unit=1;unit<=ExternalPlant.ServersPerRack;unit++)
            Editable(room.FindVisualByName(ServerName(rack,unit))!,"Server_Load_Fraction",1f);
        ApplyRoomCutaway(controller);

        static void Editable(Visual part,string name,object initial)
        {
            if (!part.CustomPropertyDefined(name)) part.AddCustomProperty(name,initial.GetType(),initial,"02 Simulation inputs");
        }
    }

    private static void ApplyRoomCutaway(Visual controller)
    {
        bool closed = !Get<bool>(controller,"Interior_Cutaway",false);
        foreach(string name in new[]{"Wall_South_Cutaway","Wall_West_Cutaway","Room_Roof"})
            if(controller.Document.FindVisualByName(name) is BoxVisual part)part.Visible=closed;
        RoomAirCircuit.SetCutaway(controller.Document,!closed);
    }

    private void ReadOfflineInputs(Visual v,Visual panel,ExternalPlant plant,Visual[][] servers,bool[] panelRacks)
    {
        var weather=v.Document.FindVisualByName("Outdoor_Weather_Station")!;
        bool manualPanelWeather = PanelOption(panel,"Usar_clima_exterior_manual");
        bool useSite = !manualPanelWeather && Get<bool>(weather,"Use_Site_Weather",true);
        bool cacheOnly = CacheOnlyWeather(weather);
        // Keep a real-world weather clock even when the Emulate3D scene runs at a different speed.
        var site = useSite && siteWeather != null ? siteWeather.Update(DateTimeOffset.UtcNow,cacheOnly) : default;
        weatherTime = site.Reading?.Time;
        string source;
        if (manualPanelWeather)
        {
            plant.OutdoorTemperature = PanelNumber(panel,"Temperatura_exterior_C",-20,60,33);
            plant.OutdoorHumidity = PanelNumber(panel,"Humedad_exterior_pctRH",0,100,60);
            source = "PANEL MANUAL";
        }
        else if (site.Reading is WeatherReading reading)
        {
            plant.OutdoorTemperature = reading.Temperature;
            plant.OutdoorHumidity = reading.Humidity;
            source = site.Source;
        }
        else
        {
            double hour=plant.Time/3600+Get<double>(weather,"Weather_Start_Hour",12);
            bool profile=Get<bool>(weather,"Use_Synthetic_Day",true);
            plant.OutdoorTemperature=profile?29+6*Math.Sin(Math.Tau*(hour-9)/24):Get<double>(weather,"Manual_Outside_C",33);
            plant.OutdoorHumidity=profile?58-15*Math.Sin(Math.Tau*(hour-9)/24):Get<double>(weather,"Manual_Outside_RH_pct",60);
            source = profile ? "SYNTHETIC" : "MANUAL";
        }
        if (source != weatherSource)
            Trace(FormattableString.Invariant($"WEATHER_SOURCE {source} temperature_c={plant.OutdoorTemperature:F2} humidity_pct={plant.OutdoorHumidity:F1}"));
        weatherSource = source;
        plant.OutdoorTemperature = Math.Min(60, plant.OutdoorTemperature + (scenarios?.Heat ?? 0));
        plant.DoorOpen=(PanelOption(panel,PanelFaults) ? Get<bool>(panel,"Abrir_puerta",false) :
            Get<bool>(v.Document.FindVisualByName("AccessDoor")!,"Open_Command",false))||ScenarioFlag(v,panel,"Test_AccessForced")||scenarios?.DoorOpen==true;
        PositionDoor(v.Document,plant.DoorOpen);
        for(int rack=0;rack<4;rack++)
        {
            int rackNumber = rack + 1;
            panelRacks[rack] = PanelOption(panel,$"Usar_cargas_R{rackNumber}");
            double nominalServerKw = ExternalPlant.ServerRatedW / 1000;
            double baseServerKw = panelRacks[rack] ?
                PanelNumber(panel,$"R{rackNumber}_Carga_total_kW",0,ExternalPlant.RackRatedKw,ExternalPlant.RackRatedKw) / ExternalPlant.ServersPerRack : 0;
            for(int unit=0;unit<ExternalPlant.ServersPerRack;unit++)
            {
                double weight = panelRacks[rack] ?
                    PanelNumber(panel,ServerInput(rackNumber,unit+1),0,nominalServerKw,baseServerKw)/nominalServerKw :
                    Get<double>(servers[rack][unit],"Server_Load_Fraction",1);
                plant.Servers[rack][unit].LoadFraction=double.IsFinite(weight)?Math.Clamp(weight,0,1):1;
            }
        }
    }

    private void PublishOfflineComponents(Visual v,Visual panel,ExternalPlant plant,BackupPower power,FacilityEnergyMeter meter,
        Visual[][] servers,string source,bool valid,bool local,bool alarm,bool acknowledged)
    {
        bool heat=Get<bool>(v,"Show_Heat_And_Flow",true);
        for(int rack=1;rack<=4;rack++)
        {
            Inspect(v,$"Rack{rack}",source,valid?"Server thermal model running":"Waiting for plant",valid,
                ("Active_Server_Count",plant.Servers[rack-1].Count(server=>server.PowerW>0)),
                ("Peak_Server_Temperature_C",plant.Servers[rack-1].Max(server=>server.TemperatureC)));
            double flow = valid ? plant.OutletFlow[rack-1] : 0;
            Inspect(v,$"ReturnIntake{rack}",source,flow>.02?"Drawing air":"Idle",valid,
                ("Rack_Number",rack),("Return_Airflow_m3s",flow),("Return_Temperature_C",plant.RackAir[rack-1].Rear[1]));
        }
        Inspect(v,"Return",source,valid?"HVAC return circuit":"Waiting for plant",valid,
            ("Return_Airflow_m3s",valid ? plant.Flow.Sum() : 0),("Return_Temperature_C",plant.Return));
        for(int rack=0;rack<4;rack++)for(int unit=0;unit<ExternalPlant.ServersPerRack;unit++)
        {
            var thermal=plant.Servers[rack][unit];
            var part=servers[rack][unit];
            DefineInspection(part,"Server_Power_W",thermal.PowerW);
            DefineInspection(part,"Server_Temperature_C",thermal.TemperatureC);
            DefineInspection(part,"Server_Heat_To_Air_W",thermal.HeatToAirW);
            DefineInspection(part,"Server_Active",valid&&thermal.PowerW>0);
            if(part is BoxVisual body)body.Color=heat&&valid?TemperatureColor(thermal.TemperatureC):Frame;
            for(int cpu=1;cpu<=2;cpu++)
                if(v.Document.FindVisualByName($"R{rack+1}_CPU{cpu}_U{unit+1:00}") is BoxVisual strip)
                    strip.Color=heat&&valid?TemperatureColor(thermal.TemperatureC):Frame;
        }
        var weather = v.Document.FindVisualByName("Outdoor_Weather_Station")!;
        string weatherStatus = !Get<bool>(weather,"Use_Site_Weather",true) ? "Site weather disabled" :
            CacheOnlyWeather(weather) ? "Cache only (no network)" :
            siteWeather?.Status ?? "Waiting for weather initialization";
        Inspect(v,"Weather",weatherSource,weatherStatus,valid,("Outdoor_Temperature_C",plant.OutdoorTemperature),
            ("Outdoor_Humidity_pct",plant.OutdoorHumidity),("Heat_Through_Envelope_kW",plant.EnvelopeHeatKw),
            ("Infiltration_m3s",plant.InfiltrationAirflow),("Condensate_kg_hr",plant.CondensateKgPerHour),
            ("Weather_Site",siteWeather?.Site?.Name ?? "--"),("Weather_Publisher","Open-Meteo"),
            ("Weather_Value_UTC",weatherTime?.ToString("u") ?? "--"),("Weather_Download_UTC",siteWeather?.Downloaded?.ToString("u") ?? "--"));
        Inspect(v,"Meter",source,meter.Valid?"Integrating energy":"Waiting for IT energy",valid,
            ("Facility_Energy_kWh",meter.FacilityKWh),("IT_Energy_kWh",meter.ItKWh),
            ("Facility_Power_kW",meter.FacilityKw),("Electrical_Source_kW",meter.SourceKw),
            ("Cooling_Electric_kW",meter.CoolingKw),("Fan_Electric_kW",meter.FanKw),
            ("UPS_Losses_kW",power.UpsLossesKw),("PUE",meter.Pue),("DCiE_pct",meter.DciePercent),
            ("Energy_Ratio_Valid",meter.Valid));
        Inspect(v,"MechanicalUPS",source,power.MechanicalOnBattery?"Battery":"Normal",valid,
            ("Battery_Charge_pct",power.MechanicalBatteryPercent),("Output_Power_kW",power.MechanicalOutputKw),
            ("Autonomy_min",power.MechanicalAutonomyMinutes),("On_Battery",power.MechanicalOnBattery),
            ("Backup_Available",power.MechanicalBackupAvailable),
            ("Bypass_Enabled",ScenarioFlag(v,panel,"Test_UPSMechanicalBypass")),("UPS_Fault",ScenarioFlag(v,panel,"Test_MechanicalUPSFault")));
        Inspect(v,"UPS",source,power.Source.ToString(),valid,("Autonomy_min",power.ItAutonomyMinutes),
            ("Load_pct",power.ItLoadPercent),("Battery_Charge_pct",power.BatteryPercent),
            ("Backup_Available",power.ItBackupAvailable),
            ("Bypass_Enabled",ScenarioFlag(v,panel,"Test_UPSTIBypass")));
        bool forced=ScenarioFlag(v,panel,"Test_AccessForced"),smoke=ScenarioFlag(v,panel,"Test_Smoke");
        InspectSecurity(v,source,valid,plant.DoorOpen,plant.DoorOpen&&!forced,forced,forced,smoke,alarm,acknowledged);
        Inspect(v,"Access",source,plant.DoorOpen?"Open":"Closed",valid,("Door_Open",plant.DoorOpen),
            ("Infiltration_m3s",plant.InfiltrationAirflow));
        if(v.Document.FindVisualByName("Room_Alarm_Beacon") is BoxVisual beacon)
            beacon.Color=alarm?(acknowledged?Color.Gold:Warm):Color.Gray;
        if(v.Document.FindVisualByName("Smoke_Status_Light") is BoxVisual smokeLight)
            smokeLight.Color=smoke?Warm:Color.Gray;
        Inspect(v,"Room",source,Get<string>(v,"ConnectionStatus","Running"),valid,
            ("Modeled_Outdoor_C",plant.OutdoorTemperature),("Estimated_Facility_Power_kW",meter.FacilityKw),
            ("Estimated_PUE",meter.Pue),("Estimated_DCiE_pct",meter.DciePercent),("Energy_Ratio_Valid",meter.Valid));
        SetText(v.Document,"Dashboard_PLC",$"{(local?"LOCAL":"ECHO")} | OUTDOOR {plant.OutdoorTemperature:F1} C ({weatherSource}) | PUE {(meter.Valid?meter.Pue.ToString("F2"):"--")}");
    }
}
