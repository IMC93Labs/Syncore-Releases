# Prueba manual real de Game Sync Hub v0.3.13

Esta prueba es deliberadamente escalonada. No borra `Partida principal/`. La Fase E solo puede ejecutarse después de revisar con el usuario las capturas de las fases anteriores.

## Fase A — Instancia única

1. Cerrar completamente cualquier Game Sync Hub.
2. Ejecutar v0.3.13.
3. Confirmar una sola ventana.
4. Confirmar un solo icono en la bandeja.
5. Pulsar una vez el icono.
6. Confirmar que solo enfoca la ventana existente.
7. Pulsarlo repetidamente.
8. Confirmar que no crea más ventanas.
9. Minimizar la aplicación.
10. Pulsar el icono.
11. Confirmar que restaura la misma ventana.
12. Cerrar la ventana manteniendo el agente.
13. Pulsar el icono.
14. Confirmar que abre exactamente una ventana.
15. Ejecutar el EXE varias veces.
16. Confirmar una única UI y un único agente.

PUNTO DE PARADA: no continuar si aparece una segunda instancia, ventana o icono.

## Fase B — Solo lectura de nube

1. Confirmar `FASE 3.13 · v0.3.13` y `v0.3.13 · Fase 3.13`.
2. Confirmar Google conectado.
3. Confirmar `Falta vincular el ejecutable`, si procede.
4. Confirmar `Sistema anterior detectado`.
5. Confirmar `Migración de nube pendiente` o `Pendiente de activación`.
6. Confirmar que no aparece `Todo sincronizado`.

PUNTO DE PARADA: no autorizar ninguna migración. Guardar capturas de Partidas y Nube automática.

## Fase C — Vinculación local sin Drive

1. Pulsar `Vincular instalación`.
2. Seleccionar exclusivamente el FakeGame o JuegoPrueba situado en `C:\GameSyncHub_Test`.
3. Revisar EXE final, argumentos y directorio de trabajo.
4. Confirmar que se utiliza el `GameId` de `Juego de prueba GameSync`, que contiene el SaveSet.
5. Confirmar que `JuegoPrueba` queda archivado, no eliminado.
6. Confirmar que favorito, categorías e icono se conservan.
7. No lanzar todavía el juego.

PUNTO DE PARADA: no continuar si el SaveSet cambia de `GameId` o desaparece algún registro.

## Fase D — Vista previa de migración

1. Pulsar `Revisar migración`.
2. Comprobar origen legacy y `generation-00000002`.
3. Comprobar ruta local, número de archivos y tamaño.
4. Comprobar hash local, hash legacy conocido y si coinciden.
5. Confirmar que se crearán `Datos/`, `Estado/`, `Conflictos/`, `.gshpack`, commit inicial y `CurrentPackage`.
6. Confirmar expresamente que `Partida principal/` no se borrará.
7. Pulsar `Cancelar`.
8. Confirmar que no cambió Drive, SQLite ni la partida.

PUNTO DE PARADA: enviar las capturas al usuario. No preparar ni ejecutar la migración real todavía.

## Fase E — Migración real

Solo después de revisar las capturas con el usuario y recibir autorización expresa:

1. Volver a `Revisar migración` y preparar el paquete local.
2. Confirmar que el estado es `Preparado para migrar` y que Drive aún no cambió.
3. Pulsar `Activar nuevo sistema` una sola vez.
4. Confirmar el aviso final.
5. Verificar `Datos/`, `Estado/`, `Conflictos/`, `.gshpack`, commit inicial y `CurrentPackage`.
6. Confirmar que `Partida principal/` y `generation-00000002` permanecen intactos.
7. Reiniciar Game Sync Hub y confirmar `Nube resiliente activa` y, solo si se cumplen todas las pruebas, `Todo sincronizado`.
8. Lanzar exclusivamente FakeGame, cerrarlo y comprobar que el agente asocia el journal al `GameId` correcto.

La migración de Google Drive real sigue pendiente hasta completar esta fase.
