# Motor estable — contrato de seguridad

La versión 0.3.16 publica un paquete solo después de verificar snapshot, paquete, identidad, tamaño y SHA-256. `Current` solo apunta a un commit verificable; `Previous` conserva la versión anterior cuando existe. Los commits y paquetes son inmutables, los conflictos preservan ramas y una recuperación reutiliza el mismo `OperationId`.

No se descarga ni sustituye un save activo o con progreso local pendiente. Un save modificado después de una interrupción bloquea la publicación del paquete anterior. Las sesiones sin cambios y los archivos excluidos no generan subida.
