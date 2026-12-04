"""Publish Olympus Emulate3D telemetry through a read-only OPC UA endpoint."""

import argparse
import asyncio
from datetime import datetime, timezone
from ipaddress import IPv4Address
import json
import logging
import math
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
WORK = ROOT / "work" / "optix-opcua"
sys.path.insert(0, str(WORK / "deps"))

from asyncua import Server, ua
from asyncua.common.utils import ServiceError
from asyncua.crypto import uacrypto
from asyncua.crypto.validator import CertificateValidator
from cryptography.hazmat.primitives import hashes

APP_URI = "urn:olympus:emulate3d:opcua"
NAMESPACE = "urn:olympus:emulate3d:telemetry"
UTC = timezone.utc
SAMPLE_TIMEOUT_S = 3
T = ua.VariantType

POWER_TAGS = {
    "Power_IT_Source": T.String,
    "Power_Generator_State": T.String,
    "Power_ATS_Position": T.String,
    "Power_UtilityAvailable": T.Boolean,
    "Power_HVAC_Ready": T.Boolean,
    "Power_UPS_SOC_pct": T.Double,
    "Power_IT_Served_kW": T.Double,
    **{f"R{rack}_Power_W": T.Double for rack in range(1, 5)},
}
THERMAL_TAGS = {
    "SimulationTime_s": T.Double,
    "External_Return_C": T.Double,
    "External_Supply_C": T.Double,
    **{f"R{rack}_{signal}": T.Double for rack in range(1, 5)
       for signal in ("Inlet_C", "Outlet_C", "Supply_m3s")},
    **{f"External_HVAC{hvac}_{signal}": kind for hvac in range(1, 3)
       for signal, kind in (("Running", T.Boolean), ("Speed_pct", T.Double), ("Flow_m3s", T.Double))},
}
STATUS_TAGS = {
    "Mode": T.String,
    "TelemetryAvailable": T.Boolean,
    "ThermalValuesValid": T.Boolean,
    "LastSampleUtc": T.DateTime,
}
TAG_TYPES = {**STATUS_TAGS, **POWER_TAGS, **THERMAL_TAGS}
NATIVE_TAGS = {
    "Weather_Temperature_C": T.Double,
    "Total_Facility_Power_kW": T.Double,
    "PUE": T.Double,
    "DCiE": T.Double,
    **{name: T.Double for name in ("Weather_Humidity_pct", "Envelope_Heat_kW", "Facility_Energy_kWh",
                                   "IT_Energy_kWh", "UPS_TI_Autonomy_min", "UPS_Mechanical_SOC_pct",
                                   "UPS_Mechanical_Autonomy_min")},
    **{f"R{rack}_Load_pct": T.Double for rack in range(1, 5)},
    **{f"R{rack}_Servers_Active": T.Int32 for rack in range(1, 5)},
    **{f"HVAC{unit}_{side}_C": T.Double for unit in range(1, 3) for side in ("Inlet", "Outlet")},
    **{f"R{rack}_Server{unit:02}_{measure}": T.Double for rack in range(1, 5) for unit in range(1, 21)
       for measure in ("Temperature_C", "Power_W", "Heat_To_Air_W")},
}
TAG_TYPES.update(NATIVE_TAGS)
RACK_PROBE_VALID = "Olympus_Rack_Probes_Valid"
RACK_PROBE_TAGS = (
    *(f"R{rack}_Probe_{face}_C" for rack in range(1, 5) for face in ("Front", "Rear", "Top")),
    *(f"RackRow_Probe_{position}_C" for position in ("Left", "Gap_12", "Gap_23", "Gap_34", "Right", "Above")),
)
TAG_TYPES.update({name: T.Double for name in RACK_PROBE_TAGS})
TAG_TYPES[RACK_PROBE_VALID] = T.Boolean
RACK_ZONE_PROBES = {
    "RackZone_Inlet_C": tuple(f"R{rack}_Probe_Front_C" for rack in range(1, 5)),
    "RackZone_Outlet_C": tuple(f"R{rack}_Probe_Rear_C" for rack in range(1, 5)),
}
EQUIPMENT_TAGS = {
    "UPS_TI_Load_pct": T.Double,
    "UPS_Mechanical_Load_pct": T.Double,
    "VFD_Status": T.String,
    "VFD_ActualFrequency_Hz": T.Double,
}
EQUIPMENT_STATE_TAGS = {
    **{f"Rack{rack}_Door_Open": T.Boolean for rack in range(1, 5)},
    "UPS_TI_Backup_Available": T.Boolean,
    "UPS_Mechanical_Backup_Available": T.Boolean,
}
TAG_TYPES.update({name: T.Double for name in RACK_ZONE_PROBES})
TAG_TYPES.update(EQUIPMENT_TAGS)
TAG_TYPES.update(EQUIPMENT_STATE_TAGS)
DEFAULTS = {T.Boolean: False, T.Double: 0., T.String: "--",
            T.DateTime: datetime(1970, 1, 1, tzinfo=UTC), T.Int32: 0}


