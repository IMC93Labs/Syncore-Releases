# Perfil de recuperación manual — 2026-09-15

## Alcance

Medición experimental aislada sobre Google Drive, con recursos sintéticos limpiados al terminar. No modifica el runtime productivo ni el formato remoto. El medidor registra cada petición HTTP de la operación y separa sellado local, publicación canónica y trabajo de recuperación manual.

La ruta de recuperación manual de este perfil fue el fallback auxiliar: el perfil sintético no pudo demostrar una ruta portable válida para la preparación transaccional y, por tanto, el motor publicó la copia canónica y ejecutó `PublishManualRecoveryAsync` posteriormente. Esa es una ruta productiva soportada; no se mezcla con la medición de `Prepare/Promote`. Dos intentos de forzar la preparación portable fallaron de forma segura por una aserción del benchmark y se limpiaron completamente; no se cuentan como PASS ni se usan para tiempos.

## Tiempos medidos

Dataset: 13 archivos, 21.037.066 bytes, 24 commits de historial sintético. Los cambios pequeños no reducen el tamaño del paquete canónico actual: cambian 32 KiB o 64 KiB pero se conserva el paquete completo.

| Cambio | T1: sellado local | T2: Current canónico confirmado | T3: cola durable completa | Recuperación manual | Llamadas recovery |
|---|---:|---:|---:|---:|---:|
| 12 archivos / 20 MiB | 1,09 s | 52,28 s | 90,22 s | 31,00 s | 102 |
| 1 archivo / 32 KiB | 1,06 s | 22,68 s | 57,04 s | 28,05 s | 81 |
| 2 archivos / 64 KiB | 1,06 s | 21,76 s | 57,06 s | 27,08 s | 57 |

T1 es la copia/snapshot local consistente. T2 termina cuando el paquete está verificado, el commit existe, Current/Previous se publican con CAS y otro PC puede abrir el paquete canónico. T3 incluye la recuperación manual auxiliar y cierre de la operación. El benchmark abre y valida el paquete publicado; no se infiere T2 solamente de una marca local.

## Desglose de ManualRecovery

Para el cambio de 32 KiB, la recuperación manual hizo 81 llamadas Drive, con 47,87 s de suma de latencias HTTP y 28,05 s de reloj de la fase debido al solapamiento limitado:

| Tipo | Llamadas | Suma de latencia |
|---|---:|---:|
| GET/listados, lectura y verificación | 41 | 11,42 s |
| POST/copias o creación | 17 | 16,50 s |
| PATCH/contenido o metadata | 17 | 15,08 s |
| PUT de carga | 1 | 1,03 s |
| DELETE/limpieza | 5 | 3,85 s |

Las operaciones individuales más lentas estuvieron entre 1,0 y 1,6 s: copias, actualizaciones PATCH y limpieza. No hay una única subida de 25 s. El coste procede de muchas rondas de Drive: inventario/listados, copias de árbol, actualizaciones de contenido/metadata, relecturas y limpieza. En el ciclo de 64 KiB el recuento baja a 57 llamadas, pero la fase sigue en 27,08 s por las dependencias secuenciales de promoción y verificación.

## Qué depende de qué

- El paquete, commit y CAS Current/Previous son canónicos y deben completarse antes de que otro PC continúe.
- La recuperación manual crea una nueva generación/staging, la verifica y solo después reemplaza lógicamente la anterior. La anterior sigue utilizable hasta entonces.
- Inventario inicial, creación de staging y la promoción de una ruta concreta tienen dependencias reales.
- Copias/subidas de archivos independientes ya usan concurrencia limitada; el límite actual es cuatro en proveedor Drive.
- Hay candidatos seguros para reducir T3: cachear inventario/IDs dentro de una operación, agrupar consultas que no dependen entre sí y no recorrer de nuevo árboles que ya se verificaron. Deben medirse con el staging portable real antes de cambiarlos.
- No deben eliminarse validación SHA-256, verificación remota, Current/Previous, ni la generación anterior.

## Papel de ManualRecovery

La fuente canónica para sincronizar/restaurar entre PCs es el paquete inmutable verificado más commit y Current/Previous CAS. `OpenPackageAsync` se usa para reconstruir; no requiere la carpeta de recuperación manual. Por tanto, para disponibilidad entre PCs, ManualRecovery no es requisito técnico de T2.

Pero pasarla a background sí cambia una garantía temporal: después de T2 existiría una sola ruta remota canónica verificada más la recuperación manual N anterior, no una nueva copia manual N+1 terminada. Eso conserva seguridad canónica y capacidad de reanudar/reparar desde el paquete, pero no es idéntico al contrato actual de redundancia terminada antes de completar la operación. Con el requisito de no reducir absolutamente ninguna garantía, **no se recomienda desacoplarla todavía**.

Un diseño seguro futuro requeriría un journal explícito de recovery con estado `Building`, identidad de la revisión canónica, staging inmutable, fingerprint/hash verificados y promoción lógica solo tras verificación. Un reinicio/reconexión reanudaría esa misma revisión; un fallo o corrupción conservaría N; nunca se declararía N+1 manual como actual antes de la promoción. También requeriría tests de los cortes y de PC B que pide N+1 mientras recovery está pendiente. No está implementado en esta fase.

## Conclusión

T2 de 21,76–22,68 s para cambios pequeños queda muy cerca pero fuera del objetivo 5–20 s. Reducir solo bytes no basta, porque el paquete canónico sigue siendo completo y hay varias rondas Drive antes de CAS. Si se separara la recuperación manual, T2 no mejoraría por sí solo en este perfil (ya ocurre antes del fallback); bajaría principalmente T3. Para hacer T2 de 5–20 s alcanzable se necesita medir y optimizar el paquete canónico, commit/listado/historial y sus rondas de Drive, manteniendo todas las verificaciones. El siguiente cambio recomendado es instrumentar el flujo portable `Prepare/Promote` con un fixture que realmente cumpla `PortableSavePath`, y solo después probar caché por operación de inventario/IDs con chaos de recovery.

## Evidencias

- `Codigo/artifacts/cloud-recovery-profile-20260915/current-02/measurements.json`: sonda PASS, limpieza cero.
- `Codigo/artifacts/cloud-recovery-profile-20260915/current-02/probe-result.json`: `PendingIds: []`.
- `recovery-profiler-local-v3.trx`: 2 PASS.
- `recovery-profile-real-v3.trx` y `v4`: 1 FAIL esperado de instrumentación portable; ambos con limpieza cero y no incluidos como éxitos.
