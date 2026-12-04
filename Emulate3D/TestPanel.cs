using System.Drawing;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private const string TestPanelName = "Panel_de_Pruebas_Olympus";
    private const string PanelEnabled = "Activar_panel";
    private const string PanelFaults = "Usar_fallas_y_acceso_del_panel";
    private const string PanelReadings = "09 Lecturas en vivo";
    private static readonly Dictionary<string, (string Label, string Category)> ScenarioFlags = new()
    {
        ["Test_MainsFailure"] = ("Corte_de_red", "03 Energia"),
        ["Test_GeneratorFault"] = ("Falla_generador", "03 Energia"),
        ["Test_ATSFault"] = ("Falla_transferencia_ATS", "03 Energia"),
        ["Test_UPSBatteryFault"] = ("Falla_bateria_UPS_TI", "03 Energia"),
        ["Test_MechanicalUPSFault"] = ("Falla_UPS_mecanico", "03 Energia"),
        ["Test_UPSTIBypass"] = ("Bypass_UPS_TI", "03 Energia"),
        ["Test_UPSMechanicalBypass"] = ("Bypass_UPS_mecanico", "03 Energia"),
        ["Test_HVAC1_Fault"] = ("Falla_HVAC_1", "04 HVAC y sensores"),
        ["Test_HVAC2_Fault"] = ("Falla_HVAC_2", "04 HVAC y sensores"),
        ["Test_TempSensorFault"] = ("Falla_sensor_temperatura", "04 HVAC y sensores"),
        ["Test_HumiditySensorFault"] = ("Falla_sensor_humedad", "04 HVAC y sensores"),
        ["Test_Smoke"] = ("Humo_detectado", "05 Acceso y alarma"),
        ["Test_AccessForced"] = ("Acceso_forzado", "05 Acceso y alarma"),
        ["Alarm_Acknowledge"] = ("Reconocer_alarma", "05 Acceso y alarma"),
        ["Alarm_Reset"] = ("Restablecer_alarma", "05 Acceso y alarma"),
    };

    private static void EnsureTestPanel(Visual controller)
    {
        var document = controller.Document;
        var panel = document.FindVisualByName(TestPanelName) as BoxVisual ??
            Box(document, TestPanelName, .01, .01, .01, 0, 0, 0, Color.Transparent);
        panel.Visible = false;
        Input(PanelEnabled, false, "00 Activacion");
        Input(PanelFaults, false, "00 Activacion");
        Input("Aplicar_temperatura_sala", false, "01 Clima de sala");
        Input("Temperatura_sala_objetivo_C", 22f, "01 Clima de sala");
        Input("Aplicar_humedad_sala", false, "01 Clima de sala");
        Input("Humedad_sala_objetivo_pctRH", 40f, "01 Clima de sala");
        Input("Usar_clima_exterior_manual", false, "02 Clima exterior");
        Input("Temperatura_exterior_C", 33f, "02 Clima exterior");
        Input("Humedad_exterior_pctRH", 60f, "02 Clima exterior");
        Input("Aplicar_carga_baterias", false, "03 Energia");
        Input("Bateria_UPS_TI_objetivo_pct", 100f, "03 Energia");
        Input("Bateria_UPS_mecanico_objetivo_pct", 100f, "03 Energia");
        Input("Abrir_puerta", false, "05 Acceso y alarma");
        foreach (var (label, category) in ScenarioFlags.Values)
            Input(label, false, category);
        Input("Usar_mando_HVAC_local", false, "06 HVAC manual solo en modo local");
        Input("Consigna_impulsion_C", 22f, "06 HVAC manual solo en modo local");
        for (int hvac = 1; hvac <= 2; hvac++)
        {
            Input($"Encender_HVAC_{hvac}", hvac == 1, "06 HVAC manual solo en modo local");
            Input($"Velocidad_HVAC_{hvac}_pct", 70f, "06 HVAC manual solo en modo local");
        }
        for (int rack = 1; rack <= 4; rack++)
        {
            string category = $"07 Rack {rack} - cargas en kW";
            Input($"Usar_cargas_R{rack}", false, category);
            Input($"R{rack}_Carga_total_kW", (float)ExternalPlant.RackRatedKw, category);
            for (int unit = 1; unit <= ExternalPlant.ServersPerRack; unit++)
                Input(ServerInput(rack, unit), -1f, category);
            Readout(panel, $"R{rack}_Potencia_servida_kW", 0);
        }
        Readout(panel, "Estado", "Detenido");
        Readout(panel, "Temperatura_sala_C", 0);
        Readout(panel, "Humedad_sala_pctRH", 0);
        Readout(panel, "Potencia_TI_servida_kW", 0);
        Readout(panel, "Potencia_total_kW", 0);
        Readout(panel, "Energia_total_kWh", 0);
        Readout(panel, "PUE", "--");
        Readout(panel, "Fuente_electrica_TI", "--");
        Readout(panel, "Velocidad_efectiva_HVAC_1_Hz", 0);

        void Input(string name, object initial, string category)
        {
            if (!panel.CustomPropertyDefined(name))
                panel.AddCustomProperty(name, initial.GetType(), initial, category);
        }
    }

    private static string ServerInput(int rack, int unit) => $"R{rack}_Servidor_{unit:00}_kW";

    private static void Readout(Visual panel, string name, object value)
    {
        if (value is double or int) value = Convert.ToSingle(value);
        if (!panel.CustomPropertyDefined(name))
            panel.AddCustomProperty(name, value.GetType(), value, PanelReadings);
        var property = panel.GetCustomProperty(name);
        if (!Equals(property.Value, value)) property.Value = value;
        if (!property.ReadOnly) property.ReadOnly = true;
    }

    private static bool PanelOption(Visual panel, string name) =>
        Get<bool>(panel, PanelEnabled, false) && Get<bool>(panel, name, false);

    private static bool ScenarioFlag(Visual controller, Visual panel, string name) =>
        PanelOption(panel, PanelFaults) ? Get<bool>(panel, ScenarioFlags[name].Label, false) : Get<bool>(controller, name, false);

    private static double PanelNumber(Visual panel, string name, double minimum, double maximum, double fallback)
    {
        double value = Get<double>(panel, name, fallback);
        return double.IsFinite(value) && value >= minimum && value <= maximum ? value : fallback;
    }

    private static void ApplyPanelEvents(Visual panel, ExternalPlant plant, BackupPower power)
    {
        if (PanelOption(panel, "Aplicar_temperatura_sala"))
        {
            plant.SetRoomTemperature(PanelNumber(panel, "Temperatura_sala_objetivo_C", -20, 60, plant.Temperature));
            Set(panel, "Aplicar_temperatura_sala", false);
        }
        if (PanelOption(panel, "Aplicar_humedad_sala"))
        {
            plant.SetRoomHumidity(PanelNumber(panel, "Humedad_sala_objetivo_pctRH", 0, 100, plant.Humidity));
            Set(panel, "Aplicar_humedad_sala", false);
        }
        if (PanelOption(panel, "Aplicar_carga_baterias"))
        {
            power.SetBatteryCharge(
                PanelNumber(panel, "Bateria_UPS_TI_objetivo_pct", 0, 100, power.BatteryPercent),
                PanelNumber(panel, "Bateria_UPS_mecanico_objetivo_pct", 0, 100, power.MechanicalBatteryPercent));
            Set(panel, "Aplicar_carga_baterias", false);
        }
    }

    private static void PublishTestPanel(Visual panel, Visual controller, ExternalPlant plant, BackupPower power,
        FacilityEnergyMeter meter, double[] served, bool live, bool local)
    {
        string mode = local ? "Local" : "Logix Echo";
        Readout(panel, "Estado", !live ? $"En espera - {mode}" :
            Get<bool>(panel, PanelEnabled, false) ? $"Pruebas activas - {mode}" : $"Panel desactivado - {mode}");
        Readout(panel, "Temperatura_sala_C", plant.Temperature);
        Readout(panel, "Humedad_sala_pctRH", plant.Humidity);
        Readout(panel, "Potencia_TI_servida_kW", power.ItOutputKw);
        Readout(panel, "Potencia_total_kW", meter.FacilityKw);
        Readout(panel, "Energia_total_kWh", meter.FacilityKWh);
        Readout(panel, "PUE", meter.Valid ? FormattableString.Invariant($"{meter.Pue:F3}") : "--");
        Readout(panel, "Fuente_electrica_TI", Get<string>(controller, "Power_IT_Source", "--"));
        Readout(panel, "Velocidad_efectiva_HVAC_1_Hz", plant.Speed[0] * ExternalPlant.VfdFullScaleHz / 100);
        for (int rack = 1; rack <= served.Length; rack++)
            Readout(panel, $"R{rack}_Potencia_servida_kW", served[rack - 1]);
    }
}
