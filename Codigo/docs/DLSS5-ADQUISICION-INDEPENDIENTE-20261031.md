# NR: adquisición independiente y validación aislada — 31/10/2026

## Cambio implementado
Se elimina la dependencia de descargar la distribución Swapper 2.2.9 desaparecida cuando no existe su archivo verificado en caché. Se conserva la extracción anterior si ese archivo válido ya está presente, para no sustituir silenciosamente los componentes de instalaciones existentes.

El camino nuevo reconstruye el payload usando component-payload.js y component-sources.json. Los downloads tienen URL fija, hash de archivo y hash de cada miembro seleccionado; no siguen latest ni mirrors. Las rutas del ZIP nunca determinan el destino. Se rechazan traversals, miembros ambiguos, archivos ausentes, hashes incorrectos y rutas redirigidas. La escritura final se verifica y es atómica por archivo; una interrupción no devuelve un payload listo y la siguiente ejecución reutiliza lo ya verificado, sin crear otra carpeta de payload.

Se reutilizan Node, 7-Zip y yauzl ya presentes. yauzl 2.10.0 pasa a dependencia explícita con la misma versión del lockfile. Los instaladores descargados se leen como archivos con 7-Zip, no se ejecutan durante esta adquisición. No se añaden servicios, permisos ni controladores.

## Componentes
- Feeder 1.17.0 y consumer RenoDX 6.5.3 conservan sus versiones y hashes revisados; el bridge existente no se reemplaza.
- DLSS SR 310.9.1 y ReShade 6.8.0 se fijan por hash.
- Framework ReShade y shaders VORT se descargan desde commits concretos; los 24 archivos de soporte coinciden byte a byte con los anteriores. Se conservan sus avisos CC0/MIT.
- RTX40: fuente comunitaria RHI dlssnr-310.8.0-RTX40, archivo 46124cfaef532ad5f6da07494772ea8c1b3e719f934e254385697f38d1289e3f, DLL 4b8d19bc3eff58a084f5eca7489c921501c203450169fb82ff4f649a4482ba05. Es un runtime modificado comunitario; no se presenta como soporte oficial NVIDIA para RTX40.
- RTX50: RHI dlssnr-310.8.0, archivo 388c0a7912e15ec911b9c9e11a692142b11fe387ddf2b637d8c358138fffb3ac, DLL e16bcf15e16e13f527491cdf7845b2fe6521a738d8f7c9c721866a8496e1fc8e. Firma consultada en rtx50-signature.json. Descarga y preparación de assets comprobadas, sin ejecución en GPU RTX50.
- Una familia no identificada o una mezcla RTX40/RTX50 se rechaza, en lugar de asumir el adaptador renderizador.

## Evidencia real, separada de fixtures
1. Adquisición en staging sin Swapper ni payload anterior: correcta. No se ejecutaron los modelos SF/SF-v2 contrastados para identificar la fuente antigua. Ninguno coincidió con el runtime anterior 8270b350..., y no se sustituyó ese hash por conjetura.
2. Sonda aislada del nuevo runtime RTX40 con host64 original verificado, ReShade real y consumer 6.5.3: el host completó 300/300 evaluaciones DLAA y ReShade confirmó creación de feature 18 y evaluaciones NR 1/60. Eso acredita evaluación NR, no 300 evaluaciones NR ni composición visual correcta en un juego. Una ejecución previa sin el proxy DXGI solo comprobó DLAA; se conserva y no se usa como prueba NR.
3. Matriz con componentes reales en PE inertes: DX11, Native DX12, OpenGL y DX9 preparan, reutilizan y restauran; originales idénticos por hash. Ningún PE ficticio ni DLL de ese escenario se ejecuta. Sin registro Vulkan ni acceso a partidas/Drive.
4. Reinicio con payload en caché y red prohibida por dependencia de prueba: correcto, cero descargas. Detección real del equipo mediante nvidia-smi: RTX40 seleccionada sin elevación.
5. Ningún proceso dlss5-feed-host64 queda abierto al terminar la sonda.

Resultados bajo artifacts/dlss5-independent-20261031: cold-build.log, hot-restart.log, hardware-selection.log, nr40-host/ReShade.log, nr40-host/selftest-nr-console.log, real-matrix-summary.json y real-*/result.json.

## Pruebas automatizadas
72 Node correctas, cero fallos, en all-node-final.log. Incluyen checksum incorrecto, ZIP ambiguo/traversal, interrupción/reanudación, idempotencia, perfiles GPU separados, selección de familia y extracción del setup sin ejecutarlo.
109 C# DLSS correctas, cero fallos, en core-recheck.log. La primera ejecución registró un fallo en el caso anti-cheat de un host ficticio con timeout 500 ms; los siete casos de ese host y la batería íntegra pasaron al repetir sin modificaciones. La causa temporal no se considera demostrada ni se ha aumentado el timeout para ocultarla; se conserva core-tests.log.

## Límites pendientes
La adquisición independiente no prueba compatibilidad universal. Vulkan sigue bloqueado: su registro ReShade compartido queda fuera del journal de archivos del juego y necesita recuperación durable coherente antes de habilitarlo automáticamente. x86 necesita vincular el PID del juego y el host64 sin debilitar autenticación. OptiScaler y multipass no tienen todavía un canal vivo NR revisado aquí. La salida final y calidad visual de las rutas incorporadas requieren validación en juegos reales.

No se modificaron juegos, perfil, partidas, Drive, helper instalado, OSD, mandos ni publicaciones. No hay Release nueva ni declaración de cierre de NR.

Fuentes fijadas: https://github.com/RankFTW/rhi-repo/releases , https://github.com/jlrouzies-fr/DLSS5-Feeder/releases/tag/v1.17.0 , https://reshade.me , https://github.com/vortigern11/vort_Shaders , https://github.com/crosire/reshade-shaders . Sus binarios y términos no se convierten en MIT por utilizar la orquestación de SYNCORE.
