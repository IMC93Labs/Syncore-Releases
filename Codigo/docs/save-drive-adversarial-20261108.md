# Motor de saves: segunda simulación adversaria de Drive

Base exacta: `artifacts/test-release-20261108-drive-simulation`, versión 2.2.5, motor SHA-256 `58B2B7963C8D88A0CDE9A4829600D01B1207975F96B816BA65C3B358496FF2CD`. Nueva candidata local: `artifacts/test-release-20261108-drive-adversarial/SynCore.exe`. Solo cambia la DLL de infraestructura y la documentación de integridad del paquete.

## Por qué no lo cubrieron las pruebas anteriores

Algunos simuladores anteriores aceptaban reenviar un bloque después de un error HTTP sin representar que Drive ya podía haber recibido parte de él. Las pruebas de limpieza comprobaban referencias sanas, pero no combinaban inventarios incoherentes con cambios entre lectura y movimiento. La corrupción de reintentos cubría JSON truncado; faltaba corrupción que seguía siendo JSON válido y cambios del reloj. Pasar una selección de pruebas acredita esos escenarios, no ausencia total de defectos. Estas eran carencias de cobertura y de validación, no comportamientos que deban aceptarse en producción.

## Correcciones

- Consultar el estado de la sesión antes de reenviar bytes tras una subida ambigua. Continuar desde el offset confirmado, reconocer una subida ya completada y recrear una sesión caducada sin duplicar la generación.
- Rechazar HTTP206 cuando se pidió el recurso completo; un fragmento puede tener una longitud coherente y aun así no ser la partida o el JSON completo.
- Exigir Current, commits e inventario coherentes antes del borrado; excluir carpetas, accesos directos y otros recursos que no sean paquetes.
- Leer identidad y revisión fuerte de forma coherente antes de registrar archivos candidatos a limpieza. Archivar con un movimiento condicionado a la revisión, evitando sobrescribir una reasignación concurrente. La implementación real utiliza PATCH v2 con If-Match; los adaptadores antiguos conservan compatibilidad.
- Proteger el presupuesto de reintentos con checksum y versión, recuperar la copia íntegra o bloquear sin reiniciar el presupuesto cuando ambas están dañadas. Los registros legacy siguen siendo legibles.
- Evitar que un retroceso del reloj deje una subida durable esperando a una fecha antigua futura, conservando intentos y fallos de autorización. Un error transitorio posterior no reabre un presupuesto terminal de la misma revisión; se necesita nueva autorización/revisión o un reset explícito.
- Acotar los HTTP308 de archivos vacíos sin interpretar como JSON una respuesta sin contenido. Este caso detectó una regresión de la corrección durante esta auditoría y se resolvió antes de preparar la candidata.

## Pruebas nuevas y reproducción

81 casos nuevos: 14 de transporte, 33 de limpieza y CAS, 14 de integridad/reloj de reintentos, 7 de publicación realmente simultánea entre dos PC, 3 de recuperación tras copia con respuesta perdida, 4 de presupuesto terminal y 6 de archivos vacíos. Junto con los 92 casos dirigidos anteriores y 4 controles anteriores de reanudación: 177 casos.

Contra la candidata anterior exacta: primera selección de 52 casos, 36 fallos y 16 controles correctos; presupuesto terminal, 2 fallos y 2 controles; copia con HEAD y paquetes reales, 3 controles correctos. Son variantes de varios defectos, no 38 defectos independientes. La copia existente ya se autorreparaba correctamente y no se cambió ese mecanismo. Los casos que requieren la nueva primitiva CAS o el nuevo formato de integridad se validan con la implementación nueva.

La evidencia intermedia conserva tres fallos y tres controles de archivos vacíos antes de corregirlos. También conserva ejecuciones iniciales inválidas del simulador: faltaban paquetes/HEAD en la primera prueba de copia y el modo de aislamiento explícito en nueve controles HTTP. No se atribuyen esos fallos del fixture al producto. Una prueba anterior exigía exactamente HttpRequestException y rechazaba su subclase recuperable de falta de progreso: se corrigió la aserción conservando todas las comprobaciones de reanudación y finalización. Se revisaron estos casos antes de aceptar los resultados finales.

## Validación final

**1263 pruebas de regresión y 635 contra las DLL exactas del paquete, todas correctas.** Ambas selecciones incluyen los 177 casos dirigidos, con 81 casos nuevos, y conservan todos los de la auditoría anterior. Las selecciones se solapan. También pasan 35 puntos de cierre forzado y 16 cierres de escritores concurrentes: **51 procesos interrumpidos y recuperados**. Compilaciones sin errores ni advertencias. Se conservan 2497 archivos de la candidata anterior por hash. Motor SHA-256: `406DBD9F7B61662F9BA51F0565077F6CA85D95A87C52BECAE82F22FBF500D77D`. Evidencia en `artifacts/save-drive-adversarial-20261108/`.

## Límites

Sin partidas, credenciales o Drive reales, sin instalación y sin publicación en GitHub. Pendiente prueba en dos equipos físicos con Drive real y cortes reales. Un conflicto entre progresos distintos conserva ambas ramas y requiere elegir una versión; resolverlo arbitrariamente pondría en riesgo la partida.
