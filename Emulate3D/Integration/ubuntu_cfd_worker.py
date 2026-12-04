#!/usr/bin/env python3
"""Live, synchronous OpenFOAM floor service. No prerecorded field playback.

Each step runs incompressible RANS + passive temperature transport on an
isolated copy of the existing 51,840-cell plenum. Simulation time is explicit;
wall-clock real-time performance is not assumed. CPU thermal states live in
MATLAB, not in this floor-only CFD domain.
"""
import argparse
import json
import math
import re
import shutil
import socketserver
import subprocess
import time
from pathlib import Path

ROOT = Path('/home/cfduser/OpenFOAM/cfduser-14/run')
SOURCE = ROOT / 'ProjectOlympus_CRAC_RaisedFloor_Step_V2_20260908'
CASE = ROOT / 'ProjectOlympus_CRAC_LIVE_20260908'
HEADER = 'FoamFile { format ascii; class dictionary; object controlDict; }\n'
IDENTITY = 'ProjectOlympus.Ubuntu.OpenFOAM14'
# Six spatial samples per displayed zone. These are observations of the solved
# fields, not prescribed velocities or a heat-map animation.
FLOOR_POINTS = [(round((i + .5) / 3, 9), round(-.9 + (j + .5) * .45, 9), .30)
                for j in range(4) for i in range(18)]


def prepare_floor_probes():
    functions_path = CASE / 'system/functions'
    existing = functions_path.read_text()
    if '#include "olympusFloorMap"' not in existing:
        functions_path.write_text(existing + '\n#include "olympusFloorMap"\n')
    points = '\n'.join('(%g %g %g)' % p for p in FLOOR_POINTS)
    (CASE / 'system/olympusFloorMap').write_text('''olympusFloorMap
{
 type probes; libs ("libsampling.so");
 fields (U T); interpolationScheme cellPoint;
 writeControl timeStep; writeInterval 1;
 probeLocations
 (
''' + points + '\n );\n}\n')


def probe_values(field, end, components):
    """Read only a matching physical time; missing/nonfinite probes fail closed."""
    found = None
    for path in (CASE / 'postProcessing/olympusFloorMap').glob('*/' + field):
        with path.open() as data:
            for line in data:
                if not line.strip() or line.lstrip().startswith('#'):
                    continue
                values = [float(x) for x in line.replace('(', ' ').replace(')', ' ').split()]
                if abs(values[0] - end) < 1e-6:
                    found = values[1:]
    if found is None or len(found) != len(FLOOR_POINTS) * components:
        raise RuntimeError(f'Missing CFD floor-map {field} samples at time {end}')
    if not all(math.isfinite(x) and abs(x) < 1e10 for x in found):
        raise RuntimeError(f'Invalid/outside-mesh CFD floor-map {field} probe')
    return found


def floor_samples(end):
    velocities = probe_values('U', end, 3)
    temperatures = probe_values('T', end, 1)
    return [list(p) + velocities[3*i:3*i+3] + [temperatures[i]]
            for i, p in enumerate(FLOOR_POINTS)]


def bounded(u, key, low, high):
    value = float(u[key])
    if not math.isfinite(value) or not low <= value <= high:
        raise ValueError(f'{key} must be finite in [{low}, {high}]')
    return value


def field_boundary(path, text):
    # Binary internalField is preserved byte-for-byte; only ASCII patch data
    # at the end of this known generated field is replaced.
    raw = path.read_bytes()
    pos = raw.rfind(b'boundaryField')
    if pos < 0:
        raise ValueError(f'Missing boundaryField: {path}')
    path.write_bytes(raw[:pos] + ('boundaryField\n{\n' + text + '\n}\n').encode())


