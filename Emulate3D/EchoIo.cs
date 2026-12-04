using Demo3D.PLC;
using Demo3D.PLC.Comms;
using Demo3D.PLC.Rockwell.Comms.Net;
using Demo3D.TagServer;
using Demo3D.TagServer.NetServer;
using Demo3D.Visuals;

namespace Demo3D.Components;

public sealed partial class Component
{
    private EchoLink? echoLink;

    private sealed class EchoLink : IDisposable
    {
        internal const string Name = "Olympus Logix Echo";
        private const string Program = "Program:Prog_Termico.";
        private const string Command = "Echo_VFD_Cmd_Hz";
        private const string LoadProfileClock = "LoadProfile_SimTime_s";
        private const string StartGenerator = "Solicitud_Arranque_Generador";
        private const string StopGenerator = "Solicitud_Paro_Generador";
        private const string ServerControlEnable = "RackServerControl_Enable";
        private const int AllServerBits = (1 << ExternalPlant.ServersPerRack) - 1;
        private static readonly string[] ServerMaskTags = Enumerable.Range(1, 4)
            .Select(rack => $"R{rack}_ServerMask_Cmd").ToArray();
        private const double FullScaleHz = ExternalPlant.VfdFullScaleHz;
        private const double SupplyC = 18;
        internal static readonly string[] TopProbeTags =
            { "R1_Probe_Top_C", "R2_Probe_Top_C", "R3_Probe_Top_C", "R4_Probe_Top_C" };
        private static readonly (string Property, string Tag, object Initial)[] Outputs = {
            ("Echo_Temp_PV", "Temp_PV", 22f),
            ("Echo_Humedad_PV", "Humedad_PV", 40f),
            ("Echo_Carga_Real", "Carga_Real", 0f),
            ("Fala_SensorTemp", "Falla_SensorTemp", true),
            ("Fala_SensorHum", "Falla_SensorHum", true),
            ("External_MainsAvailable", "Alimentacion_Principal", true),
        };
        private static readonly (string Suffix, object Initial)[] UpsSignals = {
            ("Salida_Ok",false),("EnBateria",false),("Bateria_Baja",false),("Falla",false),
            ("Sobrecarga",false),("Bypass_Activo",false),("Comunicacion_Ok",false),
            ("Bateria_Porcentaje",0f),("Minutos_Autonomia",0f),("Salida_Porcentaje",0f),
        };
        private static readonly string[] PowerFeedback = {"Generador_en_Marcha","Generador_Disponible","Generador_Falla",
            "ATS_En_Red","ATS_En_Generador","ATS_Falla","ATS_Transferencia_en_Curso"};
        private static readonly (string Tag, object Initial)[] Inputs = {
            (StartGenerator,false),(StopGenerator,false),("Temp_SP",0f),("Modo_Auto",false),
            ("Modo_Program",false),("Carga_Pred",0f),
        };

        private readonly Visual visual;
        private readonly IServer server;
        private readonly ServerItem command;
        private readonly ServerItem serverControlEnable;
        private readonly ServerItem[] serverMaskInputs;
        private readonly int[] serverMasks = Enumerable.Repeat(AllServerBits, 4).ToArray();
        private bool serverControlEnabled;
        private readonly Task connect;
        private double exchangedAt = -.25;
        private int sequence;
        private bool reportedLive;
        internal string Status { get; private set; } = "ECHO I/O CONNECTING";
        internal bool? GeneratorStart { get; private set; } = false;
        internal bool GeneratorStop { get; private set; }

