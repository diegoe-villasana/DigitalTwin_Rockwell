using System;
using System.Drawing;
using System.IO;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private static string[] SecurityFields=>new[]{
        "Room_Access_Granted","Room_Access_Denied","Room_Door_Open","Room_Door_Forced",
        "Room_Access_Alarm_Latched","Room_Smoke_Test_Active","Room_Smoke_Alarm_Latched",
        "Room_Alarm_Ack_Request","Room_Alarm_Reset_Request","Room_Alarm_Acknowledged","Room_Annunciator_Active"
    };

    private static void EnsureSecurityAccessories(Document d)
    {
        // Real opening in the schematic wall; door leaf and window slide together.
        if(d.FindVisualByName("Wall_North") is BoxVisual wall){wall.Width=7.90;wall.LocationX=4.51;}
        if(d.FindVisualByName("AccessDoor_Frame") is BoxVisual frame){frame.Height=.07;frame.LocationY=2.835;}
        if(d.FindVisualByName("Access_Reader")!=null)return;
        var wallColor=Color.FromArgb(181,190,198);
        Box(d,"Access_Wall_Left",.80,.12,3.25,-.86,3.06,2.23,wallColor);
        Box(d,"Access_Wall_Lintel",1.02,.12,.985,.05,3.06,3.3625,wallColor);
        foreach(double x in new[]{-.425,.525})Box(d,"Access_Jamb_"+x,.07,.08,2.17,x,2.97,1.715,Frame);
        Box(d,"Access_Reader",.14,.035,.22,-.70,2.965,1.70,Frame);
        Box(d,"Access_Status_Light",.09,.02,.04,-.70,2.94,1.75,Color.Gray);
        Box(d,"Room_Alarm_Beacon",.18,.08,.16,-.70,2.96,2.65,Color.Gray);
        // Rack-1 detector test indicator mounted on the rack header.
        Box(d,"Smoke_Detector_R1",.12,.16,.12,6.12,-1.2,2.95,Color.WhiteSmoke);
        Box(d,"Smoke_Status_Light",.015,.07,.025,6.052,-1.2,2.95,Color.Gray);
    }

    private static void ResetSecurityDisplay(Visual v)
    {
        PositionDoor(v.Document,false);
        foreach(string name in new[]{"Access_Status_Light","Room_Alarm_Beacon","Smoke_Status_Light"})
            if(v.Document.FindVisualByName(name) is BoxVisual lamp)lamp.Color=Color.Gray;
    }

    private static void ApplySecuritySample(Visual v,ReplaySeries data,int second)
    {
        bool B(string name)=>data.At(name,second)>.5;
        PositionDoor(v.Document,B("Room_Door_Open"));
        if(v.Document.FindVisualByName("Access_Status_Light") is BoxVisual access)
            access.Color=B("Room_Access_Alarm_Latched")?Warm:B("Room_Access_Denied")?Color.Gold:B("Room_Access_Granted")?Cyan:Color.Gray;
        if(v.Document.FindVisualByName("Smoke_Status_Light") is BoxVisual smoke)
            smoke.Color=B("Room_Smoke_Test_Active")?Warm:Color.Gray;
        bool alarm=B("Room_Access_Alarm_Latched")||B("Room_Smoke_Alarm_Latched");
        InspectSecurity(v,"Recorded synthetic scenario",true,B("Room_Door_Open"),B("Room_Access_Granted"),
            B("Room_Access_Denied"),B("Room_Door_Forced"),B("Room_Smoke_Test_Active"),alarm,B("Room_Alarm_Acknowledged"));
        if(v.Document.FindVisualByName("Room_Alarm_Beacon") is BoxVisual beacon)
            beacon.Color=alarm?(B("Room_Annunciator_Active")?Warm:Color.Gold):Color.Gray;
        string state=B("Room_Smoke_Alarm_Latched")?"SMOKE TEST ALARM":B("Room_Access_Alarm_Latched")?"FORCED DOOR ALARM":B("Room_Access_Denied")?"ACCESS DENIED":B("Room_Door_Open")?"AUTHORIZED ENTRY":"ROOM SECURE";
        SetText(v.Document,"Dashboard_Sequence",state+(alarm?(B("Room_Alarm_Acknowledged")?"  |  ACKNOWLEDGED":"  |  UNACKNOWLEDGED"):""));
    }

    private static void VerifySecurityReplay(Visual v,ReplaySeries data)
    {
        var document=v.Document;
        if(document.FindVisualByName("Finish_Entry_Landing") is not BoxVisual landing||
           document.FindVisualByName("Finish_Door_Sill") is not BoxVisual sill||
           Math.Abs(landing.LocationY+landing.Height/2-FinishedFloor)>.001||
           Math.Abs(landing.LocationZ-landing.Depth/2-(sill.LocationZ+sill.Depth/2))>.001||
           document.FindVisualByName("Telemetry_Panel") is not BoxVisual panel||panel.LocationX<8.52)
            throw new IOException("Entrance threshold or side telemetry mount is misplaced");
        bool telemetry=Get<bool>(v,"View_TelemetryPanel",false);
        try
        {
            foreach(bool visible in new[]{false,true})
            {
                Set(v,"View_TelemetryPanel",visible);
                if(panel.Visible!=visible||TelemetryLabels.Any(entry=>(document.FindVisualByName(entry.Name) as TextVisual)?.Visible!=visible))
                    throw new IOException("Photo view does not control the full telemetry display");
            }
        }
        finally {Set(v,"View_TelemetryPanel",telemetry);ShowTelemetry(v);}
        foreach(int second in new[]{0,32410,32530,43200,43260,54000,54060,54120,54180,54240,61200,61260,61320,61380,61440})
        {
            ApplyOperationalSample(v,data,second);
            bool open=second==32410||(second>=54000&&second<54180);
            bool alarm=(second>=54000&&second<54240)||(second>=61200&&second<61440);
            bool acknowledged=(second>=54060&&second<54240)||(second>=61260&&second<61440);
            if(v.Document.FindVisualByName("AccessDoor") is not BoxVisual door||Math.Abs(door.LocationX-(open?1.10:.05))>.001||
               v.Document.FindVisualByName("Room_Alarm_Beacon") is not BoxVisual beacon||
               beacon.Color.ToArgb()!=(alarm?(acknowledged?Color.Gold:Warm):Color.Gray).ToArgb())
                throw new IOException("Security visual state mismatch at "+second);
            if(Math.Abs(door.LocationY-door.Height/2-FinishedFloor)>.001||MovingDoorParts.Any(part=>
               document.FindVisualByName(part.Name) is not BoxVisual box||Math.Abs(box.LocationX-door.LocationX-part.Offset)>.001))
                throw new IOException("Door threshold or moving hardware mismatch at "+second);
            bool smoke=second>=61200&&second<61380;
            if((data.At("RACK1_RACK_Alarma_Humo",second)>.5)!=smoke)
                throw new IOException("Rack detector signal mismatch at "+second);
            bool granted=second>=32400&&second<32520,denied=second>=43200&&second<43260;
            bool accessAlarm=second>=54000&&second<54240,smokeAlarm=second>=61200&&second<61440;
            string expected=smokeAlarm?"SMOKE TEST ALARM":accessAlarm?"FORCED DOOR ALARM":denied?"ACCESS DENIED":open?"AUTHORIZED ENTRY":"ROOM SECURE";
            expected+=alarm?(acknowledged?"  |  ACKNOWLEDGED":"  |  UNACKNOWLEDGED"):"";
            if(v.Document.FindVisualByName("AccessDoor_Window") is not BoxVisual window||Math.Abs(window.LocationX-door.LocationX)>.001||
               v.Document.FindVisualByName("Access_Status_Light") is not BoxVisual reader||reader.Color.ToArgb()!=(accessAlarm?Warm:denied?Color.Gold:granted?Cyan:Color.Gray).ToArgb()||
               v.Document.FindVisualByName("Smoke_Status_Light") is not BoxVisual detector||detector.Color.ToArgb()!=(smoke?Warm:Color.Gray).ToArgb()||
               v.Document.FindVisualByName("Dashboard_Sequence") is not TextVisual status||status.Text!=expected)
                throw new IOException("Security indicators or status mismatch at "+second);
        }
        Trace("REPLAY_SECURITY_VERIFIED access=authorized,denied,forced smoke=test ack=silence reset=clear_input_required");
    }
}