def read_snapshot(path):
    try:
        raw = json.loads(path.read_text(encoding="utf-8"))
        if raw["version"] not in (1, 2):
            return None
        timestamp = datetime.fromisoformat(raw["utc"])
        age = (datetime.now(UTC) - timestamp).total_seconds()
        if not -1 <= age < SAMPLE_TIMEOUT_S:
            return None
        if type(raw["running"]) is not bool or type(raw["thermalValid"]) is not bool:
            return None
        values = raw["values"]
        for name, kind in {"Mode": T.String, **POWER_TAGS, **THERMAL_TAGS}.items():
            value = values[name]
            valid = {T.String: lambda: isinstance(value, str), T.Boolean: lambda: type(value) is bool,
                     T.Double: lambda: type(value) in (int, float) and math.isfinite(value)}[kind]
            if not valid():
                return None
        equipment_running = raw.get("equipmentRunning", raw["running"])
        if type(equipment_running) is not bool:
            return None
        return timestamp, raw["running"], raw["thermalValid"], values, equipment_running
    except (OSError, KeyError, ValueError, TypeError, OverflowError):
        return None


class Telemetry:
    def __init__(self, nodes):
        self.nodes = nodes
        self.previous = object()
        self.values = {name: DEFAULTS[kind] for name, kind in TAG_TYPES.items()}

    async def update(self, sample):
        key = sample[0] if sample else None
        if key == self.previous:
            return
        self.previous = key
        running = bool(sample and sample[1])
        thermal_valid = bool(running and sample[2])
        if sample:
            self.values["Mode"] = sample[3]["Mode"]
            self.values["LastSampleUtc"] = sample[0]
            for name in POWER_TAGS:
                self.values[name] = sample[3][name]
            if thermal_valid:
                for name in THERMAL_TAGS:
                    self.values[name] = sample[3][name]
        self.values.update(TelemetryAvailable=running, ThermalValuesValid=thermal_valid)
        native_values = {}
        if thermal_valid:
            for name, kind in NATIVE_TAGS.items():
                value = sample[3].get(name)
                if kind == T.Int32 and type(value) is int and -(2**31) <= value < 2**31:
                    native_values[name] = value
                elif kind == T.Double and type(value) in (int, float) and math.isfinite(value):
                    native_values[name] = value
        self.values.update(native_values)
        probe_values = {}
        if thermal_valid and sample[3].get(RACK_PROBE_VALID) is True:
            probe_values = {name: sample[3].get(name) for name in RACK_PROBE_TAGS}
            if any(type(value) not in (int, float) or not math.isfinite(value)
                   for value in probe_values.values()):
                probe_values = {}
        self.values.update(probe_values)
        self.values[RACK_PROBE_VALID] = bool(probe_values)
        additions = {}
        if probe_values:
            for name, sources in RACK_ZONE_PROBES.items():
                additions[name] = math.fsum(probe_values[source] for source in sources) / len(sources)
        if running:
            for name, kind in EQUIPMENT_TAGS.items():
                value = sample[3].get(name)
                if kind == T.Double and type(value) in (int, float) and math.isfinite(value):
                    additions[name] = value
                elif kind == T.String and value in ("STOPPED", "RUNNING", "FAULT"):
                    additions[name] = value
        self.values.update(additions)
        equipment_running = bool(sample and sample[4])
        equipment_states = {}
        if equipment_running:
            equipment_states = {name: sample[3][name] for name in EQUIPMENT_STATE_TAGS
                                if type(sample[3].get(name)) is bool}
        self.values.update(equipment_states)
        for name, kind in TAG_TYPES.items():
            status = ua.StatusCodes.Good
            if name in POWER_TAGS and not running or name in THERMAL_TAGS and not thermal_valid:
                status = ua.StatusCodes.BadNoCommunication
            if ((name in NATIVE_TAGS and name not in native_values)
                    or (name in RACK_PROBE_TAGS and name not in probe_values)):
                status = ua.StatusCodes.BadNoData if running and thermal_valid else ua.StatusCodes.BadNoCommunication
            if (name in RACK_ZONE_PROBES or name in EQUIPMENT_TAGS) and name not in additions:
                status = ua.StatusCodes.BadNoData if running else ua.StatusCodes.BadNoCommunication
            if name in EQUIPMENT_STATE_TAGS and name not in equipment_states:
                status = ua.StatusCodes.BadNoData if equipment_running else ua.StatusCodes.BadNoCommunication
            value = float(self.values[name]) if kind == T.Double else self.values[name]
            await self.nodes[name].write_value(ua.DataValue(
                ua.Variant(value, kind), ua.StatusCode(status), SourceTimestamp=key))


