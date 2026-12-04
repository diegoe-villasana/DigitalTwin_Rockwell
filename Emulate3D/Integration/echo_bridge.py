"""Emulate plant measurements -> virtual Echo; actual PIDE output -> Emulate.

Started by the native component on Play. No PLC logic or control outputs written.
Atomic, session-local files isolate restarts. Every command follows a successful
measurement write, readback, controller RUN check, and output read.
"""
import csv
import json
import math
import os
from pathlib import Path
import sys
import time

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'integration/vendor'))
from pycomm3 import LogixDriver

P = 'Program:Prog_Termico.'
OPTIONAL_MEASUREMENTS = (
    ('Equipo_CRAC.CRAC_Temp_Retorno', lambda m: m['return_c']),
    ('Equipo_CRAC.CRAC_Temp_Sum', lambda m: m['supply_c']),
    ('Equipo_CRAC.CRAC_Status', lambda m: m['fan_pct'] > 1),
    ('VDF_PowerFlex755.VFD_Status', lambda m: m['fan_pct'] > 1),
    ('VDF_PowerFlex755.VFD_Ready', lambda m: not m['hvac_fault']),
    ('VDF_PowerFlex755.VFD_Error', lambda m: m['hvac_fault']),
) + tuple(
    (f'DataCenter_Racks[{rack}].RACK_{member}', value_for(rack))
    for rack in range(4)
    for member, value_for in (
        ('Carga_kW', lambda r: lambda m: m['loads_kw'][r]),
        ('Alarma_Humo', lambda r: lambda m: m['smoke']),
    )
)


def optional_bindings(catalog):
    active, unavailable = [], []
    for name, value in OPTIONAL_MEASUREMENTS:
        parent, member = name.split('.', 1)
        base, bracket, index = parent.rstrip(']').partition('[')
        for scope in ('', P):
            tag = catalog.get(scope + base, {})
            if tag.get('external_access') != 'Read/Write':
                continue
            if bracket and (not tag.get('dimensions') or tag['dimensions'][0] <= int(index)):
                continue
            structure = tag.get('data_type')
            if isinstance(structure, dict) and member in structure.get('attributes', []):
                active.append((scope + name, value))
                break
        else:
            unavailable.append(name)
    return active, unavailable


def atomic(path, obj):
    tmp = path.with_suffix('.tmp')
    tmp.write_text(json.dumps(obj, allow_nan=False, default=str), encoding='utf-8')
    for attempt in range(20):
        try:
            os.replace(tmp, path)
            return
        except PermissionError:
            if attempt == 19:
                raise
            time.sleep(.01)


def checked(results):
    if not isinstance(results, list):
        results = [results]
    errors = [f'{x.tag}: {x.error}' for x in results if x.error]
    if errors:
        raise RuntimeError('; '.join(errors))
    return {x.tag: x.value for x in results}


