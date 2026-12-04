using System;
using System.IO;
using System.Collections;
using System.Drawing;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Demo3D.Common;
using Demo3D.Native;
using Demo3D.Visuals;

namespace Demo3D.Components;

[Auto]
public sealed partial class Component
{
    [Auto] private PrintDelegate? print;
    private int sequence;
    private int updates;
    private static bool VerificationMode => Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_MODE")=="1";
    private static bool RoomVerification => Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_ROOM")=="1";
    public Component() { }
    public Component(Visual visual) { Trace("BOUND " + visual.Name); }

    private static void Trace(string message)
    {
        var path=Environment.GetEnvironmentVariable("OLYMPUS_NATIVE_LOG");
        if(!string.IsNullOrWhiteSpace(path))File.AppendAllText(path,DateTime.UtcNow.ToString("O")+" "+message+Environment.NewLine);
    }

    [Auto] private void OnLoaded(Visual visual)
    {
        // These colors and transforms change at runtime; do not merge them into static meshes.
        visual.Document.Scene.OptimizeStaticVisuals=false;
        bool upgradeCamera=visual.Document.FindVisualByName("Finish_ArchitectureComplete")==null;
        EnsureScene(visual.Document,visual);
        EnsureOfflineRoom(visual);
        EnsureRackProbes(visual);
        EnsureRackDoorControls(visual.Document);
        EnsureTestPanel(visual);
        EnsureContinuousPanel(visual);
        if(visual is BoxVisual marker)marker.Visible=false;
        if(upgradeCamera)SaveRoomPhotoViews(visual.Document);
        InitializeProperties(visual);
        ResetInspection(visual);
        ShowTelemetry(visual);
        InvalidateExternal(visual);
        ShowPowerState(visual,null);
        Set(visual,"Sim_DataValid",false);Set(visual,"Sim_Busy",false);Set(visual,"PLC_DataValid",false);Set(visual,"PLC_Busy",false);
        RefreshInterface(visual);
        visual.Document.Scene.PhysicsEnabled=false;
        UpdateDashboard(visual);
        HideInspectionOverlays(visual);
        if(VerifyInspectionMode)VerifyInspectionInventory(visual);
        var serverCount=Enumerable.Range(1,4).Sum(r=>Enumerable.Range(1,20).Count(u=>visual.Document.FindVisualByName(ServerName(r,u)) is BoxVisual));
        var floorCount=Enumerable.Range(0,12).Count(i=>visual.Document.FindVisualByName($"FloorHeat_{i:00}") is BoxVisual);
        if(serverCount!=80||floorCount!=12)throw new IOException("Incomplete four-rack geometry");
        Trace($"LOADED servers={serverCount} floorZones={floorCount}");
        var output=Environment.GetEnvironmentVariable("OLYMPUS_BUILD_OUTPUT");
        if(!string.IsNullOrWhiteSpace(output))
        {
            if(Environment.GetEnvironmentVariable("OLYMPUS_SAVE_ECHO_IO")=="1")
                EchoLink.Configure(visual);
            if(Environment.GetEnvironmentVariable("OLYMPUS_SAVE_OFFLINE_ROOM")=="1")
            {
                Set(visual,"Local_Test_Control",true);
                Set(visual,"External_Control",true);
                Set(visual,"Interior_Cutaway",false);
                foreach(string scenario in new[]{"Test_MainsFailure","Test_GeneratorFault","Test_ATSFault",
                    "Test_UPSBatteryFault","Test_MechanicalUPSFault","Test_UPSTIBypass","Test_UPSMechanicalBypass",
                    "Test_HVAC1_Fault","Test_HVAC2_Fault","Test_TempSensorFault","Test_HumiditySensorFault","Test_Smoke","Test_AccessForced"})
                    Set(visual,scenario,false);
                ApplyRoomCutaway(visual);
            }
            SaveRoomPhotoViews(visual.Document);
            visual.Document.Path=Path.GetFullPath(output);
            visual.Document.Save((System.Drawing.Image)null!);
            Trace("SAVED "+visual.Document.Path);
            ExportInterface(visual,Path.Combine(Path.GetDirectoryName(output)!,"PLC_TAG_MAP.csv"));
            ExportExternalInterface(visual,Path.Combine(Path.GetDirectoryName(output)!,"EXTERNAL_CONTROL_TAG_MAP.csv"));
        }
        if(Environment.GetEnvironmentVariable("OLYMPUS_CLI_TEST")!="1"&&(Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_EXTERNAL")=="1"||Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_REPLAY")=="1" || VerificationMode))
        {
            if(!visual.Document.App.StartRunning(RunMode.Normal))
                throw new IOException("Native replay verification could not start Play");
            Trace("REPLAY_AUTOSTARTED");
        }
    }

    [Auto] private void OnCustomPropertyUpdated(Visual visual, string propertyName)
    {
        if (propertyName == "View_TelemetryPanel") ShowTelemetry(visual);
        if (propertyName == "Interior_Cutaway") ApplyRoomCutaway(visual);
        if (propertyName == "Show_Heat_And_Flow")
        {
            HideInspectionOverlays(visual);
            if (!Get<bool>(visual,"Show_Heat_And_Flow",true)) LiveAirTracers.Hide(visual.Document);
        }
    }

    [Auto] private void OnReset(Visual visual)
    {
        EndRunHistory(visual, "Stop/Reset");
        if (visual.Document.FindVisualByName(ContinuousPanelName) is Visual continuousPanel)
            ResetContinuousReadouts(continuousPanel);
        Set(visual,"External_Time_s",0f);
        echoLink?.Dispose();echoLink=null;
        siteWeather?.Dispose();siteWeather=null;
        InitializeProperties(visual);Set(visual,"Sim_DataValid",false);
        InvalidateExternal(visual);
        ShowPowerState(visual,null);
        Set(visual,"Power_IT_Served_kW",0);
        Set(visual,"PLC_DataValid",false);Set(visual,"PLC_Busy",false);Set(visual,"PLC_Ready",false);Set(visual,"Sim_Busy",false);lastGoodUtc=DateTime.MinValue;
        Set(visual,"ConnectionStatus","STOPPED | PRESS PLAY");UpdateDashboard(visual);
        ShowTelemetry(visual);
        ResetInspection(visual);
        ResetRackProbes(visual);
        LiveAirTracers.Hide(visual.Document);
        HideInspectionOverlays(visual);
        if (visual.Document.FindVisualByName(TestPanelName) is Visual panel)
        {
            Readout(panel, "Estado", "Detenido");
            foreach (string command in new[] { "Aplicar_temperatura_sala", "Aplicar_humedad_sala", "Aplicar_carga_baterias" })
                Set(panel, command, false);
        }
    }

    [Auto]
    private IEnumerable OnInitialize(Visual visual)
    {
        sequence = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds()%2000000000);
        EnsureScene(visual.Document, visual);
        InitializeProperties(visual);
        lastPlcRequest=Get<int>(visual,"PLC_DoneSeq",0);
        if(Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_REPLAY")=="1")Set(visual,"External_Control",false);
        if(VerificationMode)Set(visual,"CRAC_Fan_PWM",45.0);
        if(RoomVerification){Set(visual,"PLC_Mode",true);Set(visual,"PLC_RequestSeq",1);lastPlcRequest=0;}
        Trace("INITIALIZED");
        BeginRunHistory(visual);
        try
        {
            foreach(var step in RunPlant(visual))yield return step;
        }
        finally
        {
            EndRunHistory(visual, "Fin de ejecución");
        }
    }

    private static void InitializeProperties(Visual visual)
    {
        InitializeInterface(visual);
        Add(visual, "Sim_RunCmd", typeof(bool), true, "PLC Commands");
        Add(visual, "CRAC_Fan_PWM", typeof(double), 72.0, "PLC Commands");
        Add(visual, "CRAC_SupplyTemp_C", typeof(double), 22.0, "PLC Commands");
        Add(visual, "CRAC_Capacity", typeof(double), 1.0, "PLC Commands");
        Add(visual, "ConnectionStatus", typeof(string), "WAITING FOR MATLAB", "MATLAB Outputs");
        foreach (var n in new[] { "Rack_InletTemp_C", "Rack_OutletTemp_C", "CPU1_Temp_C", "CPU2_Temp_C", "CPU1_Heatsink_C", "CPU2_Heatsink_C", "CRAC_Flow_m3s", "Rack_DemandFlow_m3s", "Recirculation_Fraction" })
            Add(visual, n, typeof(double), 0.0, "MATLAB Outputs");
        Add(visual, "Sim_DataValid", typeof(bool), false, "MATLAB Outputs");
        Add(visual, "Sim_ThermalAlarm", typeof(bool), false, "MATLAB Outputs");
        Add(visual, "Sim_Heartbeat", typeof(int), 0, "MATLAB Outputs");
        Add(visual, "Sim_InputSeq", typeof(int), 0, "Transactions");
        Add(visual, "Sim_OutputSeq", typeof(int), 0, "Transactions");
        Add(visual, "Sim_ResetCmd", typeof(bool), false, "PLC Commands");
        Add(visual,"Sim_Busy",typeof(bool),false,"MATLAB Outputs");
        Add(visual,"Sim_LastUpdateUTC",typeof(string),"","MATLAB Outputs");
        Add(visual,"MATLAB_Time_s",typeof(double),0.0,"MATLAB Outputs");
        InitializeOperationalProperties(visual);
        InitializeExternal(visual);
        for(int r=1;r<=4;r++)
        {
            Add(visual,$"R{r}_CPU1_Load_W",typeof(double),80.0+25*r,"Rack Commands");
            Add(visual,$"R{r}_CPU2_Load_W",typeof(double),70.0+25*r,"Rack Commands");
            Add(visual,$"R{r}_ServerFan_PWM",typeof(double),72.0,"Rack Commands");
            foreach(var name in new[]{"CPU1_C","CPU2_C","Inlet_C","Outlet_C","Supply_m3s","Demand_m3s","Power_W","Recirculation"})
                Add(visual,$"R{r}_{name}",typeof(double),0.0,"Rack Outputs");
        }
    }

    private IEnumerable RunPlant(Visual visual)
    {
        if(Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_EXTERNAL")=="1")
        {
            foreach(var step in VerifyExternal(visual))yield return step;
            yield break;
        }
        if(Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_LOCAL")=="1")
        {
            foreach(var step in VerifyLocalPower(visual))yield return step;
            yield break;
        }
        if(Get<bool>(visual,"Local_Test_Control",false)&&Environment.GetEnvironmentVariable("OLYMPUS_FORCE_NATIVE_ECHO")!="1"&&!VerificationMode&&!RoomVerification&&
            Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_REPLAY")!="1")
        {
            foreach(var step in RunExternal(visual,true))yield return step;
            yield break;
        }
        if(ExternalSelected(visual))
        {
            foreach(var step in RunExternal(visual))yield return step;
            yield break;
        }
        if(Get<bool>(visual,"Operational_Replay",true)&&!VerificationMode&&!RoomVerification)
        {
            foreach(var step in RunOperationalReplay(visual))yield return step;
            yield break;
        }
        while (true)
        {
            RefreshInterface(visual);
            yield return Wait.ForSeconds(1);
            if (!Get<bool>(visual, "Sim_RunCmd", true)) continue;
            bool plcMode=Get<bool>(visual,"PLC_Mode",false);
            int plcRequest=Get<int>(visual,"PLC_RequestSeq",0);
            if(plcMode&&(plcRequest<=0||plcRequest==lastPlcRequest))
            {
                if(RoomVerification&&updates==1&&plcRequest==1){Trace("PLC_DUPLICATE_IGNORED seq=1");Set(visual,"CRAC_Fan_PWM",110.0);Set(visual,"PLC_RequestSeq",2);}
                continue;
            }
            if(plcMode)lastPlcRequest=plcRequest;
            sequence++;
            Set(visual, "Sim_InputSeq", sequence);
            Task<string>? pending = null;
            try
            {
                ValidateCommand(visual);
                var request = new
                {
                    schemaVersion = 1,
                    dt_s = 1.0,
                    Reset = Get<bool>(visual, "Sim_ResetCmd", false),
                    InputSequence = sequence,
                    CPU1_W_per_server = 155.0,
                    CPU2_W_per_server = 145.0,
                    ServerFanPWM_cmd_pct = 72.0,
                    CRAC_PWM_cmd_pct = Get<double>(visual, "CRAC_Fan_PWM", 72),
                    CRAC_capacity_fraction = Get<double>(visual, "CRAC_Capacity", 1),
                    CRAC_supply_temp_C = Get<double>(visual, "CRAC_SupplyTemp_C", 22),
                    RackLoads = Enumerable.Range(1,4).Select(r=>new {
                        CPU1_W=Get<double>(visual,$"R{r}_CPU1_Load_W",155),
                        CPU2_W=Get<double>(visual,$"R{r}_CPU2_Load_W",145),
                        ServerFan_pct=Get<double>(visual,$"R{r}_ServerFan_PWM",72)}).ToArray()
                };
                var packet = JsonSerializer.Serialize(request);
                if(plcMode&&Get<int>(visual,"PLC_RequestSeq",0)!=plcRequest)throw new ArgumentException("PLC commit changed during snapshot");
                pending = Task.Run(() => Exchange(packet));
            }
            catch (Exception ex)
            {
                Set(visual, "ConnectionStatus", "COMMAND REJECTED: " + ex.Message);
                Set(visual, "Sim_DataValid", false);
                Set(visual,"PLC_DataValid",false);Set(visual,"PLC_FaultCode",10);
                if(plcMode)Set(visual,"PLC_DoneSeq",plcRequest);
                Trace("COMMAND_REJECTED seq="+plcRequest+" "+ex.Message);
                if(RoomVerification&&plcRequest==2){Set(visual,"CRAC_Fan_PWM",90.0);Set(visual,"PLC_RequestSeq",3);}
                UpdateDashboard(visual);
            }
            if (pending == null) continue;
            Set(visual, "ConnectionStatus", "CALCULATING — waiting for Ubuntu CFD");
            Set(visual, "Sim_Busy", true);
            Set(visual,"PLC_Busy",true);Set(visual,"PLC_DataValid",false);Set(visual,"PLC_FaultCode",0);
            UpdateDashboard(visual);
            while (!pending.IsCompleted)
            {
                RefreshInterface(visual);
                // CLI runs simulated time as fast as possible; bound its verification loop.
                if(VerificationMode)System.Threading.Thread.Sleep(5);
                yield return Wait.ForSeconds(0.1);
            }
            Set(visual,"Sim_Busy",false);
            try
            {
                ApplyResponse(visual, pending.GetAwaiter().GetResult(), sequence);
                RecordCfdHistory(visual);
                lastGoodUtc=DateTime.UtcNow;
                Set(visual,"PLC_FaultCode",0);Set(visual,"PLC_DataValid",true);
                Set(visual,"PLC_Heartbeat",(Get<int>(visual,"PLC_Heartbeat",0)+1)%2000000000);
                if(plcMode){Set(visual,"PLC_AckSeq",plcRequest);Set(visual,"PLC_DoneSeq",plcRequest);}
                Set(visual,"PLC_Busy",false);RefreshInterface(visual);
                Set(visual, "Sim_ResetCmd", false);
                Trace("UPDATE "+pending.GetAwaiter().GetResult());
                updates++;
                if(VerificationMode)
                {
                    Trace("VISIBLE "+JsonSerializer.Serialize(new { sequence,
                      serverColor=((BoxVisual)visual.Document.FindVisualByName("R1_CPU1_U01")).Color.ToArgb(),
                      floorColor=((BoxVisual)visual.Document.FindVisualByName("FloorHeat_00")).Color.ToArgb(),
                      arrowWidth=((BoxVisual)visual.Document.FindVisualByName("FloorFlow_00")).Width,
                      label=((TextVisual)visual.Document.FindVisualByName("Dashboard_Temperatures")).Text,
                      rackColors=Enumerable.Range(1,4).Select(r=>((BoxVisual)visual.Document.FindVisualByName($"R{r}_CPU1_U01")).Color.ToArgb()).ToArray(),
                      bodyColors=Enumerable.Range(1,4).Select(r=>((BoxVisual)visual.Document.FindVisualByName(ServerName(r,1))).Color.ToArgb()).ToArray(),
                      plcAck=Get<int>(visual,"PLC_AckSeq",0),plcDone=Get<int>(visual,"PLC_DoneSeq",0),plcValid=Get<bool>(visual,"PLC_DataValid",false),plcFault=Get<int>(visual,"PLC_FaultCode",0),
                      floorVisible=((BoxVisual)visual.Document.FindVisualByName("FloorHeat_00")).Visible,
                      rackLabels=Enumerable.Range(1,4).Select(r=>((TextVisual)visual.Document.FindVisualByName($"R{r}_Readout")).Text).ToArray(),
                      time=Get<double>(visual,"CFD_Time_s",0),valid=Get<bool>(visual,"Sim_DataValid",false)}));
                    if(!RoomVerification)Set(visual,"CRAC_Fan_PWM",90.0);
                    if(RoomVerification)Set(visual,"View_FloorCutaway",true);
                    if(updates>=2)
                    {
                        if(RoomVerification)
                        {
                            var previous=lastGoodUtc;lastGoodUtc=DateTime.UtcNow.AddSeconds(-61);RefreshInterface(visual);
                            if(!Get<bool>(visual,"PLC_Stale",false)||Get<bool>(visual,"PLC_DataValid",true))throw new IOException("Watchdog failed");
                            Trace("PLC_WATCHDOG_STALE_PASS");lastGoodUtc=previous;Set(visual,"PLC_DataValid",true);RefreshInterface(visual);
                        }
                        Trace("VERIFIED_TWO_NATIVE_UPDATES");visual.Document.App.StopRunning();yield break;
                    }
                }
            }
            catch (Exception ex)
            {
                Set(visual, "ConnectionStatus", "PLANT OFFLINE: " + ex.Message);
                Set(visual, "Sim_DataValid", false);
                Set(visual,"PLC_DataValid",false);Set(visual,"PLC_FaultCode",20);Set(visual,"PLC_Busy",false);
                if(plcMode)Set(visual,"PLC_DoneSeq",plcRequest);
                UpdateDashboard(visual);
                Trace("FAULT "+ex.Message);
            }
        }
    }

    private static void LegacyScene(Document d, Visual controller)
    {
        controller.Name = "Olympus_Controller";
        if (controller is BoxVisual cb)
        {
            cb.Width = 0.18;
            cb.Depth = 0.18;
            cb.Height = 0.18;
            cb.LocationX = -1.10;
            cb.LocationY = 1.95;
            cb.LocationZ = 0.20;
            cb.Color = Color.FromArgb(35, 99, 170);
        }
        if (d.FindVisualByName("Rack_LeftPost") != null) return;

        // CFD coordinates: x=0..6, y=-.9..+.9, z=0..+.6; Emulate uses Y up.
        // Cutaway walls leave the measured floor heat/flow map visible.
        Box(d, "Plenum_Base", 6, 1.8, 0.03, 3, 0, -0.015, Color.FromArgb(35, 82, 120));
        Box(d, "Plenum_RearWall", 6, 0.03, .6, 3, .915, .30, Color.FromArgb(35, 82, 120));
        Box(d, "CRAC_Unit", .90, 1.2, 1.65, -.55, 0, 1.425, Color.FromArgb(32, 120, 150));
        Box(d, "CRAC_SupplyDuct", .20, 1.2, .40, -.10, 0, .30, Color.FromArgb(40, 145, 190));

        for (int i = 0; i < 3; i++)
            Box(d, $"PerforatedTile_{i + 1}", 0.60, 0.52, 0.025, 5.55, -.60 + i*.60, .615,
                Color.FromArgb(65, 170, 220));

        // Standard 42U, 600 mm wide rack. Servers occupy U1-U20; U21-U42 are blanked.
        Box(d, "Rack_LeftPost", 0.045, 1.10, 1.925, -0.2775, 0.25, 1.0125, Color.FromArgb(42, 47, 54));
        Box(d, "Rack_RightPost", 0.045, 1.10, 1.925, 0.2775, 0.25, 1.0125, Color.FromArgb(42, 47, 54));
        Box(d, "Rack_Top", 0.60, 1.10, 0.045, 0, 0.25, 1.9775, Color.FromArgb(42, 47, 54));
        Box(d, "Rack_Base", 0.60, 1.10, 0.050, 0, 0.25, 0.050, Color.FromArgb(42, 47, 54));
        // Door frames leave the server intakes and exhausts visible.
        foreach (var depth in new[] { -0.2875, 0.7875 })
            foreach (var side in new[] { -1, 1 })
                Box(d, $"DoorFrame_{depth}_{side}", 0.018, 0.025, 1.82,
                    side * 0.246, depth, 0.985, Color.FromArgb(65, 74, 84));

        const double u = 0.04445;
        for (int i = 0; i < 20; i++)
        {
            var z = 0.075 + (i + 0.5) * u;
            Box(d, $"Server_U{i + 1:00}", 0.48, 0.86, 0.040, 0, 0.22, z,
                Color.FromArgb(40, 120, 210));
        }
        Box(d, "BlankingPanels_U21_U42", 0.49, 0.025, 22 * u, 0, -0.255,
            0.075 + (20 + 11) * u, Color.FromArgb(28, 32, 38));

        Text(d, "Dashboard_Status", "PROJECT OLYMPUS | WAITING FOR MATLAB", -1.05, -0.20, 2.15);
        Text(d, "Dashboard_Temperatures", "Rack inlet/outlet: -- / -- C\nCPU1/CPU2: -- / -- C", -1.05, -0.20, 2.02);
        Text(d, "Dashboard_Airflow", "CRAC/Rack flow: -- / -- m3/s\nRecirculation: -- %", -1.05, -0.20, 1.86);
        Text(d, "Dashboard_Sequence", "Sequence: -- | Valid: false | Alarm: false", -1.05, -0.20, 1.70);
        Text(d, "Airflow_Label", "CRAC -> raised-floor plenum -> perforated tiles -> rack front -> rack rear", -1.55, -0.55, -0.48);
        // Move the rack clear of the floor and orient its front toward the tiles.
        foreach (var name in new[] { "Rack_LeftPost", "Rack_RightPost", "Rack_Top", "Rack_Base", "BlankingPanels_U21_U42" })
            PlaceRack(d.FindVisualByName(name));
        foreach (var depth in new[] { -0.2875, 0.7875 })
            foreach (var side in new[] { -1, 1 }) PlaceRack(d.FindVisualByName($"DoorFrame_{depth}_{side}"));
        for (int i=1;i<=20;i++) PlaceRack(d.FindVisualByName($"Server_U{i:00}"));
        for (int i=0;i<12;i++)
        {
            double x=.5+i%6, y=i/6==0?-.45:.45;
            Box(d,$"FloorHeat_{i:00}",.92,.82,.015,x,y,.30,Color.Gray);
            Box(d,$"FloorFlow_{i:00}",.01,.025,.025,x,y,.36,Color.Gray);
            Box(d,$"FloorTip_{i:00}",.06,.06,.06,x,y,.36,Color.Gray);
            Text(d,$"FloorValue_{i:00}","NO CFD DATA",x-.35,y,.42);
        }
        Text(d,"Map_Legend","Floor: CFD air 18 blue / 35 red C | arrows: horizontal velocity, 0.20 m per m/s\nServers: MATLAB CPU estimate 22 blue / 90 red C | gray = invalid",1,-1.15,.85);
    }

    private static void PlaceRack(Visual? v)
    {
        if(v==null)return;
        double x=v.LocationX, z=v.LocationZ;
        v.LocationX=6.7+z-.25; v.LocationZ=-x; v.LocationY+=.60;
        v.RotationYDegrees+=90;
    }

    private static BoxVisual Box(Document d, string name, double width, double depth, double height,
        double x, double y, double z, Color color)
    {
        var b = d.CreateVisual<BoxVisual>();
        b.Name = name;
        b.Width = width;
        b.Depth = depth;
        b.Height = height;
        b.LocationX = x;
        // The helper takes conventional plan x/y and elevation z; Emulate uses Y up.
        b.LocationY = z;
        b.LocationZ = y;
        b.Color = color;
        return b;
    }

    private static TextVisual Text(Document d, string name, string value, double x, double y, double z)
    {
        var t = d.CreateVisual<TextVisual>();
        t.Name = name;
        t.Text = value;
        t.LineHeight = 0.055;
        t.LocationX = x;
        t.LocationY = z;
        t.LocationZ = y;
        t.Color = Color.White;
        return t;
    }

    private static string Exchange(string request)
    {
        using var client = new TcpClient();
        if (!client.ConnectAsync("127.0.0.1", 55001).Wait(1500))
            throw new TimeoutException("Connection timed out");
        client.ReceiveTimeout = 190000;
        client.SendTimeout = 2500;
        using var stream = client.GetStream();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(stream, Encoding.UTF8, false, leaveOpen: true);
        writer.WriteLine(request);
        var response = reader.ReadLine() ?? throw new IOException("MATLAB returned no data");
        if (response.Length > 65536) throw new IOException("Oversized response");
        return response;
    }

    private static void ApplyResponse(Visual visual, string json, int expectedSequence)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.TryGetProperty("error", out var error)) throw new IOException(error.ToString());
        if (!r.TryGetProperty("DataValid",out var valid) || !valid.GetBoolean())
            throw new IOException(r.TryGetProperty("FaultMessage",out var fault)?fault.GetString():"Plant data invalid");
        if (ReadInteger(r,"OutputSequence") != expectedSequence)
            throw new IOException("Response sequence does not match request");
        if(r.GetProperty("Service").GetString()!="ProjectOlympus.MATLAB" || r.GetProperty("Mode").GetString()!="cfd" || !r.GetProperty("UbuntuReturnAcknowledged").GetBoolean())
            throw new IOException("Unverified CFD/MATLAB return path");
        ValidateMeasurements(r);
        CopyDouble(r, visual, "Rack_inlet_C", "Rack_InletTemp_C");
        CopyDouble(r, visual, "Rack_outlet_C", "Rack_OutletTemp_C");
        CopyDouble(r, visual, "CPU1_die_est_C", "CPU1_Temp_C");
        CopyDouble(r, visual, "CPU2_die_est_C", "CPU2_Temp_C");
        CopyDouble(r, visual, "CPU1_heatsink_C", "CPU1_Heatsink_C");
        CopyDouble(r, visual, "CPU2_heatsink_C", "CPU2_Heatsink_C");
        CopyDouble(r, visual, "CRAC_flow_m3_s", "CRAC_Flow_m3s");
        CopyDouble(r, visual, "Rack_demand_flow_m3_s", "Rack_DemandFlow_m3s");
        CopyDouble(r, visual, "Recirculation_fraction", "Recirculation_Fraction");
        Set(visual, "Sim_OutputSeq", ReadInteger(r,"OutputSequence"));
        Set(visual, "Sim_Heartbeat", ReadInteger(r,"Heartbeat"));
        Set(visual, "Sim_DataValid", r.GetProperty("DataValid").GetBoolean());
        Set(visual, "Sim_ThermalAlarm", r.GetProperty("ThermalAlarm").GetBoolean());
        Set(visual, "ConnectionStatus", "MATLAB ONLINE");
        ApplyFloorMap(visual,r);
        ApplyRacks(visual,r);
        Set(visual,"MATLAB_Time_s",r.GetProperty("time_s").GetDouble());
        Set(visual,"Sim_LastUpdateUTC",DateTime.UtcNow.ToString("O"));
        InspectRoom(visual,"MATLAB CFD", "CFD data valid", true, r.GetProperty("time_s").GetDouble(),
            Get<double>(visual,"Rack_InletTemp_C",0),0,Get<double>(visual,"CRAC_SupplyTemp_C",0),
            Get<double>(visual,"Rack_OutletTemp_C",0),Get<double>(visual,"CRAC_Flow_m3s",0),false);
        InspectHvac(visual,1,"MATLAB CFD",true,Get<double>(visual,"CRAC_Flow_m3s",0)>.05,false,
            Get<double>(visual,"CRAC_Fan_PWM",0),Get<double>(visual,"CRAC_Flow_m3s",0),
            Get<double>(visual,"Rack_OutletTemp_C",0),Get<double>(visual,"CRAC_SupplyTemp_C",0),0,0);
        UpdateDashboard(visual);
    }

    public static void ApplyFloorMap(Visual v, JsonElement r)
    {
        if(!r.TryGetProperty("FloorZones",out var zones) || zones.GetArrayLength()!=12)
            throw new IOException("Missing 12 measured CFD floor zones");
        Add(v,"CFD_Time_s",typeof(double),0.0,"MATLAB Outputs");
        Set(v,"CFD_Time_s",r.GetProperty("FloorMapCFDTime_s").GetDouble());
        int i=0;
        foreach(var zone in zones.EnumerateArray())
        {
            double x=zone.GetProperty("x_m").GetDouble(),y=zone.GetProperty("y_m").GetDouble();
            double ux=zone.GetProperty("Ux_m_s").GetDouble(),uy=zone.GetProperty("Uy_m_s").GetDouble();
            double temp=zone.GetProperty("Temperature_C").GetDouble(),speed=zone.GetProperty("Speed_m_s").GetDouble();
            if(!double.IsFinite(temp)||!double.IsFinite(speed)||!double.IsFinite(ux)||!double.IsFinite(uy))throw new IOException("Invalid CFD map");
            Inspect(v,$"Floor{i:00}","MATLAB CFD","CFD data valid",true,("Temperature_C",temp),
                ("Speed_m_s",speed),("Ux_m_s",ux),("Uy_m_s",uy),("Uz_m_s",zone.GetProperty("Uz_m_s").GetDouble()));
            foreach(var key in new[]{"Temperature_C","Speed_m_s","Ux_m_s","Uy_m_s","Uz_m_s"})
            {
                string name=$"Floor_{i+1:00}_{key}";
                Add(v,name,typeof(double),0.0,"CFD Floor Outputs"); Set(v,name,zone.GetProperty(key).GetDouble());
            }
            var heat=v.Document.FindVisualByName($"FloorHeat_{i:00}") as BoxVisual;
            if(heat!=null) {double f=Math.Clamp((temp-18)/17,0,1);heat.Color=Color.FromArgb((int)(30+210*f),(int)(145-90*f),(int)(245-210*f));}
            double horizontal=Math.Sqrt(ux*ux+uy*uy),length=Math.Min(.75,.20*horizontal);
            var arrow=v.Document.FindVisualByName($"FloorFlow_{i:00}") as BoxVisual;
            if(arrow!=null){arrow.Width=Math.Max(.005,length);arrow.LocationX=x+(horizontal>0?ux/horizontal*length/2:0);arrow.LocationZ=y+(horizontal>0?uy/horizontal*length/2:0);arrow.RotationYDegrees=-Math.Atan2(uy,ux)*180/Math.PI;arrow.Color=Color.Cyan;}
            var tip=v.Document.FindVisualByName($"FloorTip_{i:00}") as BoxVisual;
            if(tip!=null){tip.LocationX=x+(horizontal>0?ux/horizontal*length:0);tip.LocationZ=y+(horizontal>0?uy/horizontal*length:0);tip.Color=Color.White;}
            double angle=Math.Atan2(uy,ux),head=Math.Min(.08,length*.35);
            foreach(int side in new[]{-1,1})
                if(v.Document.FindVisualByName($"FloorWing_{i:00}_{side}") is BoxVisual wing)
                {
                    double a=angle+side*Math.PI/6;
                    wing.Width=Math.Max(.002,head);
                    wing.LocationX=x+Math.Cos(angle)*length-Math.Cos(a)*head/2;
                    wing.LocationZ=y+Math.Sin(angle)*length-Math.Sin(a)*head/2;
                    wing.RotationYDegrees=-a*180/Math.PI;wing.Color=Color.Cyan;
                }
            SetText(v.Document,$"FloorValue_{i:00}",$"{temp:F1} C | {speed:F2} m/s");
            i++;
        }
    }

    private static void UpdateDashboard(Visual visual)
    {
        var d = visual.Document;
        if(ExternalSelected(visual))
        {
            ClearOperationalDisplay(visual);
            SetText(d,"Dashboard_Status","EXTERNAL CONTROL READY | PRESS PLAY");
            SetText(d,"Dashboard_PLC","WAITING FOR LIVE COMMAND BINDING");
            SetText(d,"Map_Legend","DYNAMIC ROOM / NO LIVE CFD\nETHERNET BINDING REQUIRED");
            return;
        }
        if(Get<bool>(visual,"Operational_Replay",true)&&!VerificationMode&&!RoomVerification)
        {
            ClearOperationalDisplay(visual);
            return;
        }
        var online = Get<bool>(visual, "Sim_DataValid", false);
        var alarm = Get<bool>(visual, "Sim_ThermalAlarm", false);
        SetText(d, "Dashboard_Status", !online ? "LIVE CFD  |  WAITING FOR VALID DATA" : alarm ? "MATLAB ONLINE  |  COOLING ALARM" : "MATLAB ONLINE  |  4 RACKS");
        SetText(d, "Dashboard_Temperatures", online?$"MEAN IN    {Get<double>(visual,"Rack_InletTemp_C",0):F1} C\nMEAN OUT   {Get<double>(visual,"Rack_OutletTemp_C",0):F1} C\nMAX CPU 1  {Get<double>(visual,"CPU1_Temp_C",0):F1} C\nMAX CPU 2  {Get<double>(visual,"CPU2_Temp_C",0):F1} C":"MEAN IN / OUT  -- C\nMAX CPU 1 / 2  -- C\nWAITING FOR VALID DATA");
        SetText(d, "Dashboard_Airflow", online?$"SUPPLY       {Get<double>(visual,"CRAC_Flow_m3s",0):F3} m3/s\nTOTAL DEMAND {Get<double>(visual,"Rack_DemandFlow_m3s",0):F3} m3/s\nRECIRCULATION {100*Get<double>(visual,"Recirculation_Fraction",0):F1} %":"SUPPLY / DEMAND  -- m3/s\nRECIRCULATION    -- %");

        var temp = Math.Max(Get<double>(visual, "CPU1_Temp_C", 22), Get<double>(visual, "CPU2_Temp_C", 22));
        var color = TemperatureColor(temp);
        if(!online)color=Color.Gray;
        if(!online)for(int rack=1;rack<=4;rack++)
        {
            for(int i=1;i<=20;i++)foreach(string name in new[]{ServerName(rack,i),$"R{rack}_CPU1_U{i:00}",$"R{rack}_CPU2_U{i:00}"})
                if(d.FindVisualByName(name) is BoxVisual server)server.Color=Color.FromArgb(70,78,88);
            if(d.FindVisualByName($"R{rack}_StatusLight") is BoxVisual lamp)lamp.Color=Color.Gray;
            SetText(d,$"R{rack}_Readout","CPU -- / -- C\nAIR -- m3/s");
        }
        SetText(d, "Dashboard_Sequence", $"CFD {Get<double>(visual,"CFD_Time_s",0):F1} s | MATLAB {Get<double>(visual,"MATLAB_Time_s",0):F1} s | VALID {online}");
        if (d.FindVisualByName("Rack_Thermal_State") is BoxVisual panel) panel.Color = color;
        if(!online)for(int i=0;i<12;i++)foreach(var prefix in new[]{"FloorHeat_","FloorFlow_","FloorTip_"})
            if(d.FindVisualByName($"{prefix}{i:00}") is BoxVisual box)box.Color=Color.Gray;
        if(!online)for(int i=0;i<12;i++)
        {
            SetText(d,$"FloorValue_{i:00}","-- C | -- m/s");
            foreach(int side in new[]{-1,1})if(d.FindVisualByName($"FloorWing_{i:00}_{side}") is BoxVisual wing)wing.Color=Color.Gray;
        }
    }

    private static Color TemperatureColor(double c)
    {
        var t = Math.Clamp((c - 22) / 68, 0, 1);
        return Color.FromArgb((int)(38 + 192*t), (int)(148 - 103*t), (int)(255 - 210*t));
    }

    private static void SetText(Document d, string name, string text)
    {
        if (d.FindVisualByName(name) is TextVisual label) label.Text = text;
    }

    private static void CopyDouble(JsonElement r, Visual v, string source, string target)
    {
        var value = r.GetProperty(source).GetDouble();
        if (!double.IsFinite(value)) throw new IOException("Nonfinite plant measurement: " + source);
        Set(v, target, value);
    }
    private static int ReadInteger(JsonElement r,string key)
    {
        // MATLAB legitimately serializes large whole numbers as 1.789E+9.
        // JsonElement.GetInt32 rejects that JSON spelling; validate its numeric value.
        double value=r.GetProperty(key).GetDouble();
        if(!double.IsFinite(value)||value!=Math.Truncate(value)||value<int.MinValue||value>int.MaxValue)
            throw new IOException("Invalid integer field: "+key);
        return (int)value;
    }
    private static void Add(Visual v, string name, Type type, object value, string category)
    {
        if(type==typeof(double)){type=typeof(float);value=Convert.ToSingle(value);}
        InterfaceTypes[name]=type;
        if (!v.CustomPropertyDefined(name)) v.AddCustomProperty(name, type, value, category);
    }
    private static T Get<T>(Visual v, string name, T fallback)
    {
        try { return (T)Convert.ChangeType(v.GetCustomProperty(name).Value, typeof(T)); }
        catch { return fallback; }
    }
    private static void Set(Visual v, string name, object value)
    {
        var property=v.GetCustomProperty(name);
        property.Value=Convert.ChangeType(value,property.Value.GetType(),System.Globalization.CultureInfo.InvariantCulture);
    }
}


