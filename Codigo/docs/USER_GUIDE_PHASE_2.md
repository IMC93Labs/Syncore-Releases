# Guía de uso — Fase 2.2

La ventana principal abre maximizada, con controles nativos para restaurarla. La cabecera integra el logo horizontal con escalado de alta calidad; los filtros, formularios y filas compactas mantienen el tema oscuro y textos legibles.

## Biblioteca

Desde **Biblioteca** se puede buscar, ordenar, filtrar, editar, marcar favorito, asignar categorías, archivar/restaurar, retirar la instalación del equipo y eliminar únicamente el registro confirmado. **Próximamente** no lanza juegos.

**Añadir juego** admite EXE, LNK, URI o ficha sin ejecutable. Los metadatos se leen localmente y siempre se muestra una ficha editable. Una imagen puede mantenerse en su ubicación o copiarse, tras informar, a `%LOCALAPPDATA%\GameSyncHub\LibraryAssets\<GameId>`; Demo usa su raíz separada.

## Juegos detectados

**Analizar carpeta** revisa exclusivamente la carpeta elegida. **Incluir subcarpetas** está desactivado por defecto; al activarlo no sale del árbol autorizado ni sigue junctions. **Buscar en ubicaciones habituales** es una acción distinta y muestra antes sus fuentes permitidas. No se mezclan ambos alcances.

Cada búsqueda y **Reanalizar** sustituyen los candidatos temporales anteriores. **Limpiar resultados** pide confirmación y pone el contador a cero sin borrar Biblioteca, perfiles, archivos ni saves. El diagnóstico muestra archivos examinados, tipos y duplicados descartados, candidatos y errores.

Solo se inspeccionan EXE y LNK; BAT, CMD, documentos, instaladores, updaters y helpers quedan descartados. Las herramientas o aplicaciones generales no reciben confianza alta sin señales coherentes de juego.

Cada candidato debe revisarse. Para coincidencias se puede usar el registro existente, añadir otra edición, editar/revisar o ignorar. Al importar, los procesados desaparecen, los pendientes permanecen y Biblioteca se refresca inmediatamente; nunca se ejecuta el destino.

## Saves y Legacy

**Asociar save** valida y guarda una plantilla portable. Una ruta bloqueada se rechaza y una sospechosa exige confirmación. No mueve, copia ni renombra saves; no crea junctions ni snapshots.

SaveSyncGUI se lee con acceso de solo lectura respecto al origen. La revisión puede proponer conjuntamente juego, instalación y perfil, sin modificar Legacy.

## Privacidad y límites

Para una prueba segura abre **Ajustes → Modo de prueba → Reiniciar en modo Demo**, o usa un juego y carpeta temporales. Demo queda identificado en título, sidebar, Dashboard y Ajustes. Desde Demo se puede volver a normal o restablecer únicamente su raíz separada, nunca los datos normales.

Todo el análisis es local, sin telemetría ni envío de datos. No hay launcher, seguimiento de procesos, horas reales, junctions, snapshots, nube, OAuth, sincronización, metadatos online, restauración ni modo consola funcional en v0.2.2.
