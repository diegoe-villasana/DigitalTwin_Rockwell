"""
Servidor OPC UA de la DMZ para el DataCenter 4.0  (version con prediccion)

Corre en la laptop con Wazuh (192.168.30.2), en el MISMO puerto 5000 que usaba
Flask, asi que las reglas de firewall que ya existen siguen sirviendo.
Optix (192.168.20.20) se conecta como cliente OPC UA a  opc.tcp://192.168.30.2:5000

INSTALACION:
  1. Copia este archivo a la carpeta del proyecto, la que contiene la carpeta
     'simulation/' (o cambia RAIZ_PROYECTO mas abajo).
  2. pip install asyncua numpy pandas
  3. python servicio_opcua.py

NODOS
  Objects/Clima  (salidas, Optix las lee)
    Temp_Exterior  Double   C, de Open-Meteo
    Humedad        Double   %
    Clima_OK       Boolean  False = dato viejo o de respaldo
    Edad_seg       Double   segundos desde la ultima consulta exitosa

  Objects/IA  (entradas: Optix las ESCRIBE)
    Elapsed_s            Double   reloj de la simulacion en s (0..86399). -1 = usar la hora real
    Room_Inlet_C         Double   temperatura del pasillo frio / entrada de racks, en C
    Modo_Anticipatorio   Boolean  True = politica anticipatoria, False = solo retroalimentacion
  Objects/IA  (salidas: Optix las lee)
    Forecast_IT_kW_15min        Double  carga IT programada prevista en t+15 min
    Prevision_Rack1..4_kW       Double  prevision por rack
    Forecast_IT_pct_15min       Double  % de la capacidad total (4 racks) prevista en t+15 min
    Prevision_Rack1..4_pct      Double  % de la capacidad de cada rack prevista en t+15 min
    Participacion_Rack1..4_pct  Double  % del total que aporta cada rack (los 4 suman 100)
    CRAC_Setpoint_Anticipativo  Double  setpoint de retorno anticipativo (C)
    SP_IA                       Double  setpoint de suministro recomendado (C)
    Fan_Request_pct             Double  solicitud de ventilacion recomendada (%)

La logica es la de simulation/generate_operational_timeseries.py (simulated_day,
rama anticipatoria), evaluada para UN instante en lugar de simular el dia.
"""
import asyncio
import json
import logging
import sys
import time
import urllib.request
from pathlib import Path

import numpy as np
from asyncua import Server, ua

# Carpeta que CONTIENE a 'simulation/'. Por defecto, la carpeta de este archivo.
RAIZ_PROYECTO = Path(__file__).resolve().parent
sys.path.insert(0, str(RAIZ_PROYECTO))
from simulation.generate_operational_timeseries import scenario_loads  # noqa: E402

PUERTO = 5000
PERIODO_CLIMA_SEG = 30     # cada cuanto se consulta Open-Meteo
PERIODO_IA_SEG = 1.0       # cada cuanto se recalcula la prediccion
TIMEOUT_SEG = 5
TEMP_RESPALDO = 25.0       # se usa solo si nunca se pudo consultar el clima

RACK_CAPACIDAD_KW = 25.0   # AJUSTA: capacidad maxima de cada rack en kW (base del 100 %)

HORIZON_S = 900            # misma ventana de prevision que simulated_day
DIA_S = 86400

LAT, LON = 25.67, -100.31  # Monterrey
URL_CLIMA = (
    "https://api.open-meteo.com/v1/forecast"
    f"?latitude={LAT}&longitude={LON}"
    "&current=temperature_2m,relative_humidity_2m"
)

log = logging.getLogger("opcua-dmz")


def consultar_open_meteo():
    with urllib.request.urlopen(URL_CLIMA, timeout=TIMEOUT_SEG) as r:
        actual = json.load(r)["current"]
    return float(actual["temperature_2m"]), float(actual["relative_humidity_2m"])


def predecir(elapsed_s, exterior_c, room_inlet_c, anticipatorio=True):
    """Misma logica que simulated_day, evaluada en un solo instante.

    forecast_load       = carga programada en t+900 (no ve trabajos sorpresa)
    predicted_return_sp = 35 - .035*max(forecast-50,0) - .015*max(exterior-32,0), en [33.5, 35]
    politica base       = retroalimentacion sobre la temperatura interior
    anticipatoria       = base + correccion por prevision de carga y clima
    """
    t = int(elapsed_s) % DIA_S
    rack_ext, scheduled = scenario_loads(np.array([t + HORIZON_S], dtype=np.int32))
    forecast_total = float(scheduled[0])
    pesos = rack_ext[0] / rack_ext[0].sum()
    prevision_racks = forecast_total * pesos

    predicted_return_sp = float(np.clip(
        35 - .035 * max(forecast_total - 50, 0) - .015 * max(exterior_c - 32, 0), 33.5, 35))

    error = room_inlet_c - 22.0
    supply_sp = float(np.clip(22.0 - .30 * error, 20.5, 22.5))
    fan = float(np.clip(62.0 + 2.0 * error, 58, 96))
    if anticipatorio:
        supply_sp = float(np.clip(supply_sp - .45 * (35 - predicted_return_sp), 19.5, 22.5))
        fan = float(np.clip(fan + .52 * (forecast_total - 35), 58, 96))

    return {
        "forecast_total": forecast_total,
        "prevision_racks": [float(x) for x in prevision_racks],
        "forecast_total_pct": forecast_total / (4 * RACK_CAPACIDAD_KW) * 100,
        "prevision_racks_pct": [float(x) / RACK_CAPACIDAD_KW * 100 for x in prevision_racks],
        "participacion_racks_pct": [float(p) * 100 for p in pesos],
        "predicted_return_sp": predicted_return_sp,
        "supply_sp": supply_sp,
        "fan_request": fan,
    }


