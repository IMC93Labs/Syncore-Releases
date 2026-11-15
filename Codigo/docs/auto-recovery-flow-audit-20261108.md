# Auditoría del flujo de recuperación automática

Base exacta: candidata local `test-release-20261108-drive-adversarial`, versión 2.2.5, motor SHA-256 `406DBD9F7B61662F9BA51F0565077F6CA85D95A87C52BECAE82F22FBF500D77D`. Nueva candidata: `artifacts/test-release-20261108-auto-recovery-flow/SynCore.exe`. Solo se sustituye la DLL de infraestructura y se actualiza la documentación de integridad del paquete.

Se revisó el recorrido completo: arranque y reanudación, detección de corrupción, intención durable, autorización, espera, reparación exacta, comprobación posterior, auditoría histórica y retirada del aviso. No se analizaron estética ni funciones ajenas a las partidas.

## Correcciones del flujo

- El agente vuelve a intentar una recuperación inicial fallida, incluso si el motor devolvió un resultado parcial sin lanzar excepción. Solo repite la recuperación completa mientras exista esa obligación; mantiene los ciclos normales de descargas y cola. Serializa los reintentos y cierra sus diagnósticos también al cancelar durante el arranque.
- Una intención moderna creada sin evidencia de credenciales puede continuar tras la primera autorización confirmada. Los registros antiguos sin evidencia suficiente conservan su bloqueo de escritura.
- Los trabajos terminales reconocen una restauración exacta hecha por otro PC mediante comprobación de solo lectura. El sondeo tiene una espera durable de dos minutos, respeta el presupuesto original, admite correcciones del reloj y nunca utiliza una autorización antigua para escribir. También reconoce la interrupción entre guardar el presupuesto terminal y actualizar el estado del trabajo.
- La auditoría histórica verifica la identidad completa de Current y Previous antes de publicar sus marcas. Una relectura adicional del motor comprueba esa identidad y usa el watchdog antes de retirar el aviso. No cambia los archivos locales, la versión local o una sesión Playing.
- Un aplazamiento recuperable de la reparación interna mantiene recuperable la auditoría que la espera, en vez de convertir un HTTP503 en corrupción terminal. El reloj de reintento se comparte entre ambas capas.
- La auditoría padre reconoce el progreso de los trabajos verificados desde su registro durable. Su revisión incorpora esa evidencia; continúa aunque el arranque haya consumido el resultado o se reinicie entre fases. No depende de una notificación en memoria ni reinicia indiscriminadamente los presupuestos. El progreso ya realizado antes de un error se registra con ese error para respetar la espera posterior.
- Después de verificar la nube se retira únicamente su aviso pendiente, mediante actualización condicionada a la revisión local. La copia auxiliar queda pendiente hasta verificarse realmente. Una fuente local ausente conserva la intención de reparación para reconocer una restauración externa, sin inventar bytes ni restaurar una versión anterior encima de la partida.
- Repetir la preservación de una copia local desconocida reutiliza el conflicto abierto correspondiente; no genera conflictos duplicados por repetir el flujo.

## Pruebas

39 casos nuevos con agente y motor reales, SQLite y paquetes reales, procesos controlados y proveedores sintéticos. Cubren fallos iniciales globales y parciales, cancelación, proceso vivo, llamadas concurrentes, permisos recuperados, restauración externa, fuentes ausentes, cambios de HEAD, reparación histórica parcial, HTTP503 repetidos, reinicio, retrocesos de reloj y conservación exacta de las partidas.

Contra la DLL anterior exacta, la selección inicial de 24 casos reprodujo 14 fallos y 10 controles correctos. La selección ampliada de 27 reprodujo 15 fallos y 12 controles. Son variantes de varios defectos, no 15 defectos independientes. La propagación del reloj inyectado permitió verificar los tiempos sin esperas reales; con el reloj de producción ambas capas ya usaban el reloj del sistema.

Las primeras ejecuciones dirigidas conservaron un fallo de integración histórica: al corregir la propagación de errores, apareció un reintento inmediato por no atribuir al presupuesto el progreso parcial anterior al fallo. Se corrigió esa asociación manteniendo la aserción de espera y las comprobaciones de bytes. La evidencia intermedia se conserva.

## Validación final

**1302 pruebas de regresión y 674 contra las DLL exactas del paquete, todas correctas.** Ambas selecciones incluyen los 216 casos dirigidos, con 39 casos nuevos, y conservan todos los de la auditoría anterior. Las selecciones se solapan. También pasan 35 puntos de cierre forzado y 16 cierres de escritores concurrentes: **51 procesos interrumpidos y recuperados**. Compilaciones sin errores ni advertencias. Se conservan 2497 archivos de la candidata anterior por hash. Motor SHA-256: `AD25385174546427CE18DA9A234FEF21DCBD6C84226483E9D55C8946A224A7DD`. Evidencia en `artifacts/auto-recovery-flow-audit-20261108/`.

## Límites

Todo utiliza partidas y servicios sintéticos; no se han usado credenciales, partidas ni Drive reales. No se ha instalado ni publicado en GitHub. Sigue pendiente la comprobación con dos equipos físicos y Drive real. Los conflictos auténticos entre avances distintos y la ausencia de una fuente exacta mantienen sus copias y el bloqueo seguro correspondiente.
