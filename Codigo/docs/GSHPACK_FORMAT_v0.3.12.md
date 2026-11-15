# Formato `.gshpack` v0.3.12

Un `.gshpack` es un ZIP UTF-8 determinista con fecha ZIP fija y dos espacios de nombres:

- `manifest.json`: identidad y lista canónica.
- `data/<ruta-relativa>`: contenido completo restaurable; los directorios vacíos terminan en `/`.

El manifest usa `schemaVersion=1`, `GameId`, `SaveSetId`, `DeviceId`, `PackageId`, `CommitId`, `ParentCommitId`, `OperationId`, `CreatedUtc`, recuentos, tamaños y una entrada por archivo/directorio. Cada archivo incluye SHA-256 y tamaño. `ManifestHash` es SHA-256 sobre la serialización canónica sin el propio hash.

Las rutas usan `/`, nunca son absolutas y rechazan segmentos vacíos, `.`, `..`, barras inversas, nombres reservados de Windows, caracteres inválidos, duplicados sin distinguir mayúsculas y cualquier salida de la raíz. Se limitan a 100.000 entradas y 64 GiB extraídos. No se siguen reparse points.

La validación exige un solo manifest, correspondencia exacta entre entradas declaradas y ZIP, tamaños, hashes, identidad del juego/SaveSet y límites. La extracción se realiza únicamente después de validar y escribe en staging nuevo; un fallo elimina el staging, no la copia activa.

Las extensiones ya comprimidas se almacenan sin compresión; el resto usa compresión rápida. La integridad por hashes detecta corrupción, pero no es una firma criptográfica contra un atacante que controle simultáneamente datos y metadatos.
