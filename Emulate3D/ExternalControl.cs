using System.Collections;
using System.Diagnostics;
using System.Drawing;
using Demo3D.Common;
using Demo3D.Native;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private static bool ExternalSelected(Visual v) => Get<bool>(v,"External_Control",true)&&
        !VerificationMode&&!RoomVerification&&Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_REPLAY")!="1";
    private static void InitializeExternal(Visual v)
    {
        Add(v,"External_Control",typeof(bool),true,"00 External control (select before Play)");
        Add(v,"Local_Test_Control",typeof(bool),false,"01 Local test (select before Play)");
        Add(v,"Local_SupplySP_C",typeof(double),22.0,"01 Local test (select before Play)");
        for(int j=1;j<=2;j++)
        {
            Add(v,$"Local_HVAC{j}_Run",typeof(bool),j==1,"01 Local test (select before Play)");
            Add(v,$"Local_HVAC{j}_PWM",typeof(double),70.0,"01 Local test (select before Play)");
        }
        foreach(var n in new[]{"Test_GeneratorFault","Test_ATSFault","Test_UPSBatteryFault"})
            Add(v,n,typeof(bool),false,"Local scenario inputs");
        foreach(var n in new[]{"Power_IT_Source","Power_Generator_State","Power_ATS_Position"})
            Add(v,n,typeof(string),"--","Power status");
        foreach(var n in new[]{"Power_UtilityAvailable","Power_HVAC_Ready"})
            Add(v,n,typeof(bool),false,"Power status");
        Add(v,"Power_UPS_SOC_pct",typeof(double),0.0,"Power status");
        Add(v,"Power_IT_Served_kW",typeof(double),0.0,"Power status");
        foreach(var n in new[]{"Temp_PV","Humidity_PV","External_Time_s","External_Return_C","External_Supply_C"})
            Add(v,n,typeof(double),0.0,"External measurements");
        foreach(var n in new[]{"Fala_SensorTemp","Fala_SensorHum","External_DataValid","External_Running","External_CommandValid"})
            Add(v,n,typeof(bool),false,"External measurements");
        Add(v,"External_LinkTimeout",typeof(bool),true,"External measurements");
        foreach(var n in new[]{"External_Heartbeat","External_AckSeq","External_FaultCode"})
            Add(v,n,typeof(int),0,"External measurements");
        Add(v,"External_CommandSeq",typeof(int),0,"External commands");
        Add(v,"External_SupplySP_C",typeof(double),22.0,"External commands");
        for(int j=1;j<=2;j++)
        {
            Add(v,$"External_HVAC{j}_Run",typeof(bool),false,"External commands");
            Add(v,$"External_HVAC{j}_PWM",typeof(double),0.0,"External commands");
            Add(v,$"External_HVAC{j}_Running",typeof(bool),false,"External measurements");
            Add(v,$"External_HVAC{j}_Speed_pct",typeof(double),0.0,"External measurements");
            Add(v,$"External_HVAC{j}_Flow_m3s",typeof(double),0.0,"External measurements");
            Add(v,$"External_HVAC{j}_Fault",typeof(bool),false,"External measurements");
            Add(v,$"Test_HVAC{j}_Fault",typeof(bool),false,"Local scenario inputs");
        }
        for(int r=1;r<=4;r++)Add(v,$"Test_Rack{r}_Load_kW",typeof(double),ExternalPlant.RackRatedKw,"Local scenario inputs");
        foreach(var n in new[]{"Test_TempSensorFault","Test_HumiditySensorFault","Test_MainsFailure","Test_Smoke"})
            Add(v,n,typeof(bool),false,"Local scenario inputs");
        foreach(var n in new[]{"External_MainsAvailable","External_Smoke"})Add(v,n,typeof(bool),false,"External measurements");
    }
    private static void InvalidateExternal(Visual v)
    {
        foreach(var n in new[]{"External_DataValid","External_Running","External_CommandValid"})Set(v,n,false);
        Set(v,"External_LinkTimeout",true);
        Set(v,"Fala_SensorTemp",true);Set(v,"Fala_SensorHum",true);
    }
    private static void ExportExternalInterface(Visual v,string path)
    {
        var rows=new List<string>{"EmulateProperty,Direction,PLCType,PLC_Tag,Status"};
        foreach(var (name,type) in InterfaceTypes.OrderBy(x=>x.Key))
        {
            bool confirmed=name is "Temp_PV" or "Humidity_PV" or "Fala_SensorTemp" or "Fala_SensorHum";
            bool rack=Enumerable.Range(1,4).Any(r=>new[]{$"R{r}_Inlet_C",$"R{r}_Outlet_C",$"R{r}_Supply_m3s",$"R{r}_Power_W"}.Contains(name));
            if(!(confirmed||rack||name.StartsWith("External_"))||name=="External_Control")continue;
            bool cmd=name is "External_CommandSeq" or "External_SupplySP_C"||name.EndsWith("_Run")||name.EndsWith("_PWM");
            if(v.GetCustomProperty(name).Value.GetType()!=type)throw new IOException("Wrong native type: "+name);
            rows.Add($"{name},{(cmd?"PLC_TO_EMULATE":"EMULATE_TO_PLC")},{(type==typeof(bool)?"BOOL":type==typeof(int)?"DINT":"REAL")},{(confirmed?name:"")},{(confirmed?"CATALOG_NAME_NOT_NETWORK_VERIFIED":"PLC_TAG_TO_BE_CONFIRMED")}");
        }
        File.WriteAllLines(path,rows);
        Trace("EXTERNAL_MAP_EXPORTED "+(rows.Count-1));
    }
    private IEnumerable RunExternal(Visual v,bool local=false)
    {
        var panel = v.Document.FindVisualByName(TestPanelName)!;
        var continuousPanel = v.Document.FindVisualByName(ContinuousPanelName) ?? EnsureContinuousPanel(v);
        scenarios = new ContinuousScenario();
        scenarioTime = 0;
        var panelRacks = new bool[4];
        echoLink?.Dispose();echoLink=local?null:EchoLink.Start(v);
        siteWeather?.Dispose();
        siteWeather=new SiteWeather(Environment.GetEnvironmentVariable("OLYMPUS_ROOT"));
        weatherSource="SYNTHETIC";
        weatherTime=null;
        var plant=new ExternalPlant();var lease=new ExternalCommandLease();
        var airflow = new LiveAirTracers(v.Document);
        bool live = false;
        var power=new BackupPower();
        var meter=new FacilityEnergyMeter();
        var rackDoors=Enumerable.Range(1,4).Select(rack=>RackRearDoor.Find(v.Document,rack)).ToArray();
        var doorStates=new bool?[rackDoors.Length];
        bool alarm=false, acknowledged=false, previousAlarmInput=false;
        var servers=Enumerable.Range(1,4).Select(rack=>Enumerable.Range(1,ExternalPlant.ServersPerRack)
            .Select(unit=>v.Document.FindVisualByName(ServerName(rack,unit))!).ToArray()).ToArray();
        var timer=Stopwatch.StartNew();double previous=0,renderAt=-1;
        // Saved/stale commands are never executed at a new Play.
        int seen=Get<int>(v,"External_CommandSeq",0);
        double[] pwm={0,0};bool[] run={false,false};double sp=22;
        Set(v,"External_AckSeq",0);Set(v,"External_FaultCode",0);
        var loads=new double[4];
        PublishExternal(v,panel,plant,power,loads,false,true,local);
        while(true)
        {
            double now=timer.Elapsed.TotalSeconds,elapsed=now-previous;
            airflow.Advance(now,plant,live&&Get<bool>(v,"Show_Heat_And_Flow",true));
            if(elapsed<.1){yield return Wait.ForSeconds(.02);continue;}
            previous=now;
            if(elapsed>2){lease.Invalidate();seen=Get<int>(v,"External_CommandSeq",0);}
            int seq=Get<int>(v,"External_CommandSeq",0);
            bool enabled=Get<bool>(v,"Sim_RunCmd",true);
            bool powerValid=false;
            if(!enabled){lease.Invalidate();seen=seq;}
            if(!local&&enabled&&seq!=seen)
            {
                double[] requested={Get<double>(v,"External_HVAC1_PWM",double.NaN),Get<double>(v,"External_HVAC2_PWM",double.NaN)};
                bool[] requestedRun={Get<bool>(v,"External_HVAC1_Run",false),Get<bool>(v,"External_HVAC2_Run",false)};
                double requestedSp=Get<double>(v,"External_SupplySP_C",double.NaN);
                if(seq==Get<int>(v,"External_CommandSeq",0))
                {
                    seen=seq;
                    try
                    {
                        if(lease.Commit(seq,now,requested,requestedSp))
                        {pwm=requested;run=requestedRun;sp=requestedSp;Set(v,"External_AckSeq",seq);Set(v,"External_FaultCode",0);}
                    }
                    catch(ArgumentException){Set(v,"External_FaultCode",10);}
                }
            }
            live=enabled&&(local||lease.Live(now));
            if (now-renderAt>=.5)
                AdvanceContinuousTests(continuousPanel,plant,live,local);
            if(enabled)
            {
                try
                {
                    double dt=Math.Min(elapsed,.25);
                    if(now-renderAt>=.5)ReadOfflineInputs(v,panel,plant,servers,panelRacks);
                    if(live)ApplyPanelEvents(panel,plant,power);
                    int failedServer = scenarios!.FailedServer;
                    for (int rack = 0; rack < plant.Servers.Length; rack++)
                    for (int unit = 0; unit < ExternalPlant.ServersPerRack; unit++)
                        plant.Servers[rack][unit].Available =
                            rack * ExternalPlant.ServersPerRack + unit != failedServer
                            && (echoLink?.AllowsServer(rack, unit) ?? true);
                    var rackSettings=Enumerable.Range(1,4).Select(r=>panelRacks[r-1] ? ExternalPlant.RackRatedKw :
                        Get<double>(v,$"Test_Rack{r}_Load_kW",double.NaN)).ToArray();
                    if(rackSettings.Any(x=>!double.IsFinite(x)||x<0||x>ExternalPlant.RackRatedKw))
                        throw new ArgumentException("Each rack demand must be 0–20 kW.");
                    double extraKwPerRack = (scenarios?.Load ?? 0) / 4;
                    double[] requestedLoads=rackSettings.Select((setting,rack)=>plant.RequestedRackPower(rack,setting,extraKwPerRack)).ToArray();
                    power.Step(dt,requestedLoads.Sum(),ScenarioFlag(v,panel,"Test_MainsFailure"),
                        ScenarioFlag(v,panel,"Test_GeneratorFault"),ScenarioFlag(v,panel,"Test_ATSFault"),ScenarioFlag(v,panel,"Test_UPSBatteryFault"),
                        ScenarioFlag(v,panel,"Test_MechanicalUPSFault"),echoLink?.GeneratorStart,echoLink?.GeneratorStop??false,
                        ScenarioFlag(v,panel,"Test_UPSTIBypass"),ScenarioFlag(v,panel,"Test_UPSMechanicalBypass"));
                    powerValid=true;
                    loads=requestedLoads.Select(x=>x*power.ServedFraction).ToArray();
                    if(local)
                    {
                        pwm=new[]{Get<double>(v,"Local_HVAC1_PWM",70),Get<double>(v,"Local_HVAC2_PWM",70)};
                        run=new[]{Get<bool>(v,"Local_HVAC1_Run",true),Get<bool>(v,"Local_HVAC2_Run",false)};
                        sp=Get<double>(v,"Local_SupplySP_C",22);
                        if(PanelOption(panel,"Usar_mando_HVAC_local"))
                        {
                            pwm=new[]{PanelNumber(panel,"Velocidad_HVAC_1_pct",0,100,pwm[0]),PanelNumber(panel,"Velocidad_HVAC_2_pct",0,100,pwm[1])};
                            run=new[]{Get<bool>(panel,"Encender_HVAC_1",true),Get<bool>(panel,"Encender_HVAC_2",false)};
                            sp=PanelNumber(panel,"Consigna_impulsion_C",15,30,sp);
                        }
                        else if(!LegacyDisplayTest&&Get<bool>(v,"Offline_Auto_Cooling",true))
                        {
                            double roomTarget=Get<double>(v,"Offline_Room_Setpoint_C",22);
                            bool mainAvailable=!HvacFault(v,panel,1);
                            double error=plant.Temperature-roomTarget;
                            double demand=Math.Clamp(62+10*error,30,100);
                            pwm=new[]{demand,demand};
                            run=new[]{mainAvailable,!mainAvailable||error>3};
                            sp=Math.Clamp(roomTarget-4,15,30);
                        }
                    }
                    if(live)
                    {
                        plant.Step(dt,loads,pwm,run,new[]{HvacFault(v,panel,1),HvacFault(v,panel,2)},
                            sp,power.CoolingReady,rackSettings,extraKwPerRack);
                        scenarioTime = plant.Time;
                        meter.Step(dt,plant,power);
                    }
                    if(local)Set(v,"External_FaultCode",0);
                }
                catch(ArgumentException){lease.Invalidate();live=false;Set(v,"External_FaultCode",11);}
            }
            Set(v,"External_CommandValid",!local&&live);Set(v,"External_LinkTimeout",!local&&!lease.Live(now));
            PublishExternal(v,panel,plant,power,loads,live,now-renderAt>=.5,local);
            if(now-renderAt>=.5)PublishRackProbes(v,plant,live&&!ScenarioFlag(v,panel,"Test_TempSensorFault"));
            echoLink?.Exchange(panel,plant,power,now,loads,enabled);
            if(echoLink!=null)
            {
                Set(v,"ConnectionStatus",echoLink.Status+(live?"":" | PLANT HELD"));
                if(now-renderAt>=.5)
                {
                    Inspect(v,"Room","Emulate3D plant with Logix Echo I/O",Get<string>(v,"ConnectionStatus","Waiting"),Get<bool>(v,"Data_Valid",false),
                        ("Echo_VFD_Command_Hz",Get<double>(v,"Echo_VFD_Cmd_Hz",0)),
                        ("Echo_Command_Valid",live));
                    SetText(v.Document,"Dashboard_PLC",echoLink.Status);
                }
            }
            if(now-renderAt>=.5)
            {
                bool alarmInput=ScenarioFlag(v,panel,"Test_Smoke")||ScenarioFlag(v,panel,"Test_AccessForced");
                if(alarmInput&&!previousAlarmInput){alarm=true;acknowledged=false;}
                if(alarm&&ScenarioFlag(v,panel,"Alarm_Acknowledge"))acknowledged=true;
                if(!alarmInput&&ScenarioFlag(v,panel,"Alarm_Reset")){alarm=false;acknowledged=false;}
                previousAlarmInput=alarmInput;
                PublishOfflineComponents(v,panel,plant,power,meter,servers,local?"Emulate3D offline plant":"Emulate3D plant with Logix Echo I/O",live,local,alarm,acknowledged);
                PublishTestPanel(panel,v,plant,power,meter,loads,live,local);
                if(live&&plant.Time>1.5)VerifyLiveInspection(v,airflow);
                for(int rack=0;rack<rackDoors.Length;rack++)doorStates[rack]=rackDoors[rack]?.Update();
                PublishOptixTelemetry(v,plant,power,meter,local,live,live&&Get<bool>(v,"External_DataValid",false),
                    enabled,powerValid,doorStates);
                renderAt=now;
            }
            yield return Wait.ForSeconds(.02);
        }
    }
    private IEnumerable VerifyExternal(Visual v)
    {
        void Require(bool condition,string name){if(!condition)throw new IOException("External verification: "+name);Trace("EXTERNAL_PASS "+name);}
        Set(v,"Sim_RunCmd",true);Set(v,"External_CommandSeq",0);
        var loop=RunExternal(v).GetEnumerator();var clock=Stopwatch.StartNew();int phase=0;
        while(clock.Elapsed.TotalSeconds<12)
        {
            if(!loop.MoveNext())throw new IOException("External loop ended");
            double t=clock.Elapsed.TotalSeconds;
            if(phase==0)
            {
                Require(Get<bool>(v,"External_DataValid",false)&&!Get<bool>(v,"External_Running",true),"initial live measurement before command");
                Set(v,"External_HVAC1_Run",true);Set(v,"External_HVAC1_PWM",80.0);Set(v,"External_CommandSeq",1);phase++;
            }
            else if(phase==1&&t>1)
            {
                Require(Get<int>(v,"External_AckSeq",0)==1&&Get<double>(v,"External_HVAC1_Flow_m3s",0)>0,"native commands change airflow");
                Set(v,"External_HVAC1_PWM",110.0);Set(v,"External_CommandSeq",2);phase++;
            }
            else if(phase==2&&t>1.5)
            {
                Require(Get<int>(v,"External_FaultCode",0)==10&&!Get<bool>(v,"External_Running",true),"invalid command held");
                Set(v,"External_HVAC1_PWM",60.0);Set(v,"External_CommandSeq",3);phase++;
            }
            else if(phase==3&&t>2)
            {
                Require(Get<int>(v,"External_AckSeq",0)==3&&Get<bool>(v,"External_Running",false),"native recovery");phase++;
            }
            else if(phase==4&&t>4)
            {
                Require(Get<bool>(v,"External_LinkTimeout",false)&&!Get<bool>(v,"External_Running",true),"watchdog holds plant");
                Set(v,"Test_TempSensorFault",true);phase++;
            }
            else if(phase==5&&t>4.5)
            {
                Require(Get<bool>(v,"Fala_SensorTemp",false)&&!Get<bool>(v,"External_DataValid",true),"sensor fault quality");
                Set(v,"Test_TempSensorFault",false);Set(v,"External_CommandSeq",4);phase++;
            }
            else if(phase==6&&t>5)
            {
                Require(Get<bool>(v,"External_DataValid",false)&&Get<bool>(v,"External_Running",false),"sensor recovery");
                OnReset(v);
                Require(!Get<bool>(v,"External_DataValid",true)&&!Get<bool>(v,"External_Running",true),"stop invalidates measurements");
                Trace("VERIFIED_NATIVE_EXTERNAL");v.Document.App.StopRunning();yield break;
            }
            yield return loop.Current;
        }
        throw new IOException("External verification timed out");
    }

    private IEnumerable VerifyLocalPower(Visual v)
    {
        void Require(bool condition,string name)
        {
            if(!condition)throw new IOException("Local power verification: "+name);
            Trace("LOCAL_PASS "+name);
        }
        Require(v.Document.FindVisualByName("Finish_ServiceBench_Top")==null,"desk removed");
        Set(v,"Sim_RunCmd",true);
        Set(v,"Local_HVAC1_Run",true);
        Set(v,"Local_HVAC2_Run",false);
        Set(v,"Test_MainsFailure",false);
        Set(v,"Test_GeneratorFault",false);
        Set(v,"Test_ATSFault",false);
        Set(v,"Test_UPSBatteryFault",false);
        for(int r=1;r<=4;r++)Set(v,$"Test_Rack{r}_Load_kW",10.0);
        var loop=RunExternal(v,true).GetEnumerator();
        var timer=Stopwatch.StartNew();
        int phase=0;
        while(timer.Elapsed.TotalSeconds<65)
        {
            if(!loop.MoveNext())throw new IOException("Local test loop ended");
            double plantTime=Get<double>(v,"External_Time_s",0);
            string source=Get<string>(v,"Power_IT_Source","");
            if(phase==0&&plantTime>1)
            {
                Require(echoLink==null&&Get<double>(v,"External_HVAC1_Flow_m3s",0)>0&&source=="UTILITY","manual HVAC on utility");
                Set(v,"Test_MainsFailure",true);
                phase++;
            }
            else if(phase==1&&source=="BATTERY")
            {
                Require(Get<double>(v,"Power_IT_Served_kW",0)==40&&Get<double>(v,"External_HVAC1_Flow_m3s",-1)==0&&
                    v.Document.FindVisualByName("UPS_01_Status_Light") is BoxVisual lamp&&lamp.Color.ToArgb()==Color.Gold.ToArgb(),
                    "UPS carries racks, HVAC off, amber lamp");
                phase++;
            }
            else if(phase==2&&Get<string>(v,"Power_Generator_State","")=="READY")
            {
                Require(source=="BATTERY"&&Get<string>(v,"Power_ATS_Position","")=="OPEN","generator ready before transfer");
                phase++;
            }
            else if(phase==3&&source=="GENERATOR")
            {
                Require(Get<string>(v,"Power_Generator_State","")=="ON LOAD"&&Get<string>(v,"Power_ATS_Position","")=="GENERATOR"&&
                    !Get<bool>(v,"Power_HVAC_Ready",true),"ATS transferred, HVAC restart hold");
                phase++;
            }
            else if(phase==4&&Get<bool>(v,"Power_HVAC_Ready",false))
            {
                Require(Get<double>(v,"External_HVAC1_Flow_m3s",0)>0,"HVAC restarts on generator");
                Set(v,"Test_ATSFault",true);
                Set(v,"Test_UPSBatteryFault",true);
                phase++;
            }
            else if(phase==5&&source=="OFF")
            {
                Require(Get<double>(v,"Power_IT_Served_kW",-1)==0&&Get<string>(v,"Power_ATS_Position","")=="FAULT",
                    "failed transfer and battery produce blackout");
                OnReset(v);
                Require(Get<string>(v,"Power_IT_Source","")=="STOPPED","reset clears power status");
                Trace("VERIFIED_NATIVE_LOCAL");
                v.Document.App.StopRunning();
                yield break;
            }
            yield return loop.Current;
        }
        throw new IOException("Local power verification timed out");
    }
    private void PublishExternal(Visual v,Visual panel,ExternalPlant p,BackupPower power,double[] loads,bool live,bool render,bool local)
    {
        bool tf=ScenarioFlag(v,panel,"Test_TempSensorFault"),hf=ScenarioFlag(v,panel,"Test_HumiditySensorFault");
        Set(v,"External_DataValid",false);
        Set(v,"Temp_PV",p.Temperature);Set(v,"Humidity_PV",p.Humidity);
        if(echoLink==null)Set(v,"Fala_SensorTemp",tf);
        Set(v,"Fala_SensorHum",hf);
        Set(v,"External_Time_s",p.Time);Set(v,"External_Return_C",p.Return);Set(v,"External_Supply_C",p.Supply);
        Set(v,"External_Running",live);Set(v,"External_MainsAvailable",power.UtilityAvailable);
        Set(v,"Power_IT_Served_kW",loads.Sum());
        Set(v,"External_Smoke",ScenarioFlag(v,panel,"Test_Smoke"));
        Set(v,"Sim_DataValid",!tf&&!hf);Set(v,"Rack_InletTemp_C",p.RackAir.Average(rack=>rack.Front.Average()));Set(v,"Rack_OutletTemp_C",p.Return);
        Set(v,"Sim_LastUpdateUTC",DateTime.UtcNow.ToString("O"));
        // Legacy CFD handshake is intentionally invalid in this distinct interface.
        Set(v,"PLC_DataValid",false);Set(v,"PLC_Ready",false);Set(v,"PLC_Stale",true);
        double[] speeds=power.CoolingReady?p.Speed:new double[2];
        double[] flows=power.CoolingReady?p.Flow:new double[2];
        Set(v,"CRAC_Flow_m3s",flows.Sum());
        for(int j=1;j<=2;j++)
        {
            bool fault=HvacFault(v,panel,j);
            Set(v,$"External_HVAC{j}_Speed_pct",speeds[j-1]);Set(v,$"External_HVAC{j}_Flow_m3s",flows[j-1]);
            Set(v,$"External_HVAC{j}_Running",speeds[j-1]>1);Set(v,$"External_HVAC{j}_Fault",fault);
            if(render&&OperatingVisuals(v)&&v.Document.FindVisualByName(j==1?"CRAC_Status_Light":"CRAC_02_Status_Light") is BoxVisual lamp)
                lamp.Color=fault?Warm:speeds[j-1]>1?Cyan:Color.Gray;
        }
        for(int r=1;r<=4;r++)
        {
            double rackFlow=power.CoolingReady?p.OutletFlow[r-1]:0;
            double inlet=p.RackAir[r-1].Front.Average();
            Set(v,$"R{r}_Inlet_C",inlet);Set(v,$"R{r}_Outlet_C",p.Exhaust[r-1]);Set(v,$"R{r}_Supply_m3s",rackFlow);
            Set(v,$"R{r}_Power_W",loads[r-1]*1000);
            if(render&&OperatingVisuals(v))
            {
                SetText(v.Document,$"R{r}_Readout",$"IN {inlet:F2} C\nIT {loads[r-1]:F1} kW");
                if(v.Document.FindVisualByName($"R{r}_StatusLight") is BoxVisual lamp)
                    lamp.Color=power.Source==PowerSource.Off?PowerOff:tf?Color.Gray:inlet>22.3?Warm:Cyan;
                if(v.Document.FindVisualByName($"Outlet_{r:00}_Diffuser") is BoxVisual outlet)outlet.Color=rackFlow>.05?Cyan:Metal;
                for(int u=1;u<=20;u++)foreach(int cpu in new[]{1,2})
                    if(v.Document.FindVisualByName($"R{r}_CPU{cpu}_U{u:00}") is BoxVisual strip)
                        strip.Color=tf||power.Source==PowerSource.Off?PowerInactive:TemperatureColor(p.Exhaust[r-1]);
            }
        }
        Set(v,"External_Heartbeat",(Get<int>(v,"External_Heartbeat",0)+1)%2000000000);
        Set(v,"External_DataValid",!tf&&!hf);
        string status=local?(live?"LOCAL TEST | MANUAL CONTROL":
            Get<int>(v,"External_FaultCode",0)==11?"LOCAL TEST | CHECK LOAD, PWM AND SETPOINT":"LOCAL TEST | PAUSED"):
            live?"EXTERNAL COMMANDS ACTIVE":"EXTERNAL WAITING / PLANT HELD";
        Set(v,"ConnectionStatus",status);
        if(!render)return;
        string source=local?"Emulate3D local test":"Emulate3D plant with Logix Echo I/O";
        bool valid=live&&!tf;
        InspectRoom(v,source,status,valid,p.Time,p.Temperature,p.Humidity,p.Supply,p.Return,flows.Sum(),!hf);
        for(int r=1;r<=4;r++)InspectRack(v,r,source,valid,p.RackAir[r-1].Front.Average(),p.Exhaust[r-1],
            power.CoolingReady?p.OutletFlow[r-1]:0,loads[r-1],p.Supply,
            !valid?"Waiting for plant":loads[r-1]>0?"IT load served":"No IT load served");
        for(int j=1;j<=2;j++)
        {
            double air=flows[j-1], cooling=power.CoolingReady?p.Cooling[j-1]:0;
            double outlet=air>.05?p.Return-cooling*1000/(ExternalPlant.RhoCp*air):0;
            InspectHvac(v,j,source,valid,speeds[j-1]>1,HvacFault(v,panel,j),
                speeds[j-1],air,p.Return,outlet,cooling,j==1&&!local?Get<double>(v,"Echo_VFD_Cmd_Hz",0):0);
        }
        SetText(v.Document,"Dashboard_Status",status);
        SetText(v.Document,"Dashboard_Temperatures",$"TEMP PV  {p.Temperature:F2} C\nHUMIDITY  {p.Humidity:F1} %RH\nRETURN  {p.Return:F1} C");
        SetText(v.Document,"Dashboard_Airflow",$"HVAC 1  {flows[0]:F2} m3/s\nHVAC 2  {flows[1]:F2} m3/s\nSUPPLY  {p.Supply:F1} C");
        SetText(v.Document,"Dashboard_Sequence",$"PLANT {p.Time:F1} s | ACK {Get<int>(v,"External_AckSeq",0)}");
        SetText(v.Document,"Dashboard_PLC",local?"COMMANDS FROM EMULATE3D PROPERTIES":
            live?"EXTERNAL COMMAND LEASE VALID":"NO FRESH COMMAND | PLANT HELD");
        SetText(v.Document,"Map_Legend",$"IT {power.Source.ToString().ToUpperInvariant()} | UPS {power.BatteryPercent:F1}%");
        ShowPowerState(v,power,ScenarioFlag(v,panel,"Test_GeneratorFault"),ScenarioFlag(v,panel,"Test_ATSFault"));
        RefreshRoomDisplay(v,true);
        foreach(var name in new[]{"Room_Access_Reader","Room_Alarm_Beacon"})
            if(v.Document.FindVisualByName(name) is BoxVisual lamp)lamp.Color=Color.Gray;
        for(int i=0;i<12;i++)
        {
            SetText(v.Document,$"FloorValue_{i:00}","NO CFD DATA");
            foreach(var prefix in new[]{"FloorHeat_","FloorFlow_","FloorTip_"})
                if(v.Document.FindVisualByName($"{prefix}{i:00}") is BoxVisual box)box.Visible=false;
            foreach(int side in new[]{-1,1})if(v.Document.FindVisualByName($"FloorWing_{i:00}_{side}") is BoxVisual wing)wing.Visible=false;
        }
    }
}