        internal static IServer Configure(Visual visual)
        {
            Add(visual, Command, typeof(float), 0f, "Logix Echo I/O");
            foreach (var (property, _, initial) in Outputs)
                Add(visual, property, initial.GetType(), initial, "Logix Echo I/O");

            var connections = visual.Document.Connections ?? throw new IOException("The current Emulate3D edition does not expose I/O connections.");
            var server = connections.FindServer(Name);
            if (server == null)
            {
                var address = new LogixEchoAddressEditor { CpuName = "DataCenter" };
                var configuration = new NetServerConfiguration {
                    Address = new NetServerAddress("logixecho") { Address = address.GetAddress().ToString() },
                    ConnectAutomatically = TriStateYN.No,
                };
                server = connections.AddServer(Name, configuration) ?? throw new IOException("Could not add the native Logix Echo I/O server.");
            }

            foreach (var (property, tag, initial) in Outputs)
                Bind(property, tag, initial.GetType(), AccessRights.WriteToPLC);
            Bind(Command, "VFD_Cmd", typeof(float), AccessRights.ReadFromPLC);
            Bind("External_Time_s", LoadProfileClock, typeof(float), AccessRights.WriteToPLC, programScoped: false);
            if (server[LoadProfileClock] is { } clock)
                clock.WriteThrough = ServerItem.TriState.Yes;
            foreach (string prefix in new[]{"UPS_TI_","UPS_Mecanico_"})
                foreach (var (suffix,initial) in UpsSignals.Append((prefix=="UPS_TI_"?"Entrada_Ok":"Entrada_OK",false)))
                    BindAdditional(prefix+suffix,initial,AccessRights.WriteToPLC);
            foreach (string tag in PowerFeedback) BindAdditional(tag,false,AccessRights.WriteToPLC);
            foreach (var (tag,initial) in Inputs) BindAdditional(tag,initial,AccessRights.ReadFromPLC);
            BindAdditional(ServerControlEnable, false, AccessRights.ReadFromPLC, programScoped: false);
            foreach (string tag in ServerMaskTags)
                BindAdditional(tag, AllServerBits, AccessRights.ReadFromPLC, programScoped: false);
            if (Get<bool>(visual,ProbeEchoEnabled,false))
            {
                foreach (var probe in RackProbes)
                    Bind(probe.Name,probe.Name,typeof(float),AccessRights.WriteToPLC,programScoped:false);
                Bind(ProbeValidTag,ProbeValidTag,typeof(bool),AccessRights.WriteToPLC,programScoped:false);
            }
            return server;

            void BindAdditional(string tag,object initial,AccessRights rights,bool programScoped=true)
            {
                Add(visual,"Echo_"+tag,initial.GetType(),initial,"Logix Echo I/O");
                Bind("Echo_"+tag,tag,initial.GetType(),rights,programScoped);
            }

            void Bind(string property, string tag, Type type, AccessRights rights, bool programScoped=true)
            {
                var item = server.LoadItem((programScoped ? Program : "") + tag) ?? throw new IOException("Unable to load Echo I/O item " + tag);
                item.ConfiguredType = type;
                item.ScanRate = .1f;
                if (!connections.FindAllBindings(item).Any())
                    connections.Bind(visual, property, item, rights);
            }
        }

        internal static EchoLink? Start(Visual visual)
        {
            if (Environment.GetEnvironmentVariable("OLYMPUS_VERIFY_EXTERNAL") == "1") return null;
            return new EchoLink(visual, Configure(visual));
        }

        private EchoLink(Visual visual, IServer server)
        {
            this.visual = visual;
            this.server = server;
            command = server[Program + "VFD_Cmd"] ?? throw new IOException("The native VFD_Cmd binding was not loaded.");
            serverControlEnable = ReadItem(ServerControlEnable);
            serverMaskInputs = ServerMaskTags.Select(ReadItem).ToArray();
            connect = server.ConnectAsync(false, null!);
            sequence = Get<int>(visual, "External_CommandSeq", 0);
            Trace("ECHO_NATIVE_CONNECT " + server.ServerName);

            ServerItem ReadItem(string tag) => server[tag] ?? throw new IOException($"Missing native Echo I/O item {tag}.");
        }

        internal bool AllowsServer(int rack, int unit) =>
            !serverControlEnabled || (serverMasks[rack] & (1 << unit)) != 0;

