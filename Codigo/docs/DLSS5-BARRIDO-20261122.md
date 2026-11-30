# DLSS 5 en juegos reales: barrido del 22/11/2026 (RTX 4070 Laptop)

Banco de pruebas: `Codigo/tests/SynCore.Infrastructure.Tests/Dlss5RealGameSweep.cs`. No hace nada salvo que se definan `SYNCORE_DLSS5_REAL_GAME` (exe) y `SYNCORE_DLSS5_LOG` (informe). Usa el camino de producción: preparar, lanzar, ON, 20 s, OFF.
Criterio de «funciona»: el servicio llega a `Active` con evaluaciones verificadas y vuelve a OFF. No prueba calidad visual ni FPS.

| Juego | API | Resultado |
|---|---|---|
| YAZS | DX11 | Funciona (14/14 ciclos) |
| ACE COMBAT 7 | DX11 | Funciona (60 evaluaciones) |
| End of Abyss | DX11 | Funciona (600 evaluaciones) |
| Project Wingman | DX11 | Funciona, con aviso de profundidad de otro tamaño (1707x960 frente a 2544x1432) |
| Tavern Keeper | DX11 (Unity) | ON correcto, pero el juego recrea el dispositivo a los ~5 s y se pierde el canal |
| GERONIMO | DX12 (UE) | No disponible: profundidad multimuestra (MSAA) que ReShade no puede leer |
| Metal Gear Solid Delta | DX12 (UE5) | **No concluyente.** En la prueba, ON → «Se perdió el canal verificado del renderer», pero se activó durante la carga. El propietario indica que en juego le funciona; el barrido no lo ha verificado. Ya tenía una instalación nativa previa que no se tocó |
| Entity: The Black Day | DX12 (UE5) | Ver abajo |
| The Sims 4 | DX11 | Nunca llega a «disponible» (canal sin verificar) |
| Forza Horizon 6, GTA V, RDR2, Project CARS 3, Ready or Not, Super Woden, Ground of Aces, The Precinct | — | Sin probar (anti-cheat, launcher o partida del usuario) |

## Hallazgos

1. **Juegos con DLSS propio (UE5).** El Feeder se niega a abrir un segundo contrato DLSS y pide activar DLSS en el juego (`native_dlss_ok=1` en `dlss5-feed.cfg` lo fuerza). Pruebas en Entity:
   - Feeder sin clave: llega a OFF disponible, pero el ON falla («No se confirmó NR real»).
   - Ruta nativa: instala bien, pero el ON no se confirma si el juego no tiene DLSS activo en su menú (0 evaluaciones).
   - Feeder con `native_dlss_ok=1`: el canal nunca se verificó. No se adoptó.
   Hace falta decidir cómo activar el DLSS del juego sin pasar por su menú, o cómo abrir el segundo contrato de forma estable.
2. **Detección de DLSS propio.** SYNCORE escanea la carpeta del exe, pero en Unreal el DLSS del juego está en `<raíz>\Engine\Plugins\...`. Escaneando la raíz, el motor recomienda `native` para Entity, MGS Delta y Ready or Not; escaneando la carpeta del exe recomienda `feeder`. Cambiar la raíz de escaneo cambia la ruta, así que no se hizo sin validar.
3. **Una preparación permanece tras cerrar el juego** (diseño actual: se revalida y se pone NR en OFF en cada lanzamiento). La restauración de originales es explícita. Una carpeta `_DLSS5_Backup` vacía tras restaurar se queda; es inocua.
4. **Estado lento.** En Entity con `native_dlss_ok=1`, cada refresco del estado tardó minutos. Conviene acotar los tiempos del refresco.

## Sin cambios de producción
Los experimentos 1 y 2 se revirtieron porque no se confirmaron con un juego real. Quedan los hallazgos y el banco de pruebas para continuar.
