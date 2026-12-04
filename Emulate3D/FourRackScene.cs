using System;
using System.Drawing;
using System.Text.Json;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private static readonly Color Frame=Color.FromArgb(31,39,49);
    private static readonly Color Metal=Color.FromArgb(95,112,128);
    private static readonly Color Cyan=Color.FromArgb(53,205,226);
    private static readonly Color Warm=Color.FromArgb(230,115,67);
    private static string ServerName(int rack,int unit)=>rack==1?$"Server_U{unit:00}":$"R{rack}_Server_U{unit:00}";

    public static void EnsureScene(Document d,Visual controller)
    {
        controller.Name="Olympus_Controller";
        if(d.FindVisualByName("Olympus_StructuredRoom_V2")!=null)
        {
            EnsureOperationalAccessories(d);
            PolishExistingScene(d);
            FinishRoom(d);
            return;
        }
        if(d.FindVisualByName("Olympus_FourRack_Room")!=null)throw new System.IO.IOException("Open the current Olympus room with OPEN_OLYMPUS.bat; this is the previous scene.");
        if(controller is BoxVisual c){c.Width=.10;c.Depth=.025;c.Height=.07;c.LocationX=.24;c.LocationY=2.40;c.LocationZ=-3.07;c.Color=Cyan;}
        // Room: x=-1.2..8.4, y=-3..3; a continuous 600 mm raised-floor grid.
        Box(d,"Olympus_StructuredRoom_V2",9.84,6.24,.14,3.6,0,-.10,Frame);
        for(int col=0;col<16;col++)for(int row=0;row<10;row++)
        {
            double x=-.9+col*.6,y=-2.7+row*.6;
            bool overPlenum=x>0&&x<6&&Math.Abs(y)<1.0;
            Box(d,$"{(overPlenum?"FloorCover":"RoomTile")}_{col:00}_{row:00}",.592,.592,.035,x,y,.60,
                Color.FromArgb(174,183,190));
        }
        Box(d,"Wall_North",9.72,.12,3.25,3.6,3.06,2.23,Color.FromArgb(181,190,198));
        Box(d,"Wall_East",.12,6.0,3.25,8.46,0,2.23,Color.FromArgb(170,181,190));
        // Near walls are cut down for the fixed overview; perimeter frames retain the room boundary.
        Box(d,"Wall_South_Cutaway",9.72,.12,.23,3.6,-3.06,.73,Color.FromArgb(181,190,198));
        Box(d,"Wall_West_Cutaway",.12,6.0,.23,-1.26,0,.73,Color.FromArgb(181,190,198));
        foreach(double x in new[]{-1.26,8.46})foreach(double y in new[]{-3.06,3.06})
            Box(d,$"RoomColumn_{x}_{y}",.14,.14,3.3,x,y,2.25,Metal);
        Box(d,"Ceiling_North",9.72,.12,.12,3.6,3.06,3.89,Metal);
        Box(d,"Ceiling_East",.12,6.12,.12,8.46,0,3.89,Metal);
        for(int n=0;n<4;n++)Box(d,$"CeilingLight_{n}",1.2,.12,.035,.3+n*2,2.25,3.65,Color.FromArgb(242,246,249));
        Box(d,"AccessDoor_Frame",1.02,.08,2.24,.05,2.97,1.75,Frame);
        Box(d,"AccessDoor",.88,.035,2.12,.05,2.92,1.72,Color.FromArgb(71,91,106));
        Box(d,"AccessDoor_Window",.54,.018,.57,.05,2.895,2.13,Color.FromArgb(126,184,201));
        Label(d,"AccessDoor_Label","ACCESS",-.20,2.87,2.91,.10);
        Box(d,"Plenum_Base",6,1.8,.03,3,0,-.015,Color.FromArgb(22,51,66));
        foreach(double side in new[]{-.93,.93})
        {
            Box(d,"Plenum_Rim_"+side,6,.025,.025,3,side,.60,Cyan);
            for(int n=0;n<6;n++)Box(d,$"FloorPedestal_{side}_{n}",.025,.025,.58,n+.25,side,.29,Metal);
        }
        for(int i=0;i<12;i++)
        {
            double x=.5+i%6,y=i/6==0?-.45:.45;
            Box(d,$"FloorHeat_{i:00}",.96,.86,.018,x,y,.30,Color.FromArgb(58,76,89));
            Box(d,$"FloorFlow_{i:00}",.01,.025,.025,x,y,.36,Cyan);
            Box(d,$"FloorTip_{i:00}",.035,.035,.035,x,y,.36,Color.White);
            foreach(var s in new[]{-1,1})Box(d,$"FloorWing_{i:00}_{s}",.08,.016,.016,x,y,.36,Cyan);
            var t=Text(d,$"FloorValue_{i:00}","-- C | -- m/s",x-.35,y,.46);t.LineHeight=.065;
        }
        for(int i=0;i<3;i++)for(int s=0;s<9;s++)
            Box(d,$"Grille_{i}_{s}",.026,.52,.025,5.29+s*.065,-.6+i*.6,.623,Metal);
        Box(d,"ColdAisle_Band",1.2,3.45,.006,5.45,0,.623,Color.FromArgb(96,171,186));
        Box(d,"HotAisle_Band",1.2,3.45,.006,7.83,0,.623,Color.FromArgb(190,141,112));
        Label(d,"ColdAisle_Sign","COLD AISLE",4.87,-1.86,.74,.12);
        Label(d,"HotAisle_Sign","HOT AISLE",7.25,-1.86,.74,.12);
        Label(d,"ServiceArea_Sign","MECHANICAL / SERVICE",.45,1.85,.74,.11);

        Box(d,"CRAC_Unit",.88,1.2,1.85,-.60,0,1.565,Frame);
        Box(d,"CRAC_Front",.90,.045,1.5,-.60,-.624,1.53,Color.FromArgb(39,59,75));
        for(int i=0;i<13;i++)Box(d,$"CRAC_Louver_{i}",.68,.018,.016,-.6,-.655,.90+i*.069,Metal);
        Box(d,"CRAC_SupplyDuct",.18,1.20,.55,-.09,0,.30,Color.FromArgb(32,102,126));
        Box(d,"CRAC_Status_Light",.10,.018,.035,-.83,-.658,2.2,Cyan);
        var crac=Text(d,"CRAC_Label","CRAC 01",-.98,-.67,2.32);crac.LineHeight=.095;
        // Physical room accessories are schematic; only the outlined floor is CFD.
        Box(d,"Overhead_ReturnRoute",8.1,.28,.22,3.40,2.30,3.40,Color.FromArgb(135,146,155));
        Box(d,"Return_OverHotAisle",.28,4.70,.22,7.59,0,3.40,Color.FromArgb(135,146,155));
        Box(d,"CRAC_ReturnDrop",.28,.28,.80,-.65,2.30,2.89,Color.FromArgb(135,146,155));
        Box(d,"CRAC_ReturnConnection",.28,2.30,.20,-.65,1.15,2.55,Color.FromArgb(135,146,155));
        Box(d,"CableTray",.32,3.5,.07,6.65,0,3.10,Frame);
        for(int n=0;n<15;n++)Box(d,$"CableTray_Rung_{n}",.34,.022,.015,6.65,-1.68+n*.24,3.14,Metal);
        for(int r=1;r<=4;r++)BuildRack(d,r,-1.2+(r-1)*.8);
        EnsureOperationalAccessories(d);
        PolishExistingScene(d);

        // A single operator panel sits on the near room boundary, clear of the service path.
        Box(d,"Telemetry_Panel",5.40,.075,1.80,2.35,-3.09,1.78,Color.FromArgb(18,29,40));
        Box(d,"Telemetry_Accent",5.40,.08,.025,2.35,-3.09,2.69,Cyan);
        Label(d,"Room_Title","OLYMPUS DC-01",1.15,-3.14,2.54,.15);
        Label(d,"Dashboard_Status","OPERATIONAL REPLAY READY",1.15,-3.14,2.34,.095);
        Label(d,"Dashboard_Temperatures","RACK TEMPERATURE",.95,-3.14,2.10,.10);
        Label(d,"Dashboard_Airflow","HVAC AND AIRFLOW",3.55,-3.14,2.10,.10);
        Label(d,"Dashboard_Sequence","TIME 00:00:00  |  24 H SCENARIO",1.15,-3.14,1.49,.085);
        Label(d,"Dashboard_PLC","SIMULATION DATA",.95,-3.14,1.34,.080);
        Label(d,"Map_Legend","COLORS: COOL TO HOT\nSELECT CONTROLLER FOR REPLAY",.95,-3.14,1.15,.070);
        for(int n=0;n<16;n++)Box(d,$"Temperature_Key_{n}",.105,.018,.025,2.5+n*.105,-3.145,1.10,TemperatureColor(22+68*n/15.0));
        Label(d,"Return_Label","RETURN AIR",3,2.12,3.58,.09);
        FinishRoom(d);
    }

    private static void EnsureOperationalAccessories(Document d)
    {
        // Schematic assets for the separate operational time-series model.
        // The CFD-backed live controller still solves the original one-CRAC
        // plenum; these boxes do not claim a second CFD boundary condition.
        if(d.FindVisualByName("CRAC_Unit_02")!=null)return;
        Box(d,"CRAC_Unit_02",.88,1.10,1.85,-.60,-1.77,1.565,Frame);
        Box(d,"CRAC_02_Front",.90,.045,1.50,-.60,-2.34,1.53,Color.FromArgb(39,59,75));
        for(int i=0;i<13;i++)Box(d,$"CRAC_02_Louver_{i}",.68,.018,.016,-.60,-2.38,.90+i*.069,Metal);
        Box(d,"CRAC_02_Status_Light",.10,.018,.035,-.83,-2.37,2.20,Cyan);
        Box(d,"CRAC_02_SupplyDuct",.18,.40,.55,-.09,-1.77,.30,Color.FromArgb(32,102,126));
        Box(d,"UPS_01",.72,.80,1.65,-.63,1.88,1.47,Color.FromArgb(57,68,82));
        Box(d,"UPS_01_Front",.74,.035,1.42,-.63,1.455,1.47,Metal);
        Box(d,"UPS_01_Status_Light",.09,.02,.035,-.85,1.428,2.16,Cyan);
        for(int r=1;r<=4;r++)
        {
            double y=-1.2+(r-1)*.8;
            Box(d,$"Outlet_{r:00}",.30,.35,.10,5.45,y,2.90,Color.FromArgb(32,102,126));
            Box(d,$"Outlet_{r:00}_Diffuser",.28,.33,.02,5.45,y,2.84,Cyan);
        }
    }

    private static void PolishExistingScene(Document d)
    {
        EnsureSecurityAccessories(d);
        // Old signed models already contain the room. Keep the improvement
        // idempotent so loading and rebuilding cannot stack duplicate visuals.
        SetText(d,"Room_Title","OLYMPUS DC-01");
        SetText(d,"Map_Legend","COLORS: COOL TO HOT\nSELECT CONTROLLER FOR REPLAY");
        if(d.FindVisualByName("CRAC_Label") is TextVisual oldHvacLabel)oldHvacLabel.Visible=false;
        foreach(var (name,x) in new[]{("HVAC1_Name",-.60),("HVAC2_Name",-.60),("UPS_Name",-.63)})
            if(d.FindVisualByName(name) is TextVisual label)label.LocationX=x;
        if(d.FindVisualByName("Supply_Trunk")!=null)return;
        foreach(var (name,y,depth) in new[]{("HVAC1_Base",0.0,1.28),("HVAC2_Base",-1.77,1.18),("UPS_Base",1.88,.88)})
            Box(d,name,1.0,depth,.055,-.61,y,.615,Metal);
        Box(d,"Supply_Trunk",5.72,.24,.18,2.64,-2.30,3.36,Color.FromArgb(64,105,126));
        Box(d,"Supply_Riser",.24,.24,1.02,-.10,-2.30,2.77,Color.FromArgb(64,105,126));
        for(int r=1;r<=4;r++)
        {
            double y=-1.2+(r-1)*.8;
            double middle=(-2.30+y)/2;
            Box(d,$"Outlet_{r:00}_Branch",.20,Math.Abs(y+2.30)+.22,.18,5.45,middle,3.36,Color.FromArgb(64,105,126));
            Box(d,$"Outlet_{r:00}_Drop",.20,.20,.42,5.45,y,3.10,Color.FromArgb(64,105,126));
            Box(d,$"Outlet_{r:00}_Bracket",.34,.38,.035,5.45,y,2.97,Metal);
        }
        for(int r=1;r<=4;r++)
        {
            double y=-1.2+(r-1)*.8;
            for(int side=0;side<2;side++)Box(d,$"R{r}_Foot_{side}",.22,.21,.045,6.10+side*1.08,y,.63,Metal);
        }
        Label(d,"HVAC1_Name","HVAC 01 / DUTY",-.60,-.69,2.38,.075);
        Label(d,"HVAC2_Name","HVAC 02 / STANDBY",-.60,-2.40,2.38,.069);
        Label(d,"UPS_Name","UPS 01",-.63,1.43,2.37,.075);
    }

    private static TextVisual Label(Document d,string name,string value,double x,double y,double z,double size)
    {var text=Text(d,name,value,x,y,z);text.LineHeight=size;return text;}

    private static void RefreshRoomDisplay(Visual v,bool replay)
    {
        bool inspect=LegacyDisplayTest&&Get<bool>(v,"View_FloorCutaway",false),labels=Get<bool>(v,"View_FloorLabels",false);
        if(v.Document.FindVisualByName("ColdAisle_Band") is BoxVisual band)band.Visible=!inspect;
        for(int rack=1;rack<=4;rack++)
        {
            if(v.Document.FindVisualByName($"Finish_Grate_{rack}") is BoxVisual grate)grate.Visible=!inspect;
            for(int slat=0;slat<8;slat++)
                if(v.Document.FindVisualByName($"Finish_GrateSlat_{rack}_{slat}") is BoxVisual grille)grille.Visible=!inspect;
        }
        for(int col=0;col<16;col++)for(int row=0;row<10;row++)
            if(v.Document.FindVisualByName($"FloorCover_{col:00}_{row:00}") is BoxVisual tile)tile.Visible=!inspect;
        for(int i=0;i<12;i++)
        {
            foreach(var prefix in new[]{"FloorHeat_","FloorFlow_","FloorTip_"})
                if(v.Document.FindVisualByName($"{prefix}{i:00}") is BoxVisual b)b.Visible=inspect;
            foreach(int side in new[]{-1,1})if(v.Document.FindVisualByName($"FloorWing_{i:00}_{side}") is BoxVisual b)b.Visible=inspect;
            if(v.Document.FindVisualByName($"FloorValue_{i:00}") is TextVisual t)t.Visible=inspect&&labels;
        }
        bool full=LegacyDisplayTest&&Get<bool>(v,"Sim_DataValid",false)&&Get<bool>(v,"View_FullServerHeat",false);
        for(int r=1;r<=4;r++)for(int unit=1;unit<=20;unit++)
            if(v.Document.FindVisualByName(ServerName(r,unit)) is BoxVisual body)
                body.Color=full?TemperatureColor(replay?Get<double>(v,$"R{r}_Inlet_C",22):
                    Math.Max(Get<double>(v,$"R{r}_CPU1_C",22),Get<double>(v,$"R{r}_CPU2_C",22))):Frame;
    }

    private static void BuildRack(Document d,int r,double center)
    {
        string prefix=$"R{r}_";
        foreach(double x in new[]{6.08,7.18})foreach(double side in new[]{-.30,.30})
            Box(d,$"{prefix}Rail_{x}_{side}",.035,.035,2.02,x,center+side,1.655,Frame);
        foreach(double z in new[]{.65,2.65})Box(d,prefix+"Cross_"+z,1.14,.63,.04,6.63,center,z,Frame);
        Box(d,prefix+"SideShell",1.08,.018,1.91,6.63,center+.305,1.65,Color.FromArgb(39,47,57));
        for(int unit=1;unit<=20;unit++)
        {
            double z=.70+(unit-.5)*.04445;
            Box(d,ServerName(r,unit),.86,.48,.039,6.58,center,z,Color.FromArgb(62,76,91));
            Box(d,$"{prefix}Handle_{unit}",.04,.045,.021,6.10,center-.257,z,Metal);
            for(int cpu=1;cpu<=2;cpu++)Box(d,$"{prefix}CPU{cpu}_U{unit:00}",.016,.215,.026,6.14,center-.117+(cpu-1)*.234,z,Cyan);
            Box(d,$"{prefix}LED_{unit}",.012,.02,.011,6.127,center+.20,z,Color.FromArgb(70,230,160));
        }
        for(int unit=21;unit<=42;unit++)Box(d,$"{prefix}Blank_U{unit}",.025,.49,.041,6.135,center,.70+(unit-.5)*.04445,Color.FromArgb(25,31,39));
        Box(d,prefix+"Header",.06,.59,.24,6.12,center,2.77,Frame);
        var title=Label(d,prefix+"Title",$"R{r:00} / 42U",6.075,center+.25,2.85,.060);title.RotationYDegrees=90;
        var read=Label(d,prefix+"Readout","CPU -- / -- C\nAIR -- m3/s",6.072,center+.25,2.76,.046);read.RotationYDegrees=90;
        Box(d,prefix+"StatusLight",.04,.035,.025,6.067,center-.245,2.84,Color.Gray);
        Box(d,prefix+"PDU",.055,.050,1.60,7.14,center-.245,1.5,Color.FromArgb(48,59,70));
    }

    private static void ApplyRacks(Visual v,JsonElement root)
    {
        if(!root.TryGetProperty("Racks",out var racks)||racks.GetArrayLength()!=4)throw new System.IO.IOException("MATLAB four-rack response required");
        double allocated=0;
        for(int r=1;r<=4;r++)
        {
            var data=racks[r-1];double c1=data.GetProperty("CPU1_die_est_C").GetDouble(),c2=data.GetProperty("CPU2_die_est_C").GetDouble();
            if(!data.GetProperty("DataValid").GetBoolean())throw new System.IO.IOException("Invalid rack data");
            foreach(var pair in new[]{("CPU1_die_est_C","CPU1_C"),("CPU2_die_est_C","CPU2_C"),("Rack_inlet_C","Inlet_C"),("Rack_outlet_C","Outlet_C"),("CRAC_flow_m3_s","Supply_m3s"),("Rack_demand_flow_m3_s","Demand_m3s"),("CPU_input_W","Power_W"),("Recirculation_fraction","Recirculation")})
                CopyDouble(data,v,pair.Item1,$"R{r}_{pair.Item2}");
            double flow=data.GetProperty("CRAC_flow_m3_s").GetDouble();allocated+=flow;
            InspectRack(v,r,"MATLAB CFD",true,data.GetProperty("Rack_inlet_C").GetDouble(),
                data.GetProperty("Rack_outlet_C").GetDouble(),flow,data.GetProperty("CPU_input_W").GetDouble()/1000,
                Get<double>(v,"CRAC_SupplyTemp_C",0),"CFD data valid");
            for(int unit=1;unit<=20;unit++)
            {
                ((BoxVisual)v.Document.FindVisualByName(ServerName(r,unit))).Color=Get<bool>(v,"View_FullServerHeat",false)?TemperatureColor(Math.Max(c1,c2)):Frame;
                if(LegacyDisplayTest)for(int cpu=1;cpu<=2;cpu++)((BoxVisual)v.Document.FindVisualByName($"R{r}_CPU{cpu}_U{unit:00}")).Color=TemperatureColor(cpu==1?c1:c2);
            }
            SetText(v.Document,$"R{r}_Readout",$"CPU {c1:F1} / {c2:F1} C\nAIR {flow:F3} m3/s");
            ((BoxVisual)v.Document.FindVisualByName($"R{r}_StatusLight")).Color=data.GetProperty("ThermalAlarm").GetBoolean()?Warm:Cyan;
        }
        if(Math.Abs(allocated-root.GetProperty("CRAC_flow_m3_s").GetDouble())>1e-7)throw new System.IO.IOException("Rack allocation does not conserve supply flow");
    }
}
