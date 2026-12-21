# ADR-025: Carga de imágenes con almacenamiento local

## Estado

Aceptado — Implementa ADR-014 con las diferencias que se detallan abajo.
La migración asociada está incorporada y **sin aplicar** ([detalle](../architecture/image-storage-migration-proposal.md)).

## Fecha

2026-12-20

## Contexto

Hasta ahora el sistema solo guardaba URLs que el cliente entregaba (`POST /branches/{id}/images`, `logoUrl` de
establecimiento). No existía carga de archivos, almacenamiento ni publicación de archivos estáticos. ADR-014 pide que
los binarios no vivan en SQL Server y que cada imagen tenga `StorageKey` y `MimeType`.

## Decisión

1. **Proveedor inicial: disco local**, detrás del puerto `IImageStorage` (Application). La implementación
   `LocalImageStorage` (Infrastructure) puede sustituirse por un almacenamiento de objetos sin tocar los casos de uso.
2. **Directorio persistente y configurable**, independiente del directorio de publicación de IIS; la configuración se
   rechaza si apunta dentro de él.
3. **Reutilizar el modelo existente**: `BranchImage`/`ImagenesSede` y `Establishment.LogoUrl`. Se agregan columnas nulas
   `ClaveAlmacenamiento`, `TipoMime` (imagen) y `LogoClaveAlmacenamiento` (establecimiento). Las URL externas existentes
   conservan esos campos en `NULL` y siguen funcionando.
4. **Sin dependencias nuevas de imagen.** `ImageInspector` valida la firma y la estructura de JPEG, PNG y WebP con
   código propio (ver «Alternativas»).
5. **Un único camino para la imagen principal**: `BranchImageRegistration` aplica la regla tanto al registro por URL
   como a la carga de archivos; `SetPrimary` toma el mismo bloqueo por sede.
6. **Publicación acotada**: solo la carpeta `public`, solo `.jpg`, `.png` y `.webp`, con `nosniff` y una política de
   contenido que prohíbe cualquier recurso. Sin listado de directorios ni ejecución.
7. **Eliminación lógica**, como hasta ahora. No hay borrado físico definitivo ni limpieza masiva en esta entrega.

## Diferencias entre el modelo existente y ADR-014

| ADR-014 | Implementación | Motivo |
|---|---|---|
| `BranchMediaGallery` como agregado raíz; `BranchImage` interna | `BranchImage` sigue siendo una entidad independiente | El código, los repositorios y los contratos JSON ya existen. La garantía que ADR-014 buscaba (una principal, orden coherente) se obtiene con un bloqueo por sede en el registro compartido |
| `PublicUrl` como propiedad | Se conserva `Url` | Es el campo existente y el contrato público. Es derivable de `StorageKey` + `PublicBaseUrl` |
| `Status` | `IsActive` | Ya existente |
| `StorageKey` inmutable | `StorageKey` se pone en `NULL` si la URL cambia por el endpoint JSON | Ese endpoint permite cambiar `Url`; una clave que ya no corresponde a la URL sería falsa |
| `MimeType` obligatorio | Opcional (nulo en URL externas) | Compatibilidad con registros existentes |
| Orden único por sede | No se impone | Hoy no hay restricción y el reordenamiento JSON admite empates |

La convergencia total con ADR-014 (agregado `BranchMediaGallery`) queda como decisión futura; nada de esta entrega la
impide.

## Seguridad de archivos

- Solo JPEG, PNG y WebP. Se valida la **extensión**, la **firma**, la **estructura** y la **integridad** del contenido.
  El nombre y el `Content-Type` del cliente nunca deciden nada.
- PNG: cada fragmento con su CRC, y el flujo zlib se descomprime y se contrasta, línea a línea, con las dimensiones
  declaradas. JPEG: marcadores hasta el fin de imagen con cuadro y barrido. WebP: contenedor con tamaños coherentes.
- Se rechazan GIF, SVG, HTML, ejecutables y WebP animado, y los archivos con datos añadidos tras el final de un PNG.
- Nombre del archivo generado por el servidor (identificador + extensión canónica); la clave es una ruta relativa de
  segmentos `[A-Za-z0-9._-]` y la ruta física resultante se comprueba contra el directorio autorizado.
- Escritura atómica: se escribe en `tmp` y se mueve a `public` sin sobrescribir. Si la persistencia falla después de
  guardar, el archivo se retira. Si ese retiro falla, queda un archivo huérfano sin referencias y con nombre no
  adivinable, y se registra un error.
- Límites: tamaño, píxeles, lado máximo, formatos e imágenes activas por sede, todos configurables y acotados.

## Alternativas consideradas

**Biblioteca de imágenes (ImageSharp, SkiaSharp, Magick.NET).** Descartadas por ahora. ImageSharp usa la licencia
*Six Labors Split*, que obliga a una licencia comercial en cuanto el proyecto la requiera; SkiaSharp y Magick.NET
arrastran binarios nativos que complican el despliegue en IIS y aumentan la superficie de ataque. A cambio de no
incorporarlas **no se decodifican los píxeles de JPEG y WebP, no se reencoda la imagen y se conservan los metadatos
EXIF** (por ejemplo, la ubicación GPS de una fotografía). La mitigación de publicación (`nosniff`, solo tipos de
imagen, sin ejecución) cubre el riesgo de interpretación. Si se exige reencodar o quitar metadatos, `IImageInspector`
permite sustituir la implementación por una biblioteca sin tocar el resto.