def setup():
    if (CASE / 'olympus_live.json').exists():
        return
    if CASE.exists():
        raise RuntimeError(f'Incomplete live case exists: {CASE}; inspect before replacing')
    CASE.mkdir()
    for folder in ('system', 'constant'):
        shutil.copytree(SOURCE / folder, CASE / folder)
    shutil.copytree(SOURCE / '25', CASE / '0')
    # Start with the converged velocity field and uniform 22 C air.
    (CASE / '0/T').write_text('''FoamFile { format ascii; class volScalarField; object T; }
dimensions [0 0 0 1 0 0 0];
internalField uniform 22;
boundaryField {
cracInlet { type fixedValue; value uniform 22; }
supplyGrille { type zeroGradient; }
floorWalls { type zeroGradient; }
plenumWalls { type zeroGradient; }
}
''')
    functions = (CASE / 'system/functions').read_text()
    functions = functions.replace('grilleTracer', 'grilleTemperature')
    # phi is face volume flux: flux weighting gives transported temperature.
    functions = functions.replace('operation areaAverage; fields (T);',
                                  'operation average; weightField phi; fields (T);')
    (CASE / 'system/functions').write_text(functions)
    (CASE / 'Olympus_LIVE.foam').touch()
    (CASE / 'olympus_live.json').write_text(json.dumps({'service': IDENTITY, 'source': str(SOURCE)}))


def latest_time():
    return max((p for p in CASE.iterdir() if p.is_dir() and re.fullmatch(r'\d+(?:\.\d+)?', p.name)),
               key=lambda p: float(p.name))


def output_value(name, end):
    rows = []
    for path in (CASE / 'postProcessing' / name).glob('*/*.dat'):
        for line in path.read_text().splitlines():
            if line.strip() and not line.lstrip().startswith('#'):
                parts = line.split()
                try:
                    rows.append((float(parts[0]), float(parts[1])))
                except (ValueError, IndexError):
                    pass
    if not rows:
        raise RuntimeError(f'No CFD output: {name}')
    stamp, value = max(rows)
    if abs(stamp - end) > 1e-5 or not math.isfinite(value):
        raise RuntimeError(f'Stale/nonfinite CFD output: {name} time={stamp}, expected={end}')
    return value


