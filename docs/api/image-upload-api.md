# API de carga de imágenes

Contratos de la carga de archivos de imagen de establecimientos y sedes. Complementa a los endpoints JSON
existentes, que **no cambian**. Decisiones y diferencias con el modelo documentado: [ADR-025](../adr/ADR-025-local-image-storage.md).

> **Antes de desplegar este código** hay que aplicar la migración `AddImageStorageMetadata` (incorporada, sin aplicar), ver
> [`image-storage-migration-proposal.md`](../architecture/image-storage-migration-proposal.md). El modelo del código
> incluye columnas nuevas y, sin ellas, fallan las consultas de imágenes y establecimientos.

## Resumen

| Endpoint | Cuerpo | Quién puede | Éxito |
|---|---|---|---|
| `POST /api/v1/branches/{branchId}/images/upload` | `multipart/form-data` | **Cualquier cuenta activa** (JWT válido) | `201` + `BranchImageResponse` |
| `PUT /api/v1/establishments/{id}/logo` | `multipart/form-data` | **Cualquier cuenta activa** (JWT válido) | `200` + `{ logoUrl }` |
| `GET /api/v1/branches/{branchId}/images` | — | `branches:manage-images` (sede, su establecimiento o Global) | `200` + `BranchImagesResponse` |

### Quién puede cargar

Las dos cargas están abiertas a **cualquier persona autenticada con cuenta activa**, sin permiso administrativo. «Activa»
es la única condición con la que existe un access token válido: una cuenta **sin verificar el correo**, suspendida o
eliminada no puede iniciar sesión, y si ya tenía un token, este deja de servir (401) en cuanto la cuenta deja de estar
activa o cambia su versión de seguridad (cambio de contraseña o de correo). La decisión la toma el permiso base
`media:upload-images`, que no se asigna a ningún rol y no otorga ninguna capacidad de gestión.

Lo que **sigue reservado** a quien tiene el permiso administrativo correspondiente (403 para el resto):

- Editar, reordenar, activar o desactivar una imagen y cambiar la principal (`PUT/PATCH …/images/…`).
- Registrar una imagen por URL externa (`POST …/images`) y consultar la lista administrativa (`GET …/images`).
- Editar el establecimiento por JSON (`PUT /establishments/{id}`, incluido `logoUrl`) y cambiar su estado.
- No existe ningún endpoint de eliminación.

**Quien no administra la sede carga, pero no gestiona:** en `POST …/images/upload`, `isPrimary` y `sortOrder` se
**ignoran** si la persona no tiene `branches:manage-images` con cobertura de **esa** sede (directa, de su establecimiento
o global): la imagen se agrega al final y no pasa a ser la principal, ni siquiera en una galería vacía. Quien sí
administra la sede conserva todas las reglas de abajo.

### Límite de frecuencia

Las dos cargas comparten un límite **por persona autenticada** (clave `sub` del token ya validado): **10 solicitudes cada
15 minutos** por defecto (`RateLimiting:ImageUpload:PermitLimit` y `WindowSeconds`). Cada solicitud cuenta, también las
rechazadas por formato, tamaño o contenido. Al superarlo responde `429` sin cuerpo y con la cabecera `Retry-After`. Es
un limitador en memoria por instancia: se reinicia con el proceso y no se comparte entre instancias.

### Registro de quién cargó

Cada carga exitosa deja un evento en `EventosSeguridad` (**sin migración**: usa la tabla existente), guardado **en la
misma transacción** que la imagen o el cambio de logotipo: se guardan los dos o ninguno, y una carga rechazada no deja
registro.

| Dato | Imagen de sede | Logotipo |
|---|---|---|
| `TipoEvento` | `ImageUploaded` | `LogoUploaded` |
| `Resultado` | `Succeeded` | `Succeeded` |
| `ActorUsuarioId` | la persona autenticada | la persona autenticada |
| `RecursoTipo` / `RecursoId` | `BranchImage` / id de la imagen | `Establishment` / id del establecimiento |
| `Detalle` | `branch={id};format=png;bytes=1234` | `format=png;bytes=1234` |

No se registra el nombre del archivo, su contenido ni rutas. Además se escribe una línea de log estructurado con la
persona y el recurso. Consulta: `SELECT … FROM EventosSeguridad WHERE TipoEvento IN ('ImageUploaded','LogoUploaded')
AND ActorUsuarioId = @usuario ORDER BY FechaEvento DESC`.

