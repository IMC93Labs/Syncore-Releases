# Motor de saves: simulación de Drive, 8 de noviembre de 2026

Base: candidata local `test-release-20261108-production-closure`, versión 2.2.5. La nueva candidata es `artifacts/test-release-20261108-drive-simulation/SynCore.exe`. Solo se sustituye `SynCore.Infrastructure.dll`; aplicación, ejecutable, recursos, runtime y dependencias se conservan por hash. No se ha publicado en GitHub ni se han utilizado credenciales o partidas reales.

## Correcciones localizadas

- Rechazar descargas HTTP cuyo tamaño recibido difiere del declarado; conservarlas como operaciones recuperables. Las respuestas sin Content-Length siguen siendo válidas.
- Detectar ciclos de paginación y rechazar `incompleteSearch`, evitando utilizar un inventario parcial como si fuera completo.
- Reanudar desde cero cuando Drive devuelve HTTP 308 sin Range: el desplazamiento guardado localmente no acredita bytes recibidos por el servidor.
- Verificar identidad, carpeta, papelera, MIME y conjunto de saves con lecturas de revisión fuerte. Una identidad reasignada o una revisión débil no permite publicar encima de ella.
- Comprobar mediante lectura posterior los commits recién publicados y verificar los paquetes contra sus metadatos actuales y su contenido. Las respuestas perdidas siguen siendo conciliables sin duplicar una generación.
- Guardar la intención de restauración antes del CAS de recuperación auxiliar. Si el servidor aplica la restauración pero se pierde la respuesta, el siguiente arranque puede continuar únicamente después de validar el árbol original completo, hashes y revisiones de sus hijos.

## Batería nueva

92 casos: 28 de transporte HTTP, 47 de publicación, 6 de recuperación auxiliar y 11 del motor completo con dos PC simulados. Incluyen desconexión antes de mutar, respuesta perdida después de mutar, reinicio de instancias, subida cancelada, reanudación, errores HTTP, listados incompletos, revisiones cambiantes, 24 generaciones alternadas con cuatro semillas y conflicto entre dos ramas offline. Se comprueban los bytes de los saves, los paquetes inmutables, las colas y la conservación de ambas ramas ante conflicto.

Con la DLL exacta de la candidata anterior: **45 fallos reproducidos y 47 controles correctos**. Son variantes de los defectos descritos, no 45 defectos independientes. Con las correcciones: **92/92 correctos**.

La evidencia conserva también las primeras ejecuciones del fixture: se corrigieron credenciales sintéticas ausentes, literales numéricos de xUnit y una aserción que confundía OfflinePending recuperable con Error. Los resultados válidos son `base-verified.trx` y `targeted-verified.trx`; no se atribuyen los errores del fixture al producto.

## Validación final

**1182 pruebas de regresión y 554 pruebas contra las DLL exactas del paquete, todas correctas**, incluyendo los 92 casos nuevos en ambas selecciones. Las selecciones se solapan y conservan todos los casos de la auditoría anterior. También pasan 35 puntos de cierre forzado y 16 cierres de escritores concurrentes: **51 procesos interrumpidos y recuperados**. Compilaciones sin errores ni advertencias. Motor SHA-256: `58B2B7963C8D88A0CDE9A4829600D01B1207975F96B816BA65C3B358496FF2CD`. Se conservan 2497 archivos de la candidata anterior sin cambios. Evidencia reproducible en `artifacts/save-drive-simulation-20261108/`.

## Límites

Todo el tráfico de esta auditoría es simulado. No acredita una prueba con Drive real, dos equipos físicos o un corte eléctrico real. Cuando dos PC producen progresos incompatibles, se conserva el conflicto para elegir una versión; no se inventa una resolución que pueda perder progreso. No se promete ausencia absoluta de fallos.
