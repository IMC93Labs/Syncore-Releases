# RC11 — A04 / A05

Baseline protegido: RC10, `4ba4a95ceec71b1c573931fc7e5b6083dd4935b5`.

A04: `GameLauncherService` conserva el Game recibido al iniciar. Su cierre
pasaba esa instantánea a `GameSessionRepository.CompleteAndApplyAsync`, que
reemplazaba Name/Json de la ficha, perdiendo cambios posteriores.

La solución está localizada en esa transacción SQLite: lee la sesión persistida
y la ficha vigente, suma exclusivamente Duration y el contador de sesiones,
actualiza LastPlayedUtc sin retroceder y ModifiedUtc, y guarda la sesión y sus
estadísticas de manera atómica. La instantánea recibida solo identifica el juego;
no se persisten sus campos. La marca PlayTimeApplied persistida impide sumar dos
veces o reescribir la ficha después de un cierre duplicado. No cambia el tracking,
el lanzamiento ni CompleteSessionAsync del motor de partidas.

A05: cada refresh podía publicar al terminar, sin comprobar si otra petición ya
había comenzado. Además, el refresh individual de salud insertaba directamente
una ficha, ignorando la búsqueda, filtro y orden actuales.

MainViewModel utiliza una generación creciente compartida. SearchText, categoría,
filtro y orden inician una generación; los refresh generales, de sesión y salud
capturan la suya al entrar y la conservan al construir la proyección de biblioteca.
Antes de publicar Games/LibraryGames/FavoriteGames/RecentGames o un error de
consulta se comprueba que siga vigente. Una operación antigua no obtiene una
generación nueva al continuar después de un await. La salud sigue comprobándose
automáticamente y solo para el juego afectado; su presentación utiliza la consulta
actual y la misma protección de generación, en lugar de insertar una fila a mano.
Si los IDs y su orden no cambian, sustituye solo la fila afectada mediante el
evento Replace que consume Console en RC5; las otras filas se conservan.

Los tests A04 ejecutan lanzamientos con runtime fake y completan por evento, o usan
sesiones en una base SQLite temporal. Cubren favorito, nombre/orden, metadata e
imágenes, estadísticas, dos cierres próximos y cierre duplicado. Los tests A05
retienen respuestas con TaskCompletionSource, fuerzan B antes de A y C antes de
B/A, y comprueban búsqueda, filtro, orden, categoría, errores tardíos y refresh
de sesión/salud frente a una búsqueda posterior. También verifican que la salud
vigente siga presentándose. No necesitan esperas largas ni procesos de juego reales.

Publicación: se reutiliza sin cambios el código del publicador y del paquete RC10;
solo el valor Release de su configuración pasa a `v1.1.0-rc11`. Tras tests y commit
cerrado se ejecuta `publish_portable.py --release v1.1.0-rc11 --source-commit <HEAD>`.
Los outputs siguen ignorados en Git. El helper/broker y su runtime siguen fijados
byte a byte al componente RC9. No se modifica el servicio instalado ni RC10.

Fuera del cambio: SAVE/CLOUD, OAuth RC8, ownership/UAC/broker RC9, updater RC10,
presencia/haptics RC7, startup RC6, A06/A07, batería, lifecycle del mando y RTSS.
