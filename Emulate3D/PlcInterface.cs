using System.Globalization;
using System.Text.Json;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private static readonly Dictionary<string,Type> InterfaceTypes=new();
    private int lastPlcRequest;
    private DateTime lastGoodUtc=DateTime.MinValue;

    private static void InitializeInterface(Visual v)
    {
        foreach(var name in new[]{"PLC_Mode","PLC_Busy","PLC_DataValid","PLC_Ready"})Add(v,name,typeof(bool),false,"01 PLC handshake");
        Add(v,"PLC_Stale",typeof(bool),true,"01 PLC handshake");
        foreach(var name in new[]{"PLC_RequestSeq","PLC_AckSeq","PLC_DoneSeq","PLC_FaultCode","PLC_Heartbeat"})Add(v,name,typeof(int),0,"01 PLC handshake");
        Add(v,"PLC_SchemaVersion",typeof(int),2,"01 PLC handshake");
        Add(v,"PLC_DataAge_s",typeof(double),-1.0,"01 PLC handshake");
        Add(v,"View_FloorCutaway",typeof(bool),false,"00 Display");
        Add(v,"View_FloorLabels",typeof(bool),false,"00 Display");
        Add(v,"View_FullServerHeat",typeof(bool),false,"00 Display");
        Add(v,"View_TelemetryPanel",typeof(bool),false,"00 Display");
        Add(v,"CFD_Time_s",typeof(double),0.0,"MATLAB Outputs");
        for(int i=1;i<=12;i++)foreach(var key in new[]{"Temperature_C","Speed_m_s","Ux_m_s","Uy_m_s","Uz_m_s"})
            Add(v,$"Floor_{i:00}_{key}",typeof(double),0.0,"CFD Floor Outputs");
    }

    private void RefreshInterface(Visual v)
    {
        double age=lastGoodUtc==DateTime.MinValue?-1:(DateTime.UtcNow-lastGoodUtc).TotalSeconds;
        bool stale=age<0||age>60;
        Set(v,"PLC_DataAge_s",age);Set(v,"PLC_Stale",stale);
        if(stale)Set(v,"PLC_DataValid",false);
        Set(v,"PLC_Ready",Get<bool>(v,"PLC_Mode",false)&&Get<bool>(v,"Sim_RunCmd",true)&&!Get<bool>(v,"PLC_Busy",false));
        RefreshRoomDisplay(v,false);
        SetText(v.Document,"Dashboard_PLC",Get<bool>(v,"PLC_Mode",false)?$"PLC MODE | ACK {Get<int>(v,"PLC_AckSeq",0)} | FAULT {Get<int>(v,"PLC_FaultCode",0)}":"LOCAL MODE | PLC INTERFACE AVAILABLE");
    }

    private static void ValidateCommand(Visual v)
    {
        void Check(string name,double lo,double hi){double n=Get<double>(v,name,double.NaN);if(!double.IsFinite(n)||n<lo||n>hi)throw new ArgumentException($"{name} must be {lo} to {hi}");}
        Check("CRAC_Fan_PWM",0,100);Check("CRAC_SupplyTemp_C",0,50);Check("CRAC_Capacity",0,1);
        for(int r=1;r<=4;r++){Check($"R{r}_CPU1_Load_W",0,205);Check($"R{r}_CPU2_Load_W",0,205);Check($"R{r}_ServerFan_PWM",0,100);}
    }

    private static void ValidateMeasurements(JsonElement root)
    {
        // Validate the complete packet before committing any output properties.
        void Finite(JsonElement item,string key){if(!double.IsFinite(item.GetProperty(key).GetDouble()))throw new IOException("Invalid "+key);}
        if(root.GetProperty("Racks").GetArrayLength()!=4||root.GetProperty("FloorZones").GetArrayLength()!=12)throw new IOException("Incomplete measurement packet");
        double total=0;
        for(int r=0;r<4;r++)
        {
            var item=root.GetProperty("Racks")[r];
            if(ReadInteger(item,"RackId")!=r+1||!item.GetProperty("DataValid").GetBoolean())throw new IOException("Invalid rack identity/data");
            foreach(var k in new[]{"CPU1_die_est_C","CPU2_die_est_C","Rack_inlet_C","Rack_outlet_C","CRAC_flow_m3_s","Rack_demand_flow_m3_s","CPU_input_W","Recirculation_fraction"})Finite(item,k);
            total+=item.GetProperty("CRAC_flow_m3_s").GetDouble();
        }
        if(Math.Abs(total-root.GetProperty("CRAC_flow_m3_s").GetDouble())>1e-7)throw new IOException("Supply conservation failed");
        foreach(var item in root.GetProperty("FloorZones").EnumerateArray())foreach(var k in new[]{"x_m","y_m","z_m","Ux_m_s","Uy_m_s","Uz_m_s","Speed_m_s","Temperature_C"})Finite(item,k);
        if(root.GetProperty("CFD_time_s").GetDouble()!=root.GetProperty("FloorMapCFDTime_s").GetDouble())throw new IOException("Stale floor map");
    }

    private static void ExportInterface(Visual v,string path)
    {
        var rows=new List<string>{"Tag,Direction,PLCType,Units,Range,Description"};
        foreach(var (name,type) in InterfaceTypes.OrderBy(p=>p.Key))
        {
            // Replay controls and measurements are simulation-only. They must
            // not silently expand the teammate's PLC interface contract.
            if(name.StartsWith("External_")||name.StartsWith("Test_")||name is "Temp_PV" or "Humidity_PV" or "Fala_SensorTemp" or "Fala_SensorHum")continue;
            if(name.StartsWith("View_")||name.StartsWith("Operational_")||name.StartsWith("Local_")||
                name.StartsWith("Power_")||type==typeof(string))continue;
            bool command=name is "PLC_Mode" or "PLC_RequestSeq" or "Sim_RunCmd" or "Sim_ResetCmd" or "CRAC_Fan_PWM" or "CRAC_SupplyTemp_C" or "CRAC_Capacity"||name.EndsWith("Load_W")||name.EndsWith("ServerFan_PWM");
            string units=name.EndsWith("_C")?"degC":name.EndsWith("_W")?"W":name.Contains("PWM")?"percent":name.Contains("m3s")?"m3/s":name.EndsWith("m_s")?"m/s":name.EndsWith("_s")?"s":"1";
            string range=name.Contains("PWM")?"0..100":name.EndsWith("Load_W")?"0..205":name=="CRAC_SupplyTemp_C"?"0..50":name=="CRAC_Capacity"?"0..1":"See handoff";
            string plcType=type==typeof(bool)?"BOOL":type==typeof(int)?"DINT":"REAL";
            object value=v.GetCustomProperty(name).Value;
            if(value.GetType()!=type)throw new IOException("Native tag type mismatch: "+name);
            rows.Add($"{name},{(command?"PLC_TO_EMULATE":"EMULATE_TO_PLC")},{plcType},{units},{range},Native Olympus_Controller property");
        }
        File.WriteAllLines(path,rows);
        Trace($"PLC_TAGS_EXPORTED count={rows.Count-1}");
    }
}
