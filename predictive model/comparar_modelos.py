from pathlib import Path
import json
import numpy as np
import pandas as pd
from simulation.generate_operational_timeseries import simulated_day, scenario_loads

HORIZON_S = 900  # misma ventana de prevision que usa simulated_day


def rack_forecast(duration_s, forecast_total):
    """Prevision por rack: total previsto en t+900 por el peso de cada rack en t+900.

    Los pesos de scenario_loads son deterministas (senoidales), asi que se conocen
    de antemano. La suma de los 4 racks reproduce exactamente forecast_total.
    """
    rack_ext, _ = scenario_loads(np.arange(duration_s + HORIZON_S + 1, dtype=np.int32))
    weights = rack_ext / rack_ext.sum(axis=1, keepdims=True)
    t = np.arange(duration_s)
    return forecast_total[:, None] * weights[t + HORIZON_S]


def main():
    out = Path(__file__).resolve().parent / "resultados"
    out.mkdir(exist_ok=True)
    states = {name: simulated_day(86400, mode) for name, mode in
              [("feedback", "indoor_feedback"), ("anticipatorio", "anticipatory")]}
    a, b = states.values()
    for key in ["rack_load", "outside", "lead"]:
        assert np.array_equal(a[key], b[key]), key
    data = {"Elapsed_s": a["t"], "IT_kW": a["total_load"],
            "Prevision_IT_15min_kW": a["forecast_load"], "Exterior_C": a["outside"]}
    racks_forecast = rack_forecast(86400, a["forecast_load"])
    assert np.allclose(a["rack_load"].sum(axis=1), a["total_load"], atol=1e-9)
    assert np.allclose(racks_forecast.sum(axis=1), a["forecast_load"], atol=1e-9)
    for i in range(4):
        data[f"Rack{i+1}_kW"] = a["rack_load"][:, i]
    for i in range(4):
        data[f"Rack{i+1}_Prevision_15min_kW"] = racks_forecast[:, i]
    data["Suma_Racks_kW"] = a["rack_load"].sum(axis=1)
    data["Suma_Racks_Prevision_15min_kW"] = racks_forecast.sum(axis=1)
    metrics = {"scope": "Simulacion sintetica; no validacion de campo", "duration_s": 86400,
               "step_s": 1, "policies": {}}
    for name, state in states.items():
        peak = state["rack_inlet"].max(axis=1) + .32
        assert np.isfinite(peak).all()
        data[name+"_EntradaMax_C"] = peak
        data[name+"_Suministro_SP_C"] = state["supply_sp"]
        data[name+"_Ventilacion_pct"] = state["fan_request"]
        metrics["policies"][name] = {"peak_C": float(peak.max()),
            "seconds_above_27C": int((peak > 27).sum()),
            "degree_seconds_above_27C": float(np.maximum(peak-27, 0).sum())}
    # Error de prevision de carga: prevision hecha en t comparada con la carga real en t+900.
    real_future = np.column_stack([a["rack_load"], a["total_load"]])[HORIZON_S:]
    predicted = np.column_stack([racks_forecast, a["forecast_load"]])[:-HORIZON_S]
    err = predicted - real_future
    metrics["load_forecast_error_kW"] = {
        label: {"MAE": float(np.abs(err[:, j]).mean()), "max_abs": float(np.abs(err[:, j]).max())}
        for j, label in enumerate(["Rack1", "Rack2", "Rack3", "Rack4", "Total"])}
    pd.DataFrame(data).to_csv(out/"comparacion_1s.csv", index=False, float_format="%.8f")
    (out/"metricas.json").write_text(json.dumps(metrics, indent=2), encoding="utf-8")
    print(json.dumps(metrics, indent=2))

if __name__ == "__main__":
    main()
