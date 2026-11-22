# DLSS5: revisión de actualización de componentes — 22/11/2026

Alcance: comprobar qué piezas fijadas pueden actualizarse sin romper el interruptor ON/OFF que ya funciona. **No se ha cambiado ningún pin de producción ni se ha ejecutado ningún juego.** No hay GPU/juego en este entorno: lo que sigue es análisis estático de los binarios y de la documentación de sus autores.

## Descargas en zona de pruebas (fuera del repo)
`..\SynCore-dlss5-staging\` — descargadas por GitHub Releases, tamaño igual al publicado, hash calculado aquí (no es un hash publicado por sus autores):

| Archivo | Origen | Bytes | SHA-256 |
|---|---|---|---|
| DLSS5-Feeder-2.0.0.zip | jlrouzies-fr/DLSS5-Feeder v2.0.0 | 614 299 | fa41fe2c5d3da803688775b802dc373a922daab0e721c8154a17066fcdd62584 |
| renodx-dlss5_10.8.0.zip | RankFTW/rhi-repo renodx-dlss5-10.8.0 | 2 635 198 | faba7814fa90b6b21786c98a45732dbe80f01fa36745c46324472e14ac0f440d |
| nvngx_dlssnr_310.9.16.zip | RankFTW/rhi-repo dlssnr-310.9.16 | 192 378 839 | dbeb1f2790b5c621887db99b1a56ac8bd5cb35207e8c074cbb806710f7460cab |

Ninguno se ha copiado a un juego, ejecutado ni añadido a `component-sources.json`.

## Qué hay fijado hoy y qué ofrece cada novedad
| Pieza | Fijada | Disponible | ¿Se puede cambiar sin más? |
|---|---|---|---|
| Swapper (código) | 2.2.9, **vendorizado** en `upstream/` (MIT) | 2.2.9 sigue siendo la última conocida; su repositorio devuelve 404 | Sí es independiente: `payload.js` ya cae a la adquisición por componentes si falta su portable. No hay nada que cambiar. |
| Consumidor RenoDX | 6.5.3 | 10.8.0 | **No.** Ver A. |
| Runtime NR | 310.8.0 (RTX40/RTX50) | 310.9.16 | **No se necesita.** El consumidor 10.8.0 declara usar el modelo 310.8; 310.9.16 no está probado para RTX 40. |
| Feeder | 1.17.0 (IPC v11) | 2.0.0 (IPC v12) | **No sin trabajo de adaptación.** Ver B. |
| Bridge Native DX11/Vulkan | 1.4.12 | 1.4.12 (solo hay pre-releases) | Sí, ya está al día. |

### A. Consumidor 10.8.0
- El control de SYNCORE (`native/control.cpp`, `renodx-ui-bridge.hpp`) enciende/apaga NR **entrando en el despachador de UI interno del consumidor**: identifica el binario por huella (`nr_probe::identify`) y rechaza cualquier build que no sea 6.5.3 (o 4.7). No es una API estable.
- 10.8.0 pesa 8,0 MB (6.5.3: 0,9 MB) e incorpora su propio puente Direct3D 11 y avisa si detecta «a Direct3D 11 bridge add-on of another project» — el `dlss5-bridge` que SYNCORE usa para Native DX11/Vulkan.
- Para soportarlo habría que redescubrir offsets/firmas de su UI y rehacer el atestiguado del control. Sin depurador y un juego en una RTX es un riesgo alto de que el interruptor deje de confirmar ON/OFF.

### B. Feeder 2.0.0
Mejoras reales según su README: vectores de movimiento propios por defecto (ya no depende de Lumenite/VORT), refinamiento por píxel, preset L por defecto, menú Alt+C y arreglos de HDR/juegos a 30 fps. Cambios que obligan a adaptar SYNCORE:
- IPC v12: addon y host de versiones distintas se rechazan; hay que cambiar ambos pines a la vez (sí se hace en la receta).
- Nueva disposición: `host64/dlss5-feed-host64.exe` (antes en la raíz), fichero nuevo `dlss5-feed-helper.addon64`, y `addon64Size` distinto (hoy el control comprueba tamaño y hash del addon).
- `preset=0` pasa a significar L (antes K): cambia el aspecto aunque no se toque la configuración.
- Sitios a tocar: `feeder-release.js`, `scan.js` (rutas y `releaseVerified`), `apply.js` (copia del host), `component-sources.json`, `Dlss5Orchestration/PreparationManager/RuntimeMonitor` (C#) y sus tests fijados a 1.17.0. El formato del log que lee el monitor (`NR-VERDICT`, creación de feature 18) debe reconfirmarse con un log real de 2.0.0.
- Sus notas dicen que la 1.19.0 sigue disponible si algo falla y que Vulkan/DX10 no están probados con el estimador integrado.

## Decisión
No se cambia ninguna pieza de producción a ciegas. Propuesta de siguiente paso, cuando haya un juego donde probar:
1. Canal **opt-in** «Feeder 2.0.0» por juego, con 1.17.0 como predeterminado y vuelta atrás por el diario existente.
2. Probar primero en un juego DX11 x64 donde el interruptor ya funcione: OFF/ON en la misma escena, FPS, y cierre/restauración.
3. Solo si mejora (sobre todo en juegos sin vectores de movimiento válidos), promoverlo a predeterminado.

## Mejoras de producción hechas en esta pasada (sin tocar componentes)
- Un activado fallido se restaura y **puede reintentarse** hasta 3 veces por sesión de juego (antes quedaba bloqueado hasta reiniciar el juego). Si la restauración falla, sigue bloqueado.
- El motivo del error (p. ej. «NR no confirmado») se muestra en el texto de estado del OSD/Centro de control.
- 2 pruebas nuevas; 141 pruebas DLSS en verde.

## Feeder 1.19.0 integrado y probado en juegos reales (RTX 4070 Laptop)
- El Feeder fijado pasa a **1.19.0** (addon, host `host64/dlss5-feed-host64.exe` y hashes en `component-sources.json` y `feeder-release.js`). Sobre la carga histórica de Swapper se superpone con hard-links solo el Feeder fijado, conservando el runtime NR histórico (hash 8270b350…).
- Hallazgo y arreglo: el ON fallaba de forma intermitente («No live consumer», también con 1.17.0) porque la secuencia de estado del consumidor tarda unos segundos en llegar tras abrirse la sesión del Feeder. `live-control.js` espera ahora hasta 15 s a un estado fresco al activar; la lectura del log del Feeder tolera bloqueos (EBUSY/EPERM/EACCES).
- **YAZS** (DX11 x64): 14 ciclos ON/OFF consecutivos correctos y restauración idéntica.
- **Tavern Keeper** (Unity, DX11): ON correcto (60 evaluaciones verificadas); a los ~5 s el juego destruyó y recreó su dispositivo D3D11 y el canal se perdió. Es comportamiento del juego, y el servicio lo reporta como error con recuperación pendiente.
- **GERONIMO** (UE, DX12): sigue «No disponible». El Feeder avisa de que el juego dibuja en un búfer de profundidad multimuestra que ReShade no puede leer; no es un fallo de integración y el servicio lo muestra con honestidad.
- Tras las pruebas se restauraron los juegos con `RestoreOriginals`. La calidad visual y los FPS solo puede juzgarlos quien juegue.