`GET …/images` estaba **contenido** (`Lyria.Contained`: 403 para todos). Se habilita con el permiso de gestión de
imágenes porque quien administra la galería necesita verla y no existe un permiso de lectura en el catálogo. Sigue
devolviendo solo imágenes activas. La galería pública no cambia.

## `POST /api/v1/branches/{branchId}/images/upload`

Campos del formulario:

| Campo | Tipo | Obligatorio | Descripción |
|---|---|---|---|
| `file` | archivo | sí | JPEG, PNG o WebP |
| `alternativeText` | texto | no | Hasta 500 caracteres |
| `isPrimary` | booleano | no (`false`) | Si es `true`, reemplaza a la principal actual. **Solo se respeta si quien carga administra la sede** |
| `sortOrder` | entero ≥ 0 | no | Si se omite, se agrega al final. **Solo se respeta si quien carga administra la sede** |

Reglas (para quien administra la sede; el resto, ver «Quién puede cargar»):

- Si la sede no tenía imagen principal activa, la imagen cargada pasa a serlo aunque no se pida.
- Cambiar la principal se hace en la misma operación y bajo el mismo bloqueo por sede que `PATCH …/primary`.
- La sede admite como máximo `MaxActiveImagesPerBranch` imágenes **activas** (10 por defecto). Las inactivas no cuentan.
- `fileName` de la respuesta es solo para mostrar: se descartan rutas y caracteres de control, y la extensión es la
  del formato detectado. El archivo se almacena siempre con un nombre generado por el servidor.

Respuesta `201` (cabecera `Location` apunta a `GET …/images`):

```json
{
  "id": "6f1d…",
  "url": "https://api.lyria.example/media/branches/cccccccc-…/6f1d….webp",
  "fileName": "fachada.webp",
  "alternativeText": "Fachada del local",
  "isPrimary": true,
  "sortOrder": 0,
  "isActive": true
}
```

Ejemplo:

```bash
curl -X POST "$API/api/v1/branches/$BRANCH/images/upload" \
  -H "Authorization: Bearer $TOKEN" \
  -F "file=@fachada.jpg" -F "alternativeText=Fachada" -F "isPrimary=true"
```

## `PUT /api/v1/establishments/{id}/logo`

Campo `file` (JPEG, PNG o WebP). Reemplaza el logotipo. Cada reemplazo genera una **URL nueva** (así ninguna caché sirve
el logo anterior); el archivo previo no se elimina.

```json
{ "logoUrl": "https://api.lyria.example/media/establishments/eeeeeeee-…/logo/3a9c….png" }
```

`PUT /api/v1/establishments/{id}` (JSON) sigue permitiendo fijar un `logoUrl` externo. Si cambia la URL del logo, el
sistema deja de considerarlo un archivo propio (`LogoClaveAlmacenamiento` se pone en `NULL`).

## Errores

Todos como `ProblemDetails` con `code`. Ninguno revela rutas físicas ni detalles internos.

| Código HTTP | `code` | Causa |
|---|---|---|
| 400 | `Image.FileRequired` | Falta el campo `file` o está vacío |
| 400 | `Image.Corrupted` | Firma válida, pero el archivo está incompleto, alterado o es incoherente |
| 400 | `Image.DimensionsNotAllowed` | Supera los píxeles máximos (40 MP) o un lado de 16 383 px |
| 400 | (validación) | `alternativeText` demasiado largo, `sortOrder` negativo, identificador inválido |
| 401 | — | Sin token, token vencido o falsificado, cuenta no activa (sin verificar, suspendida o eliminada) o versión de seguridad desactualizada |
| 404 | `EstablishmentBranch.NotFound` / `Establishments.NotFound` | La sede o el establecimiento no existe |
| 409 | `BranchImage.LimitReached` | La sede ya tiene el máximo de imágenes activas |
| 413 | `Image.TooLarge` | El archivo supera `MaxFileSizeBytes` (se rechaza antes de leer el cuerpo si `Content-Length` lo delata) |
| 415 | `Image.UnsupportedFormat` | No es JPEG, PNG ni WebP (GIF, SVG, HTML, ejecutables, WebP animado…), o la extensión no está permitida |
| 415 | `Image.ExtensionMismatch` | La extensión declarada contradice el contenido real (por ejemplo, un PNG llamado `.jpg`) |
| 429 | — | Se superó el límite de cargas por persona; ver la cabecera `Retry-After`. Sin cuerpo |
| 503 | `Image.StorageUnavailable` | Almacenamiento no configurado o sin acceso al disco |
| 503 | `BranchImage.GalleryBusy` | Otra operación retuvo el bloqueo de la galería más de 5 s; reintentar |

