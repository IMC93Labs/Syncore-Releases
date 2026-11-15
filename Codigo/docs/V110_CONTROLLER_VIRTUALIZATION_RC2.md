# v1.1.0-rc2 — Controller Virtualization

Estado: PASS automático y físico final; subbloque cerrado.

## Arquitectura

`mando físico → GameInput/helper GSH → HIDMaestro virtual XInput → juego`

- Activación exclusiva mediante `--controller-virtualization-test`.
- El launcher está decorado sin modificar `GamepadInputProvider`.
- El helper elevado se prepara antes del proceso del juego y mantiene el virtual durante toda la sesión.
- `PhysicalControllerId` es la ruta de instancia resuelta dinámicamente por HidHide; `VirtualControllerId` se obtiene del nuevo slot XInput y de las nuevas instancias PnP HIDMaestro. No se fija slot, VID/PID, transporte ni instancia.
- Guide se recibe mediante GameInput, no se reenvía y alterna la ventana mínima `CONTROL CENTER TEST`.
- El helper se resuelve junto al `GameSyncHub.exe` publicado, no desde el directorio temporal de extracción single-file.
- Al abrir: neutral síncrono antes de mostrar y verificación nativa del HWND; cualquier fallo de UI reanuda forwarding. Al cerrar: forwarding reanudado y verificado antes de ocultar, sin recrear el virtual.
- Un evento prematuro `GameEnded:Completed` ya no destruye el virtual: RC2 confirma de forma independiente que el proceso real del juego ha terminado.

## Pre-launch y fallo seguro

1. Detectar GameInput, HidHide, HIDMaestro y un mando físico no ambiguo.
2. Crear el virtual y descubrir su identidad.
3. Iniciar forwarding y watchdog.
4. Registrar temporalmente solo GSH/helper si era necesario.
5. Ocultar solo el físico seleccionado, activar cloak si era necesario y verificar.
6. Confirmar `Ready`; solo entonces continúa el lanzamiento del juego.

Si cualquier paso falla, se espera el rollback y el juego continúa con entrada normal, sin Control Center aislado. No se cambian Secure Boot, HVCI, TESTSIGNING, Defender ni políticas de Windows.

El journal conserva el estado previo de cloak, aplicaciones y dispositivo. En cierre limpio o crash restaura únicamente los cambios de GSH y elimina únicamente las instancias virtuales creadas por esa sesión.

## Validación

- 10.271 muestras.
- Mean: 0,193 ms.
- p50: 0,170 ms.
- p95: 0,420 ms.
- p99: 0,709 ms.
- Max: 14,991 ms aislado; no sostenido.
- Jitter: 0,283 ms.
- CPU: 0,034 %.
- Missed observations: 8.
- Overlay: 30 ciclos / 0 violaciones.
- Ciclo limpio real: PASS.
- Crash/helper rollback real: PASS.
- HidHide final: cloak OFF, ningún dispositivo oculto.
- Virtuales de prueba finales: ninguno.
- Prueba integrada Guide↔overlay: callback GameInput nativo retenido, 100/100 aperturas, 100/100 cierres, un único HWND, 0 excepciones, 0 estados inválidos y reapertura tras ventana de juego PASS.
- Fault injection PASS: antes/después de neutralizar, antes de Show, Show, SetWindowPos, después de Show, Dispatcher, ocultación inesperada, destrucción HWND, excepción del worker, salida del helper y rollback inmediato si muere forwarding con el físico oculto.
- Xbox Wireless Adapter: juego normal PASS; overlay bloquea totalmente RDR2 PASS; cierre del overlay recupera el control inmediatamente PASS.
- Bluetooth: juego normal PASS; overlay bloquea totalmente RDR2 PASS; cierre del overlay recupera el control inmediatamente PASS.
- Eliminación de `edgeGate`: validación física final PASS en ambos transportes.
- Spike rumble SDL3 background: Xbox Wireless Adapter PASS y Bluetooth PASS; motor grave, agudo, ambos y stop PASS. WGI background queda descartado.
- Rumble RC2: `HMController.OutputReceived (XInput) → latest-state → SDL3 → físico asociado`; suprimido con `ZERO` durante el overlay y sin replay al cerrarlo.
- SDL3 3.4.12 oficial x64, licencia zlib, publicado como `SDL3.dll` y `SDL3-LICENSE.txt` junto al helper. Rumble principal disponible; trigger-rumble fuera de alcance (`false` en ambos transportes).
- Duración: cada estado no-zero reemplaza al anterior, dura 60 s y se refresca cada 30 s; stop/overlay/teardown fuerzan zero. No existe polling de alta frecuencia.
- Benchmark output integrado: 10.030/10.030 comandos, 0 pérdidas, mean 0,003 ms, p50 0,001 ms, p95 0,009 ms, p99 0,026 ms, max 0,827 ms, jitter 0,015 ms y CPU 0,027 %.
- Regresión input posterior: 10.333 muestras, mean 0,188 ms, p50 0,145 ms, p95 0,362 ms, p99 0,771 ms, max 11,781 ms, jitter 0,294 ms, CPU 0,066 % y 8 observaciones perdidas; gate RC2 PASS.
- Tests rumble: parse XInput, 0/25/50/100 %, grave/agudo/ambos/stop, latest-wins, ráfagas, overlay sin replay, primer comando posterior, game end, dispose, disconnect, fallo SDL, asociación y exclusión del virtual PASS.
- Crash/rollback real con SDL inicializado: PASS; Bluetooth físico `045E:0B20` asociado a `XInput#0`, cloak OFF, cero ocultos y cero virtuales al finalizar.
- Tests: 1.402/1.402 PASS.
- Release GSH y helper: 0 warnings / 0 errors.
- Saves/cloud/HID y `GamepadInputProvider`: 17 archivos comprobados, diff 0 contra `d1d409f646cc04c0ce658c4be213e6f70df59b63`.
- Spike cerrado: sin cambios en este bloque.

## RC2

- Ejecutable: `artifacts/publish/v1.1.0-rc2/GameSyncHub.exe`
- Tamaño: 206.343.113 bytes.
- SHA-256: `1316252E401C6D31EB09AAD84650760F19C76BA3A16BC79546E0EFF355AD0B38`
- Helper EXE SHA-256: `EF09800422D775CE96DBD74A1EA3F3228FA58D5D4F49FB160B68969AD3D14402`
- Helper DLL SHA-256: `DA7A3ED3D9584E9AE185E66E6A9008C4138D0A92CA60EB095910190240E0DFC9`
- SDL3 DLL SHA-256: `2A2704678BF6C9C6A944270AB35079DF76F5AFE92B780394ED72D9C8218B98D8`
- Activación: `GameSyncHub.exe --controller-virtualization-test`

Trigger-rumble, Control Center final, batería, RTSS, energía, UI multi-controller e instalador de drivers permanecen fuera de alcance. La validación física del rumble integrado RC2 queda pendiente.
