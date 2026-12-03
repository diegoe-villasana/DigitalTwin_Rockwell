"""
Servicio de la DMZ para el DataCenter 4.0
Corre en la laptop con Wazuh (192.168.30.2). La HMI (192.168.20.20) le pregunta
a este servicio; la HMI nunca sale a internet.

Endpoints:
  GET  /health   -> estado del servicio
  GET  /clima    -> temperatura exterior (Open-Meteo, con cache y respaldo)
  POST /predict  -> hueco para el modelo de IA (ahora devuelve un valor fijo)
"""
import json
import time
import urllib.request

from flask import Flask, jsonify, request

# Monterrey. Cambia las coordenadas si hace falta.
LAT, LON = 25.67, -100.31
URL_CLIMA = (
    "https://api.open-meteo.com/v1/forecast"
    f"?latitude={LAT}&longitude={LON}"
    "&current=temperature_2m,relative_humidity_2m"
)
CACHE_SEG = 60          # no consultar a Open-Meteo mas de una vez por minuto
TIMEOUT_SEG = 5
TEMP_RESPALDO = 25.0    # se usa solo si nunca se pudo consultar

# Limites de seguridad del setpoint (el PLC debe validarlos tambien)
SP_MIN, SP_MAX = 20.0, 26.0

app = Flask(__name__)
_cache = {"t": 0.0, "t_ok": 0.0, "temp": None, "hum": None, "ok": False}


def consultar_open_meteo():
    with urllib.request.urlopen(URL_CLIMA, timeout=TIMEOUT_SEG) as r:
        actual = json.load(r)["current"]
    return float(actual["temperature_2m"]), float(actual["relative_humidity_2m"])


@app.get("/health")
def health():
    return jsonify(status="ok")


@app.get("/clima")
def clima():
    ahora = time.time()
    if ahora - _cache["t"] >= CACHE_SEG:
        try:
            temp, hum = consultar_open_meteo()
            _cache.update(t=ahora, t_ok=ahora, temp=temp, hum=hum, ok=True)
        except Exception as e:  # sin internet, API caida, etc.
            _cache.update(t=ahora, ok=False)
            app.logger.warning("Open-Meteo fallo: %s", e)
    temp = _cache["temp"] if _cache["temp"] is not None else TEMP_RESPALDO
    hum = _cache["hum"]
    return jsonify(
        temp_exterior=temp,
        humedad=hum,
        ok=_cache["ok"],  # False = dato viejo o de respaldo
        edad_seg=round(ahora - _cache["t_ok"]) if _cache["temp"] is not None else None,
    )


def predecir_setpoint(datos):
    """Aqui va el modelo de IA. Por ahora devuelve 22 C fijo."""
    return 22.0


@app.post("/predict")
def predict():
    datos = request.get_json(silent=True) or {}
    sp = predecir_setpoint(datos)
    sp = max(SP_MIN, min(SP_MAX, sp))  # recorte de seguridad
    return jsonify(sp_ia=sp)


if __name__ == "__main__":
    # 0.0.0.0 para que la HMI pueda llegar desde otra red
    app.run(host="0.0.0.0", port=5000)