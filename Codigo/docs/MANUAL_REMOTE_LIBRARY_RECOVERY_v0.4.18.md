# Validación manual — Recuperación de biblioteca v0.4.18

Use únicamente juegos y partidas de prueba. Antes de empezar, confirme que Google Drive está conectado y que la tarjeta muestra el `GameId` ya existente, no un juego duplicado.

## Escenario 1: reinstalar Game Sync Hub conservando juego y partida

1. Inicie con un perfil local limpio y conecte Google Drive.
2. Confirme el mensaje «Se ha encontrado tu biblioteca de Game Sync Hub».
3. Compruebe que el juego aparece como pendiente o no instalado.
4. Pulse «Configurar en este equipo»; si la ruta anterior se verifica, debe aparecer «Volver a enlazar».
5. Revise el EXE y la ruta de partida sugeridos.
6. Complete el relink y confirme que no se movieron archivos, no se creó otro enlace y el `GameId` no cambió.
7. Reinicie la aplicación y confirme que no hay duplicados.

## Escenario 2: juego reinstalado sin partida local

1. Instale el juego de prueba sin abrirlo o seleccione una ruta de partida inexistente.
2. Abra «Configurar en este equipo», seleccione el EXE y la ruta esperada.
3. Elija «Usar la partida de Google Drive».
4. Confirme que el paquete se descarga, verifica y restaura antes de crear el enlace de protección.
5. Inicie el juego y compruebe que carga la partida.
6. Confirme que la biblioteca indica «Instalado en este equipo» y «Todo sincronizado».

## Escenario 3: partida local diferente

1. Coloque una partida sintética distinta en la ruta local.
2. Abra el asistente y confirme «Hemos encontrado una partida en este equipo».
3. Pruebe por separado las opciones nube, local y ambas.
4. En cada variante confirme que la copia no elegida permanece en recuperación.
5. Con «Conservar ambas», confirme que no se publica Current ni se permite jugar sin una decisión clara.

## Fallos seguros

Durante una prueba sintética, interrumpa red o cierre la aplicación antes de publicar. Al reabrir, la operación debe seguir recuperable, no configurada y sin pérdida de la partida original. No pruebe fallos sobre saves reales.
