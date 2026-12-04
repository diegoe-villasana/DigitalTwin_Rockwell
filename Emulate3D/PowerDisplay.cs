using System.Drawing;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private static readonly Color PowerOn = Color.FromArgb(67, 222, 145);
    private static readonly Color PowerOff = Color.FromArgb(225, 78, 74);
    private static readonly Color PowerInactive = Color.FromArgb(70, 80, 90);

    private static void EnsurePowerDisplay(Document d)
    {
        if (d.FindVisualByName("Power_Panel") != null) return;
        Box(d, "Power_Panel", .56, .025, .49, 4.02, 2.407, 1.66, Frame);
        foreach (var (name, caption, height) in new[]
        {
            ("Utility", "GRID", 1.82), ("Generator", "GEN", 1.71),
            ("Transfer", "ATS", 1.60), ("Load", "IT", 1.49)
        })
        {
            Box(d, $"Power_{name}_Lamp", .045, .018, .047, 3.80, 2.38, height, PowerInactive);
            var text = Label(d, $"Power_{name}_Text", caption + " --", 3.84, 2.374, height + .035, .045);
            text.HorizontalAlign = HorizontalAlign.Left;
            text.VerticalAlign = VerticalAlign.Top;
            text.Color = Color.White;
        }
    }

    private static void ShowPowerState(Visual v, BackupPower? power, bool generatorFault = false, bool transferFault = false)
    {
        var d = v.Document;
        void Row(string name, string text, Color color)
        {
            SetText(d, $"Power_{name}_Text", text);
            if (d.FindVisualByName($"Power_{name}_Lamp") is BoxVisual lamp) lamp.Color = color;
        }

        string source = power?.Source.ToString().ToUpperInvariant() ?? "STOPPED";
        string generator = power == null ? "--" : !power.GeneratorRequested ? "STANDBY" :
            generatorFault ? "FAULT" : power.GeneratorOnLoad ? "ON LOAD" : power.GeneratorReady ? "READY" : "STARTING";
        string transfer = power == null ? "--" : power.Source == PowerSource.Utility ? "GRID" :
            power.GeneratorOnLoad ? "GENERATOR" : transferFault ? "FAULT" : "OPEN";
        Set(v, "Power_IT_Source", source);
        Set(v, "Power_Generator_State", generator);
        Set(v, "Power_ATS_Position", transfer);
        Set(v, "Power_UtilityAvailable", power?.UtilityAvailable ?? false);
        Set(v, "Power_UPS_SOC_pct", power?.BatteryPercent ?? 0);
        Set(v, "Power_HVAC_Ready", power?.CoolingReady ?? false);
        InspectPower(v,"Emulate3D power simulation",power!=null,power?.UtilityAvailable??false,source,generator,transfer,
            power?.BatteryPercent??0,Get<double>(v,"Power_IT_Served_kW",0),power?.CoolingReady??false,
            Get<bool>(v,"Test_UPSBatteryFault",false));
        if(!OperatingVisuals(v))return;
        Row("Utility", power == null ? "GRID --" : power.UtilityAvailable ? "GRID AVAILABLE" : "GRID LOST",
            power == null ? PowerInactive : power.UtilityAvailable ? PowerOn : PowerOff);
        Row("Generator", $"GEN {generator}", generator switch
        {
            "ON LOAD" => PowerOn, "STARTING" or "READY" => Color.Gold, "FAULT" => PowerOff, _ => PowerInactive
        });
        Row("Transfer", $"ATS {transfer}", transfer switch
        {
            "GRID" or "GENERATOR" => PowerOn, "OPEN" => Color.Gold, "FAULT" => PowerOff, _ => PowerInactive
        });
        Row("Load", power == null ? "IT --" : $"IT {source}", power?.Source switch
        {
            PowerSource.Battery => Color.Gold, PowerSource.Off => PowerOff, null => PowerInactive, _ => PowerOn
        });
        if (d.FindVisualByName("UPS_01_Status_Light") is BoxVisual ups)
            ups.Color = power?.Source switch
            {
                PowerSource.Battery => Color.Gold, PowerSource.Off => PowerOff, null => Color.Gray, _ => Cyan
            };
        for (int i = 0; i < 4; i++)
            if (d.FindVisualByName($"CeilingLight_{i}") is BoxVisual light)
                light.Color = power == null || power.Source is PowerSource.Utility or PowerSource.Generator
                    ? Color.FromArgb(231, 244, 250) : PowerInactive;
    }
}