def segundos_del_dia_real():
    lt = time.localtime()
    return lt.tm_hour * 3600 + lt.tm_min * 60 + lt.tm_sec


async def tarea_clima(estado):
    """Consulta Open-Meteo en segundo plano y guarda el ultimo dato bueno."""
    while True:
        try:
            temp, hum = await asyncio.to_thread(consultar_open_meteo)
            estado.update(temp=temp, hum=hum, ok=True, t_ok=time.time())
        except Exception as e:  # sin internet, API caida, etc.
            log.warning("Open-Meteo fallo: %s", e)
            estado["ok"] = False  # se conserva el ultimo dato
        await asyncio.sleep(PERIODO_CLIMA_SEG)


async def main():
    server = Server()
    await server.init()
    server.set_endpoint(f"opc.tcp://0.0.0.0:{PUERTO}")
    server.set_server_name("DataCenter 4.0 - DMZ")
    # Laboratorio: sin cifrado y acceso anonimo. Para produccion usar certificados.
    server.set_security_policy([ua.SecurityPolicyType.NoSecurity])
    idx = await server.register_namespace("urn:datacenter40:dmz")

    clima = await server.nodes.objects.add_object(idx, "Clima")
    n_temp = await clima.add_variable(idx, "Temp_Exterior", TEMP_RESPALDO)
    n_hum = await clima.add_variable(idx, "Humedad", 0.0)
    n_ok = await clima.add_variable(idx, "Clima_OK", False)
    n_edad = await clima.add_variable(idx, "Edad_seg", -1.0)

    ia = await server.nodes.objects.add_object(idx, "IA")
    # Entradas (las escribe Optix)
    n_elapsed = await ia.add_variable(idx, "Elapsed_s", -1.0)
    n_room = await ia.add_variable(idx, "Room_Inlet_C", 22.0)
    n_modo = await ia.add_variable(idx, "Modo_Anticipatorio", True)
    for n in (n_elapsed, n_room, n_modo):
        await n.set_writable()
    # Salidas (las lee Optix)
    n_fc = await ia.add_variable(idx, "Forecast_IT_kW_15min", 0.0)
    n_racks = [await ia.add_variable(idx, f"Prevision_Rack{i}_kW", 0.0) for i in range(1, 5)]
    n_fc_pct = await ia.add_variable(idx, "Forecast_IT_pct_15min", 0.0)
    n_racks_pct = [await ia.add_variable(idx, f"Prevision_Rack{i}_pct", 0.0) for i in range(1, 5)]
    n_part_pct = [await ia.add_variable(idx, f"Participacion_Rack{i}_pct", 0.0) for i in range(1, 5)]
    n_ret = await ia.add_variable(idx, "CRAC_Setpoint_Anticipativo", 35.0)
    n_sp = await ia.add_variable(idx, "SP_IA", 22.0)
    n_fan = await ia.add_variable(idx, "Fan_Request_pct", 62.0)

    estado = {"temp": TEMP_RESPALDO, "hum": 0.0, "ok": False, "t_ok": None}

    async with server:
        log.info("Servidor OPC UA en opc.tcp://0.0.0.0:%s", PUERTO)
        asyncio.create_task(tarea_clima(estado))
        while True:
            # Clima
            await n_temp.write_value(float(estado["temp"]))
            await n_hum.write_value(float(estado["hum"]))
            await n_ok.write_value(bool(estado["ok"]))
            if estado["t_ok"] is not None:
                await n_edad.write_value(round(time.time() - estado["t_ok"], 1))

            # Prediccion con las entradas actuales
            try:
                elapsed = float(await n_elapsed.read_value())
                if elapsed < 0:
                    elapsed = segundos_del_dia_real()
                room = float(await n_room.read_value())
                modo = bool(await n_modo.read_value())
                r = predecir(elapsed, float(estado["temp"]), room, modo)
                await n_fc.write_value(r["forecast_total"])
                for n, v in zip(n_racks, r["prevision_racks"]):
                    await n.write_value(v)
                await n_fc_pct.write_value(r["forecast_total_pct"])
                for n, v in zip(n_racks_pct, r["prevision_racks_pct"]):
                    await n.write_value(v)
                for n, v in zip(n_part_pct, r["participacion_racks_pct"]):
                    await n.write_value(v)
                await n_ret.write_value(r["predicted_return_sp"])
                await n_sp.write_value(r["supply_sp"])
                await n_fan.write_value(r["fan_request"])
            except Exception as e:
                log.warning("Fallo la prediccion: %s", e)

            await asyncio.sleep(PERIODO_IA_SEG)


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO)
    asyncio.run(main())