Un archivo rechazado, o una operación que falla después de guardar el archivo, **no deja nada publicado ni
referenciado**: el archivo se retira y no se escribe ninguna fila.

## Lectura pública (sin cambios de contrato)

`GET /api/v1/public/establishments` y `GET /api/v1/public/establishments/{slug}` devuelven `logoUrl`,
`primaryImageUrl` y `branches[].images` con los mismos campos de siempre. No se expone `StorageKey` ni `MimeType`.

`primaryImageUrl` del listado es ahora **determinista** cuando hay varias sedes con imagen principal: se elige la de
menor `sortOrder`, luego la más antigua y, como desempate final, la de menor identificador. Solo cuentan sedes
activas e imágenes activas.

Las imágenes anteriores a esta función (URL externa, sin clave de almacenamiento) se siguen devolviendo igual.

## Configuración (`ImageStorage`)

No se modifica ningún `appsettings`: se define por variables de entorno o por el archivo de cada ambiente.
**Sin `Directory` y `PublicBaseUrl` la API arranca igual**, no publica archivos y los endpoints de carga responden 503.

| Clave | Predeterminado | Descripción |
|---|---|---|
| `ImageStorage:Directory` | — | Ruta **absoluta** del almacenamiento. Debe estar **fuera** del directorio de publicación de IIS |
| `ImageStorage:PublicBaseUrl` | — | URL pública absoluta `http(s)`. Su ruta es la que la API publica (p. ej. `/media`); sin ruta, otro host sirve los archivos |
| `ImageStorage:MaxFileSizeBytes` | 5 242 880 (5 MB) | Tope absoluto 20 MB |
| `ImageStorage:AllowedFormats` | `jpeg`, `png`, `webp` | Solo puede restringir; valores desconocidos se ignoran |
| `ImageStorage:MaxActiveImagesPerBranch` | 10 | Tope absoluto 50 |
| `ImageStorage:MaxImagePixels` | 40 000 000 | Tope absoluto 100 000 000 |
| `RateLimiting:ImageUpload:PermitLimit` | 10 | Cargas por persona y ventana (galería y logotipo comparten el cupo) |
| `RateLimiting:ImageUpload:WindowSeconds` | 900 | Duración de la ventana (15 minutos) |

```text
ImageStorage__Directory=D:\LyriaData\imagenes
ImageStorage__PublicBaseUrl=https://api.lyria.example/media
```

Valores iniciales: **5 MB** cubre una fotografía de teléfono de 12 MP (2–4 MB en JPEG) y acota la memoria por
solicitud, porque el archivo se analiza completo en memoria; **10 imágenes activas por sede** es una galería razonable
y acota el disco. Se añadió un límite de **píxeles** (40 MP) que no estaba en la propuesta: un archivo pequeño puede
declarar dimensiones enormes (bomba de descompresión) y el tamaño en bytes no lo detecta.

### Estructura en disco

```text
{Directory}\public\   ← lo único que se publica por HTTP
    branches\{branchId}\{imageId}.{jpg|png|webp}
    establishments\{establishmentId}\logo\{guid}.{jpg|png|webp}
{Directory}\tmp\      ← escritura temporal; nunca se publica
```

La identidad de cada archivo es su `StorageKey` relativo (`branches/{branchId}/{imageId}.png`). La URL pública se
construye como `PublicBaseUrl + "/" + StorageKey` y no contiene rutas físicas.

### Despliegue en IIS (sin cambios en IIS)

- La cuenta del *application pool* necesita permiso de **modificación** sobre `ImageStorage:Directory`.
- Los archivos están fuera de la carpeta del sitio: un despliegue no los sobrescribe ni los borra.
- El límite de IIS (`maxAllowedContentLength`, 30 MB por defecto) es mayor que el máximo permitido por la API.

La configuración local y de IIS, la prueba por Swagger y los riesgos pendientes están en
[`docs/operations/image-storage-setup.md`](../operations/image-storage-setup.md).
