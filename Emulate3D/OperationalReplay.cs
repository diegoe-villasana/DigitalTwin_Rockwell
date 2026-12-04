using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using Demo3D.Common;
using Demo3D.Native;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private const int DaySeconds=86400;
    private static readonly string[] ReplayFiles={"racks_1s.csv","hvac_1s.csv","ups_1s.csv","outlets_1s.csv","plc_500ms.csv","alarms_100ms.csv","security_1s.csv"};
    private static readonly string[] ReplayFields=new[]{
        "Total_IT_kW","Room_Cold_Aisle_C","Room_Return_C","HVAC_Supply_C",
        "Outdoor_C","HVAC_Supply_Setpoint_C","Baseline_Cold_Aisle_C","Baseline_Max_Rack_Inlet_C",
        "HVAC1_Airflow_m3s","HVAC1_Sensible_Cooling_kW","HVAC1_Return_C","HVAC1_Supply_C","HVAC1_Operating",
        "HVAC2_Airflow_m3s","HVAC2_Sensible_Cooling_kW","HVAC2_Return_C","HVAC2_Supply_C","HVAC2_Operating",
        "UPS_Input_kW","UPS_Output_kW","UPS_Load_pct","UPS_Battery_SOC_pct","UPS_On_Battery","UPS_Mains_Available","UPS_Alarm",
        "HVAC1_VFD_Speed_Read","HVAC2_VFD_Speed_Read","HVAC_Active_Unit","Forecast_IT_kW_15min","CRAC_Setpoint_Anticipativo",
        "HVAC1_VFD_Error","HVAC2_VFD_Error","HVAC1_CRAC_Alarma_Filtro","HVAC2_CRAC_Alarma_Filtro"
    }.Concat(Enumerable.Range(1,4).SelectMany(r=>new[]{
        $"RACK{r}_RACK_Carga_kW",$"RACK{r}_Inlet_Bottom_C",$"RACK{r}_Inlet_Middle_C",$"RACK{r}_Inlet_Top_C",$"RACK{r}_Exhaust_C",$"RACK{r}_Inlet_RH_pct",
        $"OUTLET{r}_Airflow_m3s",$"OUTLET{r}_Supply_C",$"OUTLET{r}_Damper_pct",$"RACK{r}_RACK_Alarma_Humo"})).Concat(SecurityFields).ToArray();
    private sealed class ReplaySeries
    {
        public readonly Dictionary<string,double[]> Values=new(StringComparer.Ordinal);
        public double At(string name,int second)=>Values[name][second];
    }

    private static void InitializeOperationalProperties(Visual v)
    {
        Add(v,"Operational_Replay",typeof(bool),true,"00 Operational replay");
        Add(v,"Operational_Seek_s",typeof(int),0,"00 Operational replay");
        Add(v,"Operational_Speed_s_per_tick",typeof(int),60,"00 Operational replay");
        Add(v,"Operational_Time_s",typeof(int),0,"Operational outputs");
        Add(v,"Operational_Source",typeof(string),"Synthetic 24 h scenario, separate from CFD","Operational outputs");
        foreach(string key in ReplayFields)Add(v,"Operational_"+key,typeof(double),0.0,"Operational outputs");
    }

    private static ReplaySeries LoadReplay()
    {
        string root=Environment.GetEnvironmentVariable("OLYMPUS_ROOT") ??
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..",".."));
        string folder=Path.Combine(root,"data","operational_timeseries");
        var series=new ReplaySeries();
        var loadedFields=new HashSet<string>(StringComparer.Ordinal);
        DateTimeOffset? startUtc=null;
        foreach(var name in ReplayFields)series.Values.Add(name,new double[DaySeconds]);
        foreach(var file in ReplayFiles)
        {
            string path=Path.Combine(folder,file);
            if(!File.Exists(path))throw new FileNotFoundException("Operational scenario is missing",path);
            using var reader=new StreamReader(path);
            string[] header=(reader.ReadLine()??throw new IOException("Empty "+file)).Split(',');
            if(header.Distinct(StringComparer.Ordinal).Count()!=header.Length)
                throw new IOException("Duplicate columns in "+file);
            int timeIndex=Array.IndexOf(header,"Elapsed_s");
            int utcIndex=Array.IndexOf(header,"TimestampUTC");
            if(timeIndex<0||utcIndex<0)throw new IOException("Missing time columns in "+file);
            var selected=header.Select((field,index)=>(field,index))
                .Where(item=>series.Values.ContainsKey(item.field)).ToArray();
            if(selected.Length==0)throw new IOException("No operational fields in "+file);
            foreach(var (field,index) in selected)
                if(!loadedFields.Add(field))throw new IOException("Duplicate operational field: "+field);
            int stride=file=="plc_500ms.csv"?2:file=="alarms_100ms.csv"?10:1;
            int row=0;
            while(reader.ReadLine() is string line)
            {
                if(row%stride==0)
                {
                    int second=row/stride;
                    if(second>=DaySeconds)throw new IOException("Too many rows in "+file);
                    var cells=line.Split(',');
                    if(cells.Length!=header.Length ||
                       !double.TryParse(cells[timeIndex],NumberStyles.Float,CultureInfo.InvariantCulture,out double elapsed) || elapsed!=second ||
                       !DateTimeOffset.TryParse(cells[utcIndex],CultureInfo.InvariantCulture,DateTimeStyles.None,out var utc))
                        throw new IOException($"Invalid time grid at {file} row {row+2}");
                    startUtc??=utc;
                    if(utc!=startUtc.Value.AddSeconds(second))
                        throw new IOException($"Misaligned UTC time at {file} row {row+2}");
                    foreach(var (field,index) in selected)
                    {
                        if(index>=cells.Length||!double.TryParse(cells[index],NumberStyles.Float,CultureInfo.InvariantCulture,out double value)||!double.IsFinite(value))
                            throw new IOException($"Invalid {field} at {file} row {row+2}");
                        series.Values[field][second]=value;
                    }
                }
                row++;
            }
            if(row!=DaySeconds*stride)throw new IOException($"Incomplete {file}: {row} rows");
        }
        var missing=ReplayFields.Where(name=>!loadedFields.Contains(name)).ToArray();
        if(missing.Length>0)throw new IOException("Missing operational fields: "+string.Join(", ",missing));
        return series;
    }

    private IEnumerable RunOperationalReplay(Visual v)
    {
        ReplaySeries data;
        try { data=LoadReplay(); }
        catch(Exception ex)
        {
            Set(v,"ConnectionStatus","REPLAY DATA ERROR");
            Set(v,"Sim_DataValid",false);
            Trace("REPLAY_FAULT "+ex);
            UpdateDashboard(v);
            yield break;
        }
        int second=Math.Clamp(Get<int>(v,"Operational_Seek_s",0),0,DaySeconds-1);
        int lastSeek=second;
        Trace("REPLAY_LOADED seconds="+DaySeconds);
        if(Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_REPLAY")=="1")
        {
            try { VerifyReplayScenario(v,data); }
            catch(Exception ex){Trace("REPLAY_VERIFY_FAULT "+ex);throw;}
            Trace("VERIFIED_NATIVE_REPLAY");
            var imagePath=Environment.GetEnvironmentVariable("OLYMPUS_ROOM_IMAGE");
            if(!string.IsNullOrWhiteSpace(imagePath))
            {
                ApplyOperationalSample(v,data,50451);
                FrameRoomPhoto(v.Document);
                yield return Wait.ForSeconds(0.5);
                using var snapshot=v.Document.App.GenerateThumbnail(1600);
                snapshot.Save(imagePath,System.Drawing.Imaging.ImageFormat.Png);
                Trace("ROOM_IMAGE_SAVED "+imagePath);
                var entrancePath=Environment.GetEnvironmentVariable("OLYMPUS_ENTRANCE_IMAGE");
                if(!string.IsNullOrWhiteSpace(entrancePath))
                {
                    FrameRoomPhoto(v.Document,true);
                    yield return Wait.ForSeconds(0.5);
                    using var entrance=v.Document.App.GenerateThumbnail(1600);
                    entrance.Save(entrancePath,System.Drawing.Imaging.ImageFormat.Png);
                    FrameRoomPhoto(v.Document);
                    Trace("ENTRANCE_IMAGE_SAVED "+entrancePath);
                }
            }
            v.Document.App.StopRunning();
            yield break;
        }
        bool needsRender=true;
        while(true)
        {
            int requested=Get<int>(v,"Operational_Seek_s",0);
            if(requested!=lastSeek)
            {
                second=Math.Clamp(requested,0,DaySeconds-1);
                lastSeek=requested;
                needsRender=true;
            }
            bool running=Get<bool>(v,"Sim_RunCmd",true);
            if(running||needsRender)
            {
                ApplyOperationalSample(v,data,second);
                if (running && runHistory != null)
                    runHistory.Sample(second, "Replay", true,
                        ReplayFields.ToDictionary(name => name, name => (object?)data.Values[name][second]));
                needsRender=false;
                if(running)
                {
                    int speed=Math.Clamp(Get<int>(v,"Operational_Speed_s_per_tick",60),1,3600);
                    second=(second+speed)%DaySeconds;
                }
            }
            RefreshRoomDisplay(v,true);
            yield return Wait.ForSeconds(1);
        }
    }

    private void VerifyReplayScenario(Visual v,ReplaySeries data)
    {
        void Check(int time,bool hvac1,bool hvac2,bool battery)
        {
            ApplyOperationalSample(v,data,time);
            bool Seen(string name)=>Get<double>(v,"Operational_"+name,0)>0.5;
            if(Seen("HVAC1_Operating")!=hvac1||Seen("HVAC2_Operating")!=hvac2||Seen("UPS_On_Battery")!=battery)
                throw new IOException("Operational state mismatch at "+time);
            if(v.Document.FindVisualByName("CRAC_Status_Light") is not BoxVisual lamp1||
               v.Document.FindVisualByName("CRAC_02_Status_Light") is not BoxVisual lamp2||
               v.Document.FindVisualByName("UPS_01_Status_Light") is not BoxVisual ups)
                throw new IOException("Missing operational visual at "+time);
            if((time==50400&&lamp1.Color.ToArgb()!=Warm.ToArgb())||
               (hvac2&&lamp2.Color.ToArgb()!=Cyan.ToArgb())||
               (battery&&ups.Color.ToArgb()!=(Seen("UPS_Alarm")?Warm:Color.Gold).ToArgb()))
                throw new IOException("Operational visual state mismatch at "+time);
        }
        Check(0,true,false,false);
        Check(50400,false,false,false);
        Check(50445,false,true,false);
        Check(64800,false,true,true);
        bool Matches(string name)
        {
            double value=Get<double>(v,"Operational_"+name,double.NaN);
            return double.IsFinite(value)&&Math.Abs(value-data.At(name,64800))<=.001;
        }
        if(!Matches("Outdoor_C") || !Matches("HVAC_Supply_Setpoint_C") || !Matches("Baseline_Max_Rack_Inlet_C") ||
           v.Document.FindVisualByName("Dashboard_PLC") is not TextVisual contextPanel ||
           !contextPanel.Text.Contains("OUTDOOR") || !contextPanel.Text.Contains("BASE INLET"))
            throw new IOException("Weather/load comparison is not visible in native replay");
        Trace("REPLAY_SCENARIO_VERIFIED failover=45s ups=18:00");
        VerifySecurityReplay(v,data);
        VerifyReplayLifecycle(v);
    }

    private void VerifyReplayLifecycle(Visual v)
    {
        string? verification=Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_REPLAY");
        bool run=Get<bool>(v,"Sim_RunCmd",true),full=Get<bool>(v,"View_FullServerHeat",false);
        bool cutaway=Get<bool>(v,"View_FloorCutaway",false),labels=Get<bool>(v,"View_FloorLabels",false);
        int seek=Get<int>(v,"Operational_Seek_s",0);
        IEnumerator? playback=null;
        try
        {
            Environment.SetEnvironmentVariable("OLYMPUS_VERIFY_REPLAY",null);
            Set(v,"Sim_RunCmd",false);Set(v,"Operational_Seek_s",0);Set(v,"View_FullServerHeat",false);
            playback=RunOperationalReplay(v).GetEnumerator();
            if(!playback.MoveNext()||Get<int>(v,"Operational_Time_s",-1)!=0)
                throw new IOException("Paused replay did not start at requested time");
            if(v.Document.FindVisualByName(ServerName(1,1)) is not BoxVisual body||body.Color.ToArgb()!=Frame.ToArgb())
                throw new IOException("Neutral server display option failed");
            Set(v,"Operational_Seek_s",36000);Set(v,"View_FullServerHeat",true);
            Set(v,"View_FloorCutaway",true);Set(v,"View_FloorLabels",true);
            if(!playback.MoveNext()||Get<int>(v,"Operational_Time_s",-1)!=36000 ||
               body.Color.ToArgb()!=TemperatureColor(Get<double>(v,"R1_Inlet_C",22)).ToArgb() ||
               v.Document.FindVisualByName("FloorValue_00") is not TextVisual floor||!floor.Visible)
                throw new IOException("Paused seek or room display options failed");
            Set(v,"ConnectionStatus","REPLAY DATA ERROR");UpdateDashboard(v);
            if(Get<bool>(v,"Sim_DataValid",true)||
               v.Document.FindVisualByName("Dashboard_Status") is not TextVisual status||!status.Text.Contains("REPLAY DATA ERROR")||
               v.Document.FindVisualByName("UPS_01_Status_Light") is not BoxVisual ups||ups.Color.ToArgb()!=Color.Gray.ToArgb())
                throw new IOException("Invalid replay data still appears ready or active");
            Trace("REPLAY_LIFECYCLE_VERIFIED paused_start=0 paused_seek=36000 display_options=true invalid_display=true");
        }
        finally
        {
            (playback as IDisposable)?.Dispose();
            Environment.SetEnvironmentVariable("OLYMPUS_VERIFY_REPLAY",verification);
            Set(v,"Sim_RunCmd",run);Set(v,"Operational_Seek_s",seek);Set(v,"View_FullServerHeat",full);
            Set(v,"View_FloorCutaway",cutaway);Set(v,"View_FloorLabels",labels);
            Set(v,"ConnectionStatus","STOPPED");UpdateDashboard(v);
        }
    }

    private static void ClearOperationalDisplay(Visual v)
    {
        ResetSecurityDisplay(v);
        var d=v.Document;
        bool error=Get<string>(v,"ConnectionStatus","").StartsWith("REPLAY DATA ERROR",StringComparison.Ordinal);
        Set(v,"Sim_DataValid",false);
        Set(v,"Sim_ThermalAlarm",false);
        SetText(d,"Dashboard_Status",error?"REPLAY DATA ERROR  |  CHECK FILES":"REPLAY READY  |  PRESS PLAY");
        SetText(d,"Dashboard_Temperatures","COLD AISLE  -- C\nMAX RACK IN  -- C\nRETURN AIR  -- C");
        SetText(d,"Dashboard_Airflow","HVAC 1  -- m3/s\nHVAC 2  -- m3/s\nUPS SOC  -- %");
        SetText(d,"Dashboard_Sequence","24 H SCENARIO  |  NO VALID SAMPLE");
        SetText(d,"Dashboard_PLC","SYNTHETIC SIGNALS");
        SetText(d,"Map_Legend","SYNTHETIC REPLAY / CFD FLOOR UNAVAILABLE\nPLC / OPTIX CONNECTION NOT ACTIVE");
        foreach(var name in new[]{"CRAC_Status_Light","CRAC_02_Status_Light","UPS_01_Status_Light"})
            if(d.FindVisualByName(name) is BoxVisual lamp)lamp.Color=Color.Gray;
        for(int r=1;r<=4;r++)
        {
            SetText(d,$"R{r}_Readout","IN -- C\nIT -- kW");
            foreach(var name in new[]{$"R{r}_StatusLight",$"Outlet_{r:00}_Diffuser"})
                if(d.FindVisualByName(name) is BoxVisual lamp)lamp.Color=Color.Gray;
            for(int u=1;u<=20;u++)foreach(int cpu in new[]{1,2})
                if(d.FindVisualByName($"R{r}_CPU{cpu}_U{u:00}") is BoxVisual strip)strip.Color=Color.Gray;
        }
        for(int i=0;i<12;i++)
        {
            SetText(d,$"FloorValue_{i:00}","NO CFD DATA");
            foreach(var prefix in new[]{"FloorHeat_","FloorFlow_","FloorTip_"})
                if(d.FindVisualByName($"{prefix}{i:00}") is BoxVisual box)box.Color=Color.Gray;
            foreach(int side in new[]{-1,1})
                if(d.FindVisualByName($"FloorWing_{i:00}_{side}") is BoxVisual wing)wing.Color=Color.Gray;
        }
        RefreshRoomDisplay(v,true);
    }

    private static void ApplyOperationalSample(Visual v,ReplaySeries data,int second)
    {
        const string source="Recorded synthetic scenario";
        double N(string name)=>data.At(name,second);
        foreach(string name in ReplayFields)Set(v,"Operational_"+name,N(name));
        Set(v,"Operational_Time_s",second);
        Set(v,"Sim_DataValid",true);
        Set(v,"Sim_ThermalAlarm",Enumerable.Range(1,4).Any(r=>N($"RACK{r}_Inlet_Top_C")>27));
        Set(v,"ConnectionStatus","24 H SCENARIO REPLAY");
        Set(v,"Rack_InletTemp_C",Enumerable.Range(1,4).Average(r=>N($"RACK{r}_Inlet_Middle_C")));
        Set(v,"Rack_OutletTemp_C",Enumerable.Range(1,4).Average(r=>N($"RACK{r}_Exhaust_C")));
        Set(v,"CRAC_Flow_m3s",N("HVAC1_Airflow_m3s")+N("HVAC2_Airflow_m3s"));
        Set(v,"Sim_LastUpdateUTC",DateTime.UtcNow.ToString("O"));
        for(int r=1;r<=4;r++)
        {
            double inlet=N($"RACK{r}_Inlet_Middle_C"),outlet=N($"RACK{r}_Exhaust_C");
            Set(v,$"R{r}_Inlet_C",inlet);Set(v,$"R{r}_Outlet_C",outlet);
            Set(v,$"R{r}_Power_W",N($"RACK{r}_RACK_Carga_kW")*1000);
            double flow=N($"OUTLET{r}_Airflow_m3s");
            Set(v,$"R{r}_Supply_m3s",flow);
            InspectRack(v,r,source,true,inlet,outlet,flow,N($"RACK{r}_RACK_Carga_kW"),
                N($"OUTLET{r}_Supply_C"),inlet>27?"Thermal alarm":"Replay running");
            Inspect(v,$"Outlet{r}",source,flow>.05?"Air supplied":"No airflow",true,("Damper_pct",N($"OUTLET{r}_Damper_pct")));
            SetText(v.Document,$"R{r}_Readout",$"IN {inlet:F1} C\nIT {N($"RACK{r}_RACK_Carga_kW"):F1} kW");
            if(v.Document.FindVisualByName($"R{r}_StatusLight") is BoxVisual light)
                light.Color=inlet>27?Warm:inlet>24?Color.Gold:Cyan;
            if(v.Document.FindVisualByName($"Outlet_{r:00}_Diffuser") is BoxVisual diffuser)
                diffuser.Color=N($"OUTLET{r}_Airflow_m3s")>.05?Cyan:Metal;
            if(LegacyDisplayTest)for(int u=1;u<=20;u++)
            {
                if(v.Document.FindVisualByName(ServerName(r,u)) is BoxVisual body)
                    body.Color=Get<bool>(v,"View_FullServerHeat",false)?TemperatureColor(inlet):Frame;
                foreach(int cpu in new[]{1,2})
                    if(v.Document.FindVisualByName($"R{r}_CPU{cpu}_U{u:00}") is BoxVisual strip)
                        strip.Color=TemperatureColor(outlet);
            }
        }
        foreach(int unit in new[]{1,2})
        {
            bool fault=N($"HVAC{unit}_VFD_Error")>0.5;
            bool running=N($"HVAC{unit}_Operating")>0.5;
            InspectHvac(v,unit,source,true,running,fault,N($"HVAC{unit}_VFD_Speed_Read"),N($"HVAC{unit}_Airflow_m3s"),
                N($"HVAC{unit}_Return_C"),N($"HVAC{unit}_Supply_C"),N($"HVAC{unit}_Sensible_Cooling_kW"),0);
            string name=unit==1?"CRAC_Status_Light":"CRAC_02_Status_Light";
            if(v.Document.FindVisualByName(name) is BoxVisual light)
                light.Color=fault?Warm:running?Cyan:Color.Gray;
        }
        if(v.Document.FindVisualByName("UPS_01_Status_Light") is BoxVisual ups)
            ups.Color=N("UPS_Alarm")>0.5?Warm:N("UPS_On_Battery")>0.5?Color.Gold:Cyan;
        string clock=TimeSpan.FromSeconds(second).ToString(@"hh\:mm\:ss",CultureInfo.InvariantCulture);
        int active=(int)N("HVAC_Active_Unit");
        SetText(v.Document,"Dashboard_Status",$"REPLAY  {clock}  |  HVAC {active} ACTIVE");
        SetText(v.Document,"Dashboard_Temperatures",$"COLD AISLE  {N("Room_Cold_Aisle_C"):F1} C\nMAX RACK IN  {Enumerable.Range(1,4).Max(r=>N($"RACK{r}_Inlet_Top_C")):F1} C\nRETURN AIR  {N("Room_Return_C"):F1} C");
        SetText(v.Document,"Dashboard_Airflow",$"HVAC 1  {N("HVAC1_Airflow_m3s"):F2} m3/s\nHVAC 2  {N("HVAC2_Airflow_m3s"):F2} m3/s\nUPS SOC  {N("UPS_Battery_SOC_pct"):F1} %");
        ApplySecuritySample(v,data,second);
        bool utility=N("UPS_Mains_Available")>.5;
        string powerSource=N("UPS_On_Battery")>.5?"BATTERY":utility?"UTILITY":"Unavailable";
        InspectPower(v,source,true,utility,powerSource,"Unavailable","Unavailable",N("UPS_Battery_SOC_pct"),
            N("UPS_Output_kW"),N("HVAC_Active_Unit")>0,N("UPS_Alarm")>.5);
        Inspect(v,"UPS",source,powerSource,true,("UPS_Load_pct",N("UPS_Load_pct")),("UPS_Input_kW",N("UPS_Input_kW")));
        InspectRoom(v,source,"Replay running",true,second,N("Room_Cold_Aisle_C"),0,N("HVAC_Supply_C"),N("Room_Return_C"),
            N("HVAC1_Airflow_m3s")+N("HVAC2_Airflow_m3s"),false);
        Inspect(v,"Room",source,"Replay running",true,("Outdoor_C",N("Outdoor_C")),("Forecast_IT_kW_15min",N("Forecast_IT_kW_15min")));
        SetText(v.Document,"Dashboard_PLC",$"OUTDOOR  {N("Outdoor_C"):F1} C  |  IT FORECAST  {N("Forecast_IT_kW_15min"):F1} kW\nSUPPLY SP  {N("HVAC_Supply_Setpoint_C"):F1} C  |  BASE INLET  {N("Baseline_Max_Rack_Inlet_C"):F1} C");
        SetText(v.Document,"Map_Legend","SYNTHETIC WEATHER / CONTROL COMPARISON\nPLC / OPTIX CONNECTION NOT ACTIVE");
        if(second%600==0||second==50400||second==50445||second==64800)
            Trace($"REPLAY t={second} hvac1={N("HVAC1_Operating")} hvac2={N("HVAC2_Operating")} upsBattery={N("UPS_On_Battery")} maxRack={Enumerable.Range(1,4).Max(r=>N($"RACK{r}_Inlet_Top_C")):F2}");
    }
}
