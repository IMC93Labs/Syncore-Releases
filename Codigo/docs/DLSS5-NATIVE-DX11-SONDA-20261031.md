# Native DX11: validación aislada de ruta adicional

## Resultado real

En RTX4070 Laptop se ejecutó ngxGym DX11 con ReShade 6.8.0, bridge externo 1.4.12, consumidor existente 6.5.3 y runtime RTX40 fijado. No se ejecutó ningún juego ni se modificaron perfil, partidas, Registro, servicios o instalación de SYNCORE.

La comparación sin consumidor/con consumidor con `ngx_loader=1` (cargador NGX sin modificar) produjo:

- Ambos procesos terminaron con código 0, sin timeout.
- Misma muestra media de entrada en evaluación 60: R=0.81377, G=0.62627, B=0.77979, luma=0.67722. No equivale a comparar íntegramente todos los píxeles de entrada.
- Hash de salida sin consumidor: `0062A9EDBA5D9701`; con consumidor: `B031D585B5D40C8E`.
- Consumidor: creación de feature 18 y evaluaciones NR 1/60 confirmadas.
- Tercera ejecución con transporte SYNCORE actual: ON/OFF/ON/OFF devuelve 1/0/1/0 por callback, mismo proceso. NR también registra evaluaciones; no se usa una tecla simulada ni se deduce actividad del INI.

Evidencia: `artifacts/dlss5-native-mirror-20261031/comparison.json`, inventarios y logs por ejecución. El informe distingue expresamente prueba de host de validación de juego, calidad visual y RTX50.

## Procedencia

- https://github.com/NIGos/dlss5-bridge/releases/tag/v1.4.12
- Addon SHA256 `4f2acecc1026ae89ac0b92767be66ceea2662ad0ef88710b89c7da7840d548d4`.
- https://github.com/NIGos/ngxGym/releases/tag/v1.1.1
- Host DX11 SHA256 `42a51966becf3cec660c2d2c0c050cd991954d62698ccce7eac2792245771a4e`.
- ReShade, DLSS SR, NR y consumidor tienen hashes fijados en la sonda. No se ejecutó ningún instalador externo ni script descargado.

Una primera pareja de pruebas usó los valores predeterminados del bridge externo, que modifica una tabla NGX solo en la memoria del proceso. Queda conservada como diagnóstico, pero NO se utiliza para aprobar integración. Se repitió con la opción documentada `ngx_loader=1`; esta pareja y el ensayo de control son los que analiza `comparison.json`. No se modificaron DLLs del controlador en disco.

La revisión automática rechazó descargar un conjunto de scripts externos; no se ejecutaron ni se intentó eludir ese rechazo. Se consultó su documentación y se escribió una sonda propia limitada a nuevos directorios de diagnóstico; los binarios oficiales de prueba se verificaron mediante hashes.

## Cobertura y pruebas

`tools/NativeVisualTest/mirror-smoke.js`: montaje aislado, hashes antes de ejecutar, ventana sin activación, timeout y cierre de su propio proceso/transporte, evidencia conservada sin sobrescribir ensayos.

`mirror-evidence.js` y nueve pruebas dirigidas: rechaza falta de NR, falta de entrega, salida idéntica, muestra de entrada distinta, dependencias distintas, cambio del cargador, proceso fallido o controles incompletos. Un resultado válido nunca marca juego, RTX50 o calidad visual como validados.

## Integración pendiente, sin falsa compatibilidad

La ruta NO se habilita aún en producción. Para integrarla hay que incluir la identidad del nuevo módulo en la atestación del bridge SYNCORE, reconstruir/pinear control y clientes compatibles, adquirir el addon con procedencia/hash, proteger configuración y Restore mediante el journal existente y probar apertura/ON/OFF/cierre en un juego DX11 nativo. La sonda usa identificación estricta del PID y archivos fijados, pero no sustituye el contrato completo del backend de producción.

No demuestra compatibilidad universal: x86, algunos renderizadores, antitrampas, entradas insuficientes, Vulkan y consumidores diferentes tienen contratos propios. RTX50 requiere hardware real para validación física; solo existe RTX40 en este equipo. No hay Release nueva ni modificación de la publicada.

## Etapa posterior: integración automática en código

Se integró la selección Native DX11 al detectar DLSS original x64, con módulo 1.4.12 incluido y licencia MIT. Sin DLSS nativo verificado se conserva Feeder. Las preparaciones Feeder anteriores se migran mediante Restore transaccional cuando el nuevo análisis puede demostrar la ruta nativa. No se reutiliza una DLL añadida por SYNCORE como evidencia de soporte nativo.

`native-mirror.js` fija hash, configuración sin síntesis ni modificación del cargador NGX, copia mediante journal y rechaza configuraciones ajenas diferentes. Recibo e inventario incluyen el nuevo módulo; Restore conserva los originales. Atestación nativa y verificador exigen identidad/hash/ruta del mirror cuando lo declara el manifiesto. Cliente C#, paquete y pin utilizan el nuevo hash de control `721a880f03a12094850e2d63fe4896d4529fceed8ee72712ac2d2dda279bd0ea`. El actualizador de backend rechaza una pareja con hash de bridge diferente.

La recompilación con Zig 0.15.2 mostró que `-shared -static` generaba un archivo estático, rechazado por ReShade con error 193. Se corrigió el script de compilación: bibliotecas C++ estáticas, salida DLL temporal y comprobación PE/x64/DLL antes de sustituir el destino. Este intento fallido se conserva en staging; no se desplegó en el helper instalado.

Sonda final `with-consumer-original-loader-controlled-attested-pe`: carga correcta por ReShade API20, atestación real del mirror confirmada y dos ciclos ON/OFF con readback 1/0/1/0. Preparación/Restore con componentes reales en `dlss5-independent-20261031/real-native-dx11-mirror-01` conserva hashes originales, sin ejecutar juego ni NR en ese ensayo de archivos. No hay instalación ni publicación.

La ruta permanece experimental, también en RTX50. Falta validar composición/calidad y estabilidad en un juego DX11 nativo y probar físicamente RTX50. No se anuncia compatibilidad universal ni se sustituyen las comprobaciones por resultados de la sonda.

Regresiones finales tras integración: 96 Node correctas (`node-regressions-final.log`) y 112 C# DLSS5 correctas (`core-regressions-final.log`), ambas bajo `artifacts/dlss5-native-mirror-20261031`. Se cubren selección automática, OFF inicial, reutilización tras nuevo proceso, restauración exacta, configuración ajena, modificación externa y rechazo de atestación sin el mirror obligatorio. No se ha actualizado el helper instalado; una entrega para probar debe emparejar cliente/backend/control con los hashes nuevos.
