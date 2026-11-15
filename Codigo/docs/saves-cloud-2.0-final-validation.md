# Saves/Cloud 2.0 — cierre de validación

Estado: validado. Retention/GC, Deferred History, AutoRepair y ManualRecovery/T3 permanecen activos según sus contratos productivos. No se introducen cambios productivos en este cierre.

## Benchmark final en Google Drive real

Medianas de tres muestras por tamaño, con saves sintéticos y restauración independiente en PC B:

| Tamaño | T1 protección local | T2 Current seguro para PC B | T3 redundancia secundaria | Llamadas hasta T2 | Llamadas hasta T3 |
| --- | ---: | ---: | ---: | ---: | ---: |
| ~9 MB | 0,847 s | 14,189 s | 44,875 s | 24 | 84 |
| ~20 MB | 0,984 s | 15,446 s | 50,727 s | 26 | 87 |

El T2 de ~9 MB quedó por debajo del baseline Deferred de 15,47–18,76 s. Las seis restauraciones de PC B verificaron los bytes por hash; el barrido final confirmó cero recursos sintéticos pendientes. `FINAL_BENCH=PASS` y el launcher terminó con código 0.

T1 indica protección local; T2, publicación remota recuperable por otro PC; T3, redundancia secundaria completada. T3 ocurre después de T2 y no retrasa la disponibilidad de Current para PC B.

## Regresión y límites

Suite global: 2141 PASS, 0 FAIL, 1 SKIP. Regresión Saves/Cloud: 615 PASS, 0 FAIL, 1 SKIP. Build PASS, 0 errores. El SKIP corresponde a una prueba protegida que no se ejecuta sin su guard; no se repitió Drive real durante el cierre.

Son tres muestras por tamaño y solo dos tamaños sintéticos: las medianas no garantizan latencia para otras redes, tamaños o cargas. En ~20 MB una muestra T2 tardó 23,688 s, por lo que sigue existiendo variación de red/servicio. Los contadores incluyen las llamadas observadas hasta cada hito, no una garantía de consumo fijo. No se ha implementado transporte incremental. NU1900 refleja que el entorno no pudo consultar los avisos de vulnerabilidad de NuGet; no es un error de compilación.