class Plant:
    def __init__(self):
        setup()
        self.last_key = None
        self.last_result = None

    def handle(self, u):
        if u.get('Command') == 'ping':
            return {'Service': IDENTITY, 'DataValid': True, 'Case': str(CASE),
                    'CFD_time_s': float(latest_time().name),
                    'ProjectRoot': str(Path(__file__).resolve().parent.parent),
                    'CalibrationVersion': 'V9_20260928'}
        if u.get('Command') == 'telemetry':
            # Return path: MATLAB's rack/CPU states are available in Ubuntu.
            (CASE / 'matlab_latest.json').write_text(json.dumps(u, indent=2, allow_nan=False))
            return {'Service': IDENTITY, 'DataValid': True, 'OutputSequence': u['OutputSequence']}
        dt = bounded(u, 'dt_s', .05, 10)
        pwm = bounded(u, 'CRAC_PWM_cmd_pct', 0, 100)
        cap = bounded(u, 'CRAC_capacity_fraction', 0, 1)
        temp = bounded(u, 'CRAC_supply_temp_C', 0, 50)
        seq = int(u['InputSequence'])
        # An exact retry must not advance the CFD twice after a lost reply.
        key = json.dumps(u, sort_keys=True)
        if key == self.last_key:
            return self.last_result
        current = latest_time()
        start = float(current.name)
        end = round(start + dt, 6)
        steps = math.ceil(dt / .02)
        # Restart write scheduling from zero while preserving all fields.
        # Copied OpenFOAM timeIndex otherwise offsets writeInterval and may
        # leave the last saved field earlier than the reported result.
        time_meta = current / 'uniform/time'
        if time_meta.exists():
            text = time_meta.read_text()
            text = re.sub(r'\bindex\s+\d+;', 'index 0;', text)
            time_meta.write_text(text)
        velocity = .948957 * pwm / 100 * cap
        prepare_floor_probes()
        field_boundary(current / 'U', f'''
cracInlet {{ type fixedValue; value uniform ({velocity:.12g} 0 0); }}
supplyGrille {{ type pressureInletOutletVelocity; value uniform (0 0 0); }}
floorWalls {{ type noSlip; }}
plenumWalls {{ type noSlip; }}''')
        field_boundary(current / 'T', f'''
cracInlet {{ type fixedValue; value uniform {temp:.12g}; }}
supplyGrille {{ type zeroGradient; }}
floorWalls {{ type zeroGradient; }}
plenumWalls {{ type zeroGradient; }}''')
        (CASE / 'system/controlDict').write_text(HEADER + f'''
solver incompressibleFluid;
startFrom latestTime; stopAt endTime; endTime {end};
deltaT {dt / steps:.14g}; adjustTimeStep no;
writeControl timeStep; writeInterval {steps};
purgeWrite 4; writeFormat binary; writePrecision 9;
writeCompression off; timeFormat general; timePrecision 9;
runTimeModifiable false;
''')
        began = time.monotonic()
        with (CASE / 'live_solver.log').open('w') as log:
            run = subprocess.run(['bash', '-lc',
                                  f'source /opt/openfoam14/etc/bashrc >/dev/null 2>&1 && foamRun -case {CASE}'],
                                 stdout=log, stderr=subprocess.STDOUT, timeout=180)
        if run.returncode:
            raise RuntimeError(f'OpenFOAM failed ({run.returncode}); see {CASE}/live_solver.log')
        if abs(float(latest_time().name) - end) > 1e-6:
            raise RuntimeError('CFD final field was not saved; refusing a time-inconsistent result')
        qout = output_value('grilleFlow', end)
        qin = output_value('inletFlow', end)
        tout = output_value('grilleTemperature', end) if qout > 1e-8 else temp
        mismatch = abs(qout + qin) / max(abs(qout), abs(qin), 1e-6)
        if mismatch > .01 or not -1e-8 <= qout <= 1.2:
            raise RuntimeError(f'CFD continuity/flow check failed: mismatch={mismatch}, Q={qout}')
        result = {'Service': IDENTITY, 'DataValid': True, 'OutputSequence': seq,
                  'CFD_time_s': end, 'CRAC_flow_m3_s': max(0, qout),
                  'Floor_supply_temp_C': tout, 'MassMismatch_fraction': mismatch,
                  'SolverWallTime_s': time.monotonic() - began,
                  'FloorSamples': floor_samples(end),
                  'FloorSampleColumns': ['x_m', 'y_m', 'z_m', 'Ux_m_s', 'Uy_m_s', 'Uz_m_s', 'Temperature_C'],
                  'FloorMapCFDTime_s': end,
                  'FloorMapSource': 'OpenFOAM U,T probes; cellPoint interpolation; z=0.30 m',
                  'Physics': 'incompressible RANS kOmegaSST; passive temperature; prescribed inlet flow'}
        self.last_key, self.last_result = key, result
        (CASE / 'latest.json').write_text(json.dumps(result, indent=2))
        with (CASE / 'transactions.jsonl').open('a') as log:
            log.write(json.dumps({'request': u, 'response': result}) + '\n')
        return result


class Handler(socketserver.StreamRequestHandler):
    def handle(self):
        self.request.settimeout(190)
        line = self.rfile.readline(65537)
        try:
            if not line.endswith(b'\n') or len(line) > 65536:
                raise ValueError('Invalid JSON line')
            result = self.server.plant.handle(json.loads(line))
        except Exception as err:
            result = {'Service': IDENTITY, 'DataValid': False, 'FaultMessage': str(err)}
        self.wfile.write((json.dumps(result, allow_nan=False) + '\n').encode())


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--port', type=int, default=55000)
    args = parser.parse_args()
    class Server(socketserver.TCPServer):
        allow_reuse_address = True
    with Server(('127.0.0.1', args.port), Handler) as server:
        server.plant = Plant()
        print(f'{IDENTITY} listening on {args.port}', flush=True)
        server.serve_forever()