**Índice único «una principal por sede» en la base.** Descartado: SQL Server comprueba la unicidad sentencia a
sentencia y el cambio de principal (desmarcar la anterior y marcar la nueva) se guarda en un solo `SaveChanges`, cuyo
orden de `UPDATE` no está garantizado; el índice haría fallar el cambio legítimo. Lo demostró la prueba existente
`SetPrimary_Transactional_Change`, que sigue vigilándolo. La garantía es el bloqueo por sede (`sp_getapplock`, de
sesión, con espera finita).

## Consecuencias

- Los endpoints JSON conservan su contrato. El de registro por URL **no** se limita en cantidad (no consume disco).
- `GET /branches/{id}/images` deja de estar contenido y exige `branches:manage-images` con cobertura de la sede.
- Dos errores HTTP nuevos en el mapeo común: 413 (`PayloadTooLarge`) y 415 (`UnsupportedMediaType`).
- El modelo EF incluye columnas nuevas: **la migración debe aplicarse antes de desplegar el código**.
- Limitaciones conocidas: archivos huérfanos tras un fallo del proceso o del retiro; el logo anterior no se elimina; las
  imágenes inactivas siguen siendo accesibles por su URL (no adivinable) hasta que exista el borrado físico; el
  `GET` administrativo solo lista imágenes activas, por lo que reactivar una imagen requiere conocer su identificador.

## Actualización (2026-12-21): carga abierta a cualquier cuenta activa

### Decisión

Las dos cargas (`POST …/images/upload` y `PUT …/establishments/{id}/logo`) las puede hacer **cualquier persona
autenticada con cuenta activa**, sin permiso administrativo. Es lo único que cambia en la autorización.

1. **Permiso base `media:upload-images`.** Se resuelve por identidad válida y cuenta activa, como los permisos
   `profiles:*`: no se almacena, no se asigna a roles y no otorga ninguna capacidad de gestión. La política del `Gate`
   es ese permiso. «Activa y con correo verificado» es una sola condición: un token solo existe para cuentas
   activas (`Unverified`, `Suspended` y `Deleted` no inician sesión), y el evaluador rechaza (401) el token de una cuenta
   que deja de estar activa o cuya versión de seguridad cambió.
2. **Decide el `Gate`, y los manejadores lo vuelven a comprobar.** No hay un recurso con dueño sobre el que el
   `Behavior` pueda razonar, así que los comandos no declaran requisitos de acceso. Cada manejador consulta de nuevo el
   permiso base (`EvaluateAccessAsync`) y falla cerrado: no depende de que el `Gate` se haya ejecutado.
3. **La gestión sigue protegida.** `PUT/PATCH …/images/…`, `POST …/images` (URL externa), `GET …/images`,
   `PUT /establishments/{id}` y el cambio de estado conservan su permiso y su alcance. No existe eliminación.
4. **Cargar no es gestionar.** `isPrimary` y `sortOrder` solo se respetan si quien carga tiene
   `branches:manage-images` con cobertura de **esa** sede; para el resto se ignoran, y la primera imagen de una galería
   vacía no pasa a ser principal. Así el contenido nuevo no puede desplazar a la imagen elegida por la administración.
5. **Límite de frecuencia por persona**: 10 cargas por 15 minutos (`RateLimiting:ImageUpload`), clave `sub` del
   token validado, compartido por galería y logotipo, contando también los intentos rechazados. Responde 429 con
   `Retry-After`.
6. **Auditoría de cada carga** en `EventosSeguridad` (`ImageUploaded` / `LogoUploaded`) con la persona, el recurso y
   el formato y tamaño, **en la misma transacción** que el cambio.
7. Se mantienen todas las validaciones de formato, tamaño, contenido, píxeles y máximo de imágenes activas por sede.

### ¿Hace falta una migración? **No.**

| Necesidad | Solución | Migración |
|---|---|---|
| Permiso nuevo | Permiso **base**: solo existe en el catálogo en código; las filas de `Permisos` y `RolPermisos` no cambian | No |
| Registrar quién cargó | Tabla existente `EventosSeguridad` (`TipoEvento` es `varchar(100)` sin restricción `CHECK`; `ActorUsuarioId` y `RecursoTipo/RecursoId` ya existen) | No |
| Límite por persona | En memoria, como las demás políticas | No |

**Alternativa que sí exigiría una migración (no implementada):** una columna `SubidaPorUsuarioId uniqueidentifier NULL`
(con clave foránea a `Usuarios`) en `ImagenesSede`, para que la autoría sea una propiedad de la imagen. Solo se
justificaría si se quiere, por ejemplo, que cada persona pueda retirar **sus** imágenes o moderar por autor con una
consulta directa sobre la galería. Hoy la autoría se consulta en `EventosSeguridad` y es suficiente para auditar. No
se incorpora sin una decisión expresa.

### Riesgos que esta decisión introduce

Detalle y mitigaciones operativas en [`image-storage-setup.md`](../operations/image-storage-setup.md#3-riesgos-pendientes):
cualquier cuenta activa puede **reemplazar el logotipo de cualquier establecimiento** y **ocupar los cupos de imágenes
de cualquier sede**; el contenido es **público de inmediato** y no hay moderación previa; el límite por persona se
evade con varias cuentas (el registro móvil no tiene limitador propio) y es **por instancia**; no hay cuota global de
disco.

## Riesgos pendientes y puesta en marcha

Los riesgos aceptados (metadatos EXIF sin eliminar, ausencia de recodificación, archivos huérfanos y concurrencia real
en SQL Server sin ejercitar) y la configuración exacta para ejecución local e IIS están en
[`docs/operations/image-storage-setup.md`](../operations/image-storage-setup.md).