def run(session):
    cfg = json.loads((ROOT / 'integration/echo_live.json').read_text())
    request, reply = session / 'measurements.json', session / 'commands.json'
    fields = ['utc', 'seq', 'plant_s', 'pv_c', 'readback_c', 'rh', 'load_kw',
              'sp_c', 'cv_pct', 'command_hz', 'fan_pct', 'flow_m3s', 'inlet_c', 'return_c']
    samples = session / 'samples.csv'
    header = not samples.exists() or samples.stat().st_size == 0
    with samples.open('a', newline='', encoding='utf-8') as stream:
        writer = csv.DictWriter(stream, fields)
        if header:
            writer.writeheader()
        seq = 0
        started = time.time()
        while time.time() - started < 10 and not request.exists():
            time.sleep(.05)
        with LogixDriver(cfg['endpoint']) as plc:
            identity = plc.get_plc_info()
            identity['name'] = plc.get_plc_name()
            if identity['serial'].lower() != cfg['expected_serial'].lower() or identity['name'] != cfg['expected_name']:
                raise RuntimeError('Controller identity mismatch; refusing measurements')
            atomic(session / 'identity.json', identity)
            plc.get_tag_list(program='*')
            optional, unavailable = optional_bindings(plc.tags)
            atomic(session / 'bindings.json', {'optional_active': [name for name, _ in optional],
                                               'optional_unavailable': unavailable})
            # A zero SP is outside the actual PIDE 18..30 C limits. Initialize
            # it once, record its old value, and thereafter leave HMI ownership.
            sp = checked(plc.read(P + 'Temp_SP'))[P + 'Temp_SP']
            if not 18 <= sp <= 30:
                atomic(session / 'setpoint_initialization.json', {'before': sp, 'after': cfg['initialize_invalid_setpoint_c']})
                checked(plc.write((P + 'Temp_SP', cfg['initialize_invalid_setpoint_c'])))
            try:
                while True:
                    before = time.monotonic()
                    if (session / 'stop').exists():
                        break
                    if not request.exists() or time.time() - request.stat().st_mtime > 2:
                        break
                    m = json.loads(request.read_text(encoding='utf-8'))
                    if m['seq'] == seq:
                        time.sleep(.05)
                        continue
                    info = plc.get_plc_info()
                    if 'RUN' not in info['keyswitch']:
                        raise RuntimeError('Echo is not in RUN; command lease withheld')
                    pv = m['return_c'] if cfg['temperature_source'] == 'return' else m['inlet_c']
                    values = [(P+'Temp_PV', pv), (P+'Humedad_PV', m['rh']),
                              (P+'Falla_SensorTemp', m['temp_fault']),
                              (P+'Falla_SensorHum', m['humidity_fault']),
                              (P+'Carga_Real', sum(m['loads_kw'])),
                              (P+'Alimentacion_Principal', m['mains'])]
                    values.extend((name, value(m)) for name, value in optional)
                    checked(plc.write(*values))
                    tags = [P+'Temp_PV', P+'Humedad_PV', P+'Carga_Real', P+'Temp_SP', P+'PIDE_01.CV',
                            P+'PIDE_01.CVEUMax', P+'PIDE_01.CVEUMin', cfg['command_tag']]
                    result = checked(plc.read(*tags))
                    if abs(result[P+'PIDE_01.CVEUMax']-cfg['full_scale_hz'])>.001 or abs(result[P+'PIDE_01.CVEUMin'])>.001:
                        raise RuntimeError('PIDE engineering-unit scale changed; update and recommission the adapter')
                    for name, expected in ((P+'Temp_PV', pv), (P+'Humedad_PV', m['rh']),
                                           (P+'Carga_Real', sum(m['loads_kw']))):
                        if not math.isclose(result[name], expected, rel_tol=0, abs_tol=.002):
                            raise RuntimeError(f'Measurement readback mismatch: {name}')
                    hz = result[cfg['command_tag']]
                    if not math.isfinite(hz) or not 0 <= hz <= cfg['full_scale_hz'] + .001:
                        raise RuntimeError(f'Invalid actual PLC command: {hz}')
                    seq = m['seq']
                    pwm = min(100., hz / cfg['full_scale_hz'] * 100)
                    atomic(reply, {'seq': seq, 'request_seq': seq, 'hz': hz, 'pwm': pwm,
                                  'run': hz > .001, 'supply_c': cfg['supply_temperature_c'], 'utc': time.time()})
                    (session / 'error.json').unlink(missing_ok=True)
                    writer.writerow(dict(zip(fields, [time.time(), seq, m['plant_s'], pv,
                        result[P+'Temp_PV'], result[P+'Humedad_PV'], result[P+'Carga_Real'], result[P+'Temp_SP'],
                        result[P+'PIDE_01.CV'], hz, m['fan_pct'], m['flow_m3s'], m['inlet_c'], m['return_c']])))
                    stream.flush()
                    time.sleep(max(0, cfg['period_s'] - (time.monotonic() - before)))
            finally:
                # The existing program has sensor-fault inputs, but no separate
                # communications-quality tag. Mark these measurements unavailable.
                try:
                    checked(plc.write((P+'Falla_SensorTemp', True), (P+'Falla_SensorHum', True)))
                except Exception:
                    pass


if __name__ == '__main__':
    session = Path(sys.argv[1])
    while not (session / 'stop').exists():
        request = session / 'measurements.json'
        if request.exists() and time.time() - request.stat().st_mtime > 300:
            break
        if not request.exists() or time.time() - request.stat().st_mtime > 2:
            time.sleep(.1)
            continue
        try:
            run(session)
        except Exception as exc:
            atomic(session / 'error.json', {'utc': time.time(), 'error': str(exc)})
            time.sleep(1)
