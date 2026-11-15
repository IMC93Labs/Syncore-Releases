# Especificación maestra de GameSync Hub

## Identidad y principios

GameSync Hub — **Tus juegos, tus partidas, un solo lugar.** Aplicación Windows local-first para biblioteca, lanzamiento, gestión segura de partidas, sincronización entre equipos y experiencia de escritorio/fullscreen. La protección contra pérdida de partidas prevalece sobre conveniencia, velocidad y automatización. Toda operación peligrosa debe ser explícita, previsualizable, auditable, reversible y verificada.

## Primer arranque

El login nunca forma parte del instalador. El flujo futuro es: bienvenida; almacenamiento; conexión opcional con Google Drive; opciones; análisis expresamente autorizado; revisión; importación confirmada; finalización. Las opciones son independientes: juegos instalados, accesos directos, carpetas de saves, catálogo local, SaveSyncGUI y metadatos. Nada empieza hasta pulsar **Analizar**. En 0.1.0 solo Legacy es Read Only funcional; los descubrimientos generales son Mock.

## Biblioteca

Cada juego tiene ID estable, nombres y descripción; `.exe`, `.lnk` o URI; argumentos, directorio de trabajo y proceso; instalación/favorito; categorías, géneros, desarrollador, editor y lanzamiento; mando; portada, fondo, logo e icono; última ejecución, tiempo seguido/importado; perfil de saves y sincronización. El lanzamiento y seguimiento real quedan para fases posteriores.

## Motor futuro de saves

`Ruta del juego → junction → caché local GameSync Hub → snapshot verificado → cola de sincronización → almacenamiento remoto`.

El juego no escribe directamente en la nube. Antes de cambiar estructura se captura inventario, se valida la ruta, se crea copia preventiva, se verifica contenido/hash y solo entonces se conmuta. Una interrupción debe dejar un estado recuperable y un evento auditable. En Fase 1 junctions y snapshots son Dry Run.

## Offline y conflictos

Los saves permanecen locales y jugables sin Internet. La cola conserva cambios hasta recuperar conectividad. Si dos dispositivos divergen desde el mismo snapshot se conservan ambas ramas, nunca se sobrescribe automáticamente, se visualiza la bifurcación y el usuario elige; antes de restaurar o cambiar rama se crea una copia preventiva verificada.

## Almacenamiento

- Carpeta local: proveedor base.
- Google Drive para escritorio: carpeta local sincronizada, sin asumir disponibilidad remota.
- Google Drive API: OAuth de escritorio por navegador, futuro.

Tokens nunca se guardan en texto plano. El funcionamiento offline no depende de autenticación activa.

## Catálogo de rutas

Usa plantillas portables (`%APPDATA%\Juego`, `%LOCALAPPDATA%\Juego\Saved`, `%USERPROFILE%\Documents\My Games\Juego`, `{GameInstallDirectory}\Save`). Nunca publica rutas personales absolutas. El catálogo comunitario será opcional, desactivado, revisable y anonimizado; no contendrá saves, identidad, correo, máquina, ruta absoluta, tokens u horas. Solo propone rutas: jamás crea junctions.

## Auditoría y logs

Los logs técnicos rotan y diagnostican; el audit trail es permanente, append-only, encadenado por SHA-256, exportable completo o con rutas redactadas. Ninguno almacena tokens, credenciales ni contenido de saves.

## Interfaz

Modo escritorio: Dashboard, biblioteca, perfiles, importación, asistente, auditoría, ajustes, preview consola y acerca de. El futuro Fullscreen tendrá Inicio, Recientes, Favoritos, Biblioteca, Partidas, Sincronización, Ajustes y acciones de energía con confirmación. Debe ser navegable con controles WPF nativos y mando; el `hero-modo-consola.png` es solo referencia visual.

## Modo Demo

Se activa con `--demo`; usa raíz, SQLite y audit trail separados, datos ficticios y marca DEMO. No accede a datos normales, saves ni junctions, y distingue cada simulación.

## Roadmap

1. Base segura: arquitectura, persistencia, auditoría, validador, importación Read Only y mocks.
2. Biblioteca y detección limitada/autorizada.
3. Launcher, sesiones y modo consola navegable.
4. Motor real de saves con snapshots, rollback y pruebas de fallo.
5. Google Drive y catálogo comunitario privado por defecto.
6. Instalador, actualizaciones, accesibilidad y pulido.

## Requisitos no funcionales permanentes

Local-first; mínimo privilegio; sin telemetría; sin secretos; rutas portables; operaciones idempotentes; cancelación y asincronía; logs sin datos sensibles; transacciones; pruebas en temporales; compatibilidad Windows x64; accesibilidad por teclado y contraste AA; nunca mostrar éxito antes de verificar.