        internal void Exchange(Visual panel, ExternalPlant plant, BackupPower power, double now, double[] loads, bool enabled)
        {
            if (now - exchangedAt < .25) return;
            exchangedAt = now;
            // Temp_PV = mean of the four rack-top probes; published only when all four readings are valid.
            float[] tops = TopProbeTags.Select(tag => Get<float>(visual, tag, float.NaN)).ToArray();
            bool temperatureValid = enabled && !ScenarioFlag(visual, panel, "Test_TempSensorFault")
                && Get<bool>(visual, ProbeValidTag, false) && tops.All(float.IsFinite);
            if (temperatureValid)
                Set(visual, "Echo_Temp_PV", (float)((tops[0] + (double)tops[1] + tops[2] + tops[3]) / 4));
            Set(visual, "Echo_Humedad_PV", (float)plant.Humidity);
            Set(visual, "Echo_Carga_Real", (float)loads.Sum());
            Set(visual, "Fala_SensorTemp", !temperatureValid);
            Set(visual, "Fala_SensorHum", !enabled || ScenarioFlag(visual, panel, "Test_HumiditySensorFault"));
            bool bus = power.Source is PowerSource.Utility or PowerSource.Generator;
            WriteUps("UPS_TI_",bus,power.Source!=PowerSource.Off,power.Source==PowerSource.Battery,
                power.BatteryPercent,power.ItAutonomyMinutes,power.ItLoadPercent,
                ScenarioFlag(visual,panel,"Test_UPSBatteryFault"),ScenarioFlag(visual,panel,"Test_UPSTIBypass"));
            WriteUps("UPS_Mecanico_",bus,power.MechanicalOutputKw>0,power.MechanicalOnBattery,
                power.MechanicalBatteryPercent,power.MechanicalAutonomyMinutes,power.MechanicalLoadPercent,
                ScenarioFlag(visual,panel,"Test_MechanicalUPSFault"),ScenarioFlag(visual,panel,"Test_UPSMechanicalBypass"));
            Set(visual,"Echo_Generador_en_Marcha",power.GeneratorRequested&&!ScenarioFlag(visual,panel,"Test_GeneratorFault"));
            Set(visual,"Echo_Generador_Disponible",power.GeneratorReady);
            Set(visual,"Echo_Generador_Falla",ScenarioFlag(visual,panel,"Test_GeneratorFault"));
            Set(visual,"Echo_ATS_En_Red",power.Source==PowerSource.Utility);
            Set(visual,"Echo_ATS_En_Generador",power.Source==PowerSource.Generator);
            Set(visual,"Echo_ATS_Falla",ScenarioFlag(visual,panel,"Test_ATSFault"));
            Set(visual,"Echo_ATS_Transferencia_en_Curso",power.TransferInProgress);

            // Keep the last accepted state through disconnects and invalid reads.
            if (enabled && server.State == ConnectedState.Connected
                && !serverControlEnable.DataValue.IsNull && serverControlEnable.DataValue.PeekValue() is bool permission)
            {
                serverControlEnabled = permission;
                if (!permission)
                    Array.Fill(serverMasks, AllServerBits);
                else
                    for (int rack = 0; rack < serverMaskInputs.Length; rack++)
                    {
                        var value = serverMaskInputs[rack].DataValue;
                        if (!value.IsNull && value.PeekValue() is int mask)
                            serverMasks[rack] = mask & AllServerBits;
                    }
            }

            if (server.State != ConnectedState.Connected || command.DataValue.IsNull || !enabled)
            {
                GeneratorStart=false;
                GeneratorStop=false;
                Status = !enabled ? "ECHO I/O PAUSED" : connect.IsFaulted ? "ECHO I/O ERROR: " + connect.Exception!.GetBaseException().Message : "ECHO I/O WAITING FOR PLC";
                return;
            }

            if (server[Program+StartGenerator] is { DataValue.IsNull:false } &&
                server[Program+StopGenerator] is { DataValue.IsNull:false })
            {
                GeneratorStart=Get<bool>(visual,"Echo_"+StartGenerator,false);
                GeneratorStop=Get<bool>(visual,"Echo_"+StopGenerator,false);
            }

            var hz = Get<float>(visual, Command, float.NaN);
            if (!float.IsFinite(hz) || hz < 0 || hz > FullScaleHz)
            {
                Status = "ECHO I/O INVALID VFD COMMAND";
                return;
            }

            Set(visual, "External_HVAC1_PWM", hz * 100 / FullScaleHz);
            Set(visual, "External_HVAC1_Run", hz > 0);
            Set(visual, "External_HVAC2_PWM", 0.0);
            Set(visual, "External_HVAC2_Run", false);
            Set(visual, "External_SupplySP_C", SupplyC);
            sequence = sequence == int.MaxValue || sequence < 0 ? 1 : sequence + 1;
            Set(visual, "External_CommandSeq", sequence);
            Status = $"ECHO NATIVE I/O | PIDE {hz:F2} Hz";
            if (!reportedLive)
            {
                Trace($"ECHO_NATIVE_LIVE {Program}VFD_Cmd={hz:F3}");
                reportedLive = true;
            }

            void WriteUps(string prefix,bool entry,bool exit,bool onBattery,double charge,double autonomy,double load,bool fault,bool bypass)
            {
                Set(visual,"Echo_"+prefix+(prefix=="UPS_TI_"?"Entrada_Ok":"Entrada_OK"),entry);
                Set(visual,"Echo_"+prefix+"Salida_Ok",exit);
                Set(visual,"Echo_"+prefix+"EnBateria",onBattery);
                Set(visual,"Echo_"+prefix+"Bateria_Baja",charge<=20);
                Set(visual,"Echo_"+prefix+"Falla",fault);
                Set(visual,"Echo_"+prefix+"Sobrecarga",load>100);
                Set(visual,"Echo_"+prefix+"Bypass_Activo",bypass&&entry);
                Set(visual,"Echo_"+prefix+"Comunicacion_Ok",enabled);
                Set(visual,"Echo_"+prefix+"Bateria_Porcentaje",(float)charge);
                Set(visual,"Echo_"+prefix+"Minutos_Autonomia",(float)autonomy);
                Set(visual,"Echo_"+prefix+"Salida_Porcentaje",(float)load);
            }
        }

        public void Dispose()
        {
            _ = server.DisconnectAsync(false);
        }
    }
}
