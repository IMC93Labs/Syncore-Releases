# Viabilidad Sunshine / Moonlight — 2026-10-25

Análisis de solo lectura. No se inicia Sunshine, instala software, altera firewall, empareja dispositivos ni modifica producción.

Confirmaciones locales: Sunshine instalado versión 2026.906.222525; SunshineService detenido; ViGEmBus Running. No se presupone que la instalación existente pertenezca a SYNCORE ni se autoriza reemplazar su configuración.

Sunshine estable revisado: v2026.914.233613. system_tray permite ocultar icono/notificaciones; sunshine_name define el nombre anunciado. Configuración propia y administración localhost posibles. Emparejamiento se mantiene aprobado por PIN; no se eliminan autenticación ni certificados.

Entrada: Sunshine x360_buttons convierte HOME/MISC_BUTTON a XUSB_GAMEPAD_GUIDE; sticks/gatillos/botones se envían al mando virtual. Moonlight Android procesa KEYCODE_BUTTON_MODE y tiene emulación de Guide mediante combinaciones. No garantiza que cada TV entregue el botón físico. No implica validación física de Guide dentro de SYNCORE.

Defecto de integración potencial demostrado en código local: WindowsConnectedControllerSource.IsVirtual excluye VIGEM e HIDMAESTRO, y Read omite esos dispositivos para inventario/batería. El mando Moonlight/ViGEm no debe presentarse falsamente como físico ni excluirse ciegamente como si fuera nuestro mando reenviado. Requiere identidad/procedencia remota fiable, manteniendo exclusión de feedback del propio virtual. No basta eliminar el filtro. Rumble/Guide/autoentrada/desconexión e HidHide requieren prueba con dispositivo real.

Atajos: SYNCORE tiene Start+Select para PerformanceOverlay. Moonlight Android puede consumir esta combinación para emular Guide (según capacidades/configuración del mando); riesgo de comportamiento distinto y necesidad de validación sin cambiar el atajo local.

Coste/dependencias: Sunshine actual ofrece Virtual HID Driver de pago para funciones completas; fallback ViGEmBus gratuito, limitado a Xbox360/DS4 y EOL, no incluido ya por Sunshine. El SDK HIDMaestro de SYNCORE no es un reemplazo directo del backend de Sunshine. No se promete streaming remoto gratuito sin dependencias nuevas para todos los equipos. Evaluar licencias de redistribución de componentes y GPL-3.0 de Sunshine antes de empaquetar.

Prueba mínima pendiente (sin integración previa): versión fijada, configuración y aplicación ficticias aisladas; mando local en PC y luego mismo mando en cliente Moonlight; navegar Consola, abrir/cerrar Guide/ControlCenter dentro del juego, vibración, desconectar/reconectar cliente, ambos mandos presentes, slots independientes, ausencia de doble entrada. Comprobar audio/captura, latencia y retorno; no cerrar juego ni sincronización por corte de red. Usar inicio mediante SYNCORE y coordinador de lanzamiento existente, no ejecutar juegos directamente desde Sunshine saltando protección Cloud. Sin monitor apagado/Internet en primera fase.

Fuentes:
- https://github.com/LizardByte/Sunshine/blob/v2026.914.233613/docs/configuration.md
- https://github.com/LizardByte/Sunshine/blob/v2026.914.233613/src/platform/windows/input.cpp
- https://github.com/moonlight-stream/moonlight-android/blob/master/app/src/main/java/com/limelight/binding/input/ControllerHandler.java
- https://app.lizardbyte.dev/2026-08-16-introducing-libvirtualhid-and-virtual-hid-driver/
- https://app.lizardbyte.dev/2026-09-06-v2026.906.222525/

Conclusión: viable, con base documentada para operación discreta y transporte de Guide/mandos, pero integración no plug-and-play. Mando local: ruta existente potencialmente preservable sin duplicarlo; mando remoto: requiere adaptación específica de identidad y validación física. Ninguna garantía todavía de ambos recorridos en este equipo.