async def start_server(args):
    server = Server()
    await server.init()
    await server.set_application_uri(APP_URI)
    server.set_server_name("Olympus Emulate3D Telemetry")
    server.set_endpoint(f"opc.tcp://{args.address}:{args.port}/Olympus")
    server.set_identity_tokens([ua.AnonymousIdentityToken])
    if args.certificate:
        await server.load_certificate(args.certificate)
        await server.load_private_key(args.private_key)
        validator = CertificateValidator()

        async def check_client(certificate, description):
            folder = args.trusted_client
            candidates = [p for p in folder.iterdir() if p.suffix.lower() in (".der", ".pem", ".cer")] \
                if folder.is_dir() else [folder]
            for candidate in candidates:
                try:
                    trusted = await uacrypto.load_certificate(candidate)
                except (ValueError, OSError):
                    continue
                if certificate.fingerprint(hashes.SHA256()) == trusted.fingerprint(hashes.SHA256()):
                    await validator.validate(certificate, description)
                    return
            raise ServiceError(ua.StatusCodes.BadCertificateUntrusted)

        server.set_certificate_validator(check_client)
        server.set_security_policy([ua.SecurityPolicyType.Basic256Sha256_SignAndEncrypt])
    else:
        server.set_security_policy([ua.SecurityPolicyType.NoSecurity])
    ns = await server.register_namespace(NAMESPACE)
    room = await server.nodes.objects.add_object(ua.NodeId("Olympus", ns), ua.QualifiedName("Olympus", ns))
    nodes = {}
    for name, kind in TAG_TYPES.items():
        nodes[name] = await room.add_variable(ua.NodeId(name, ns), ua.QualifiedName(name, ns),
                                              DEFAULTS[kind], varianttype=kind)
    telemetry = Telemetry(nodes)
    await telemetry.update(read_snapshot(args.snapshot))
    async with server:
        print(f"READY opc.tcp://{args.address}:{args.port}/Olympus", flush=True)
        while True:
            await telemetry.update(read_snapshot(args.snapshot))
            await asyncio.sleep(.2)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--address", type=IPv4Address, default=IPv4Address("127.0.0.1"))
    parser.add_argument("--port", type=int, default=4842)
    parser.add_argument("--snapshot", type=Path, default=WORK / "telemetry.json")
    parser.add_argument("--certificate", type=Path)
    parser.add_argument("--private-key", type=Path)
    parser.add_argument("--trusted-client", type=Path)
    args = parser.parse_args()
    credentials = [args.certificate, args.private_key, args.trusted_client]
    if not 1 <= args.port <= 65535 or args.address.is_unspecified:
        parser.error("Use a specific IPv4 address and a port in 1..65535")
    if any(credentials) and not all(credentials) or not args.address.is_loopback and not all(credentials):
        parser.error("Provide server certificate, private key, and trusted Optix client certificate")
    logging.basicConfig(level=logging.WARNING)
    try:
        asyncio.run(start_server(args))
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
