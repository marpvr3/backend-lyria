# Puesta en marcha del almacenamiento de imágenes

Configuración exacta de `ImageStorage` para ejecutar el backend **localmente** (pruebas por Swagger) y después en
**IIS**. Contratos: [`image-upload-api.md`](../api/image-upload-api.md). Decisiones: [ADR-025](../adr/ADR-025-local-image-storage.md).

## 0. Antes de nada: la migración

El código incluye la migración `AddImageStorageMetadata`, **sin aplicar**. Sin ella, las consultas de imágenes y de
establecimientos fallan con «nombre de columna no válido». Ver
[`image-storage-migration-proposal.md`](../architecture/image-storage-migration-proposal.md).

> ⚠️ Tu `appsettings.json` local tiene `Database:ApplyMigrationsOnStartup: true`. Al arrancar el backend con él, **se
> aplicará la migración a la base de tu cadena de conexión**. Si no lo quieres, ponlo en `false` solo en tu archivo
> local (nunca en el repositorio) y aplica el script a mano.

## 1. Local (Swagger)

No hace falta tocar ningún `appsettings`: **variables de entorno** en la sesión de PowerShell que arranca la API.
El proyecto no usa *User Secrets* ni define estas claves en `launchSettings.json`.

El perfil `http` de `launchSettings.json` escucha en `http://localhost:5000` (el perfil `https` en
`http://localhost:50003`). La URL pública debe coincidir con el perfil que uses:

```powershell
# Directorio PERSISTENTE y FUERA del repositorio y de bin/obj (no puede estar dentro del directorio de publicación).
$env:ImageStorage__Directory     = "D:\LyriaData\imagenes"
# Debe terminar en /media: es la ruta que la API publica. Mismo host y puerto que el perfil de ejecución.
$env:ImageStorage__PublicBaseUrl = "http://localhost:5000/media"

dotnet run --project src/Lyria.Api --launch-profile http
```

Los demás valores usan los predeterminados (5 MB, `jpeg,png,webp`, 10 imágenes activas por sede, 40 MP). Para
cambiarlos: `ImageStorage__MaxFileSizeBytes`, `ImageStorage__AllowedFormats__0=png`, `ImageStorage__MaxActiveImagesPerBranch`,
`ImageStorage__MaxImagePixels`.

En el arranque debe verse en el log: `Se publica el almacenamiento de imágenes en /media.` Si en su lugar dice
`La carga de imágenes está deshabilitada: …`, falta o es inválida alguna de las dos claves.

Se crean solas `D:\LyriaData\imagenes\public` (publicada) y `D:\LyriaData\imagenes\tmp` (nunca publicada).

### Prueba por Swagger

1. `POST /api/v1/auth/login` y, con **Authorize**, pegar el `accessToken`.
2. El usuario debe tener `branches:manage-images` (galería) y/o `establishments:update` (logo) con alcance que cubra el
   recurso.
3. `POST /api/v1/branches/{branchId}/images/upload` → elegir `file` (JPEG/PNG/WebP) → **201** con `url`.
4. Abrir la `url` en el navegador: debe mostrar la imagen.
5. `PUT /api/v1/establishments/{id}/logo` → **200** con `logoUrl`.
6. Casos negativos: un `.gif`, un `.png` renombrado desde `.txt`, un archivo de más de 5 MB → **415**, **415**, **413**.
7. Publicación: `GET /media/` y `GET /media/branches/` responden **404** (sin listado de directorios).

## 2. IIS

**No se modificó IIS.** Valores a configurar cuando despliegues:

| Clave | Valor |
|---|---|
| `ImageStorage:Directory` | `D:\LyriaData\imagenes` (o cualquier ruta absoluta **persistente**, **fuera** de la carpeta del sitio y de la de publicación) |
| `ImageStorage:PublicBaseUrl` | `https://<host-público-de-la-API>/media` — la URL con la que el frontend y la app móvil alcanzan la API, **sin barra final** y con `https` si el frontend se sirve por `https` (contenido mixto) |

Dónde definirlas (cualquiera, con doble guion bajo):

- Variables de entorno del *application pool* o del sitio, o
- `<environmentVariables>` dentro de `<aspNetCore>` del `web.config` **del sitio publicado** (no del repositorio).

```text
ImageStorage__Directory=D:\LyriaData\imagenes
ImageStorage__PublicBaseUrl=https://<host-público-de-la-API>/media
```

Permisos (una sola vez, como administrador):

```powershell
New-Item -ItemType Directory -Force D:\LyriaData\imagenes | Out-Null
icacls "D:\LyriaData\imagenes" /grant "IIS AppPool\<NombreDelAppPool>:(OI)(CI)M"
```

Consideraciones:

- **El sitio debe estar en la raíz del host** (o la ruta de `PublicBaseUrl` debe coincidir con la ruta *dentro* de la
  aplicación). Si la API se publica como aplicación virtual (`https://host/lyria`), IIS quita el prefijo `/lyria`
  antes de que la API vea la solicitud, y una `PublicBaseUrl` con `/lyria/media` no se serviría. Define en ese caso la
  URL base de un host/CDN propio o publica el sitio en la raíz.
- El directorio vive fuera del sitio: **un despliegue no lo sobrescribe ni lo borra**. Incluirlo en los respaldos.
- El límite de IIS (`maxAllowedContentLength`, 30 MB por defecto) es mayor que el máximo de la API: no hay que tocarlo
  mientras `MaxFileSizeBytes` no supere ~28 MB (el tope absoluto es 20 MB).
- Si defines un host o CDN propio que sirva la carpeta `public` sin ruta (`https://cdn.example.com`), la API no
  publica archivos y solo escribe en el directorio.
- **Límite de frecuencia de las cargas** (por persona autenticada): `RateLimiting__ImageUpload__PermitLimit` (10) y
  `RateLimiting__ImageUpload__WindowSeconds` (900). Tras un proxy, la partición es por persona y no depende de la IP.

## 3. Riesgos pendientes

Aceptados por la decisión de esta entrega; ninguno se corrige en ella.

### 3.0 Carga abierta a cualquier cuenta activa (decisión del 2026-12-21)

Las dos cargas las puede hacer cualquier cuenta activa. Es una decisión de producto, y estos son sus efectos reales:

- **Cualquier cuenta activa puede reemplazar el logotipo de CUALQUIER establecimiento.** No se comprueba que la persona
  tenga relación con él. El logotipo anterior no se borra (queda en disco) y el reemplazo se revierte subiendo otro
  archivo o fijando `logoUrl` con `PUT /establishments/{id}` (administrativo). Cada reemplazo queda en `EventosSeguridad`
  con la persona que lo hizo.
- **Cualquier cuenta activa puede ocupar los cupos de imágenes de cualquier sede** (10 activas por defecto). Quien
  administra la sede puede desactivar las ajenas (`PATCH …/status`), pero el `GET` administrativo lista solo las
  activas y hay que conocer el identificador para reactivar.
- **El contenido es público de inmediato.** No hay aprobación previa ni moderación: el sistema valida que sea una imagen
  íntegra, no lo que muestra. Una imagen inapropiada es visible en el catálogo público hasta que alguien la desactive.
- **El límite por persona se evade con varias cuentas.** El registro móvil no tiene limitador propio y la verificación
  de correo solo exige poder recibir un código. Además el limitador es **en memoria por instancia**: se reinicia con el
  proceso y no se comparte entre instancias.
- **No hay una cuota global ni por persona y día.** El máximo teórico por cuenta es 40 cargas por hora (200 MB con 5 MB
  por archivo), y el almacenamiento solo crece (ver 3.3).

**Cómo se investiga y se corrige** (todo con datos existentes, sin migración):

```sql
-- Quién cargó qué, lo más reciente primero.
SELECT FechaEvento, TipoEvento, ActorUsuarioId, RecursoTipo, RecursoId, Detalle
FROM EventosSeguridad
WHERE TipoEvento IN ('ImageUploaded', 'LogoUploaded')
ORDER BY FechaEvento DESC;

-- Todo lo cargado por una persona.
SELECT * FROM EventosSeguridad
WHERE TipoEvento IN ('ImageUploaded', 'LogoUploaded') AND ActorUsuarioId = @usuarioId;
```

Para una cuenta abusiva: suspenderla (`admin:manage-users`), lo que invalida su sesión de inmediato, y desactivar sus
imágenes con `PATCH …/images/{id}/status`. **Mitigaciones posibles, no implementadas** (cada una es una decisión
aparte): aprobación previa antes de publicar, restringir el logotipo a quien administre el establecimiento, una cuota
diaria o global en base de datos, un limitador propio del registro móvil, y la columna de autoría por imagen descrita
en el ADR-025.

### 3.1 Metadatos EXIF no se eliminan

Las imágenes se almacenan **tal como llegan**. Una fotografía de teléfono puede incluir la **ubicación GPS**, el modelo
del dispositivo y la fecha, y se publicará con la imagen. **Mitigación operativa:** pedir a quienes cargan que usen
imágenes sin geoetiquetas. **Corrección futura:** reencodar (ver 3.2).

### 3.2 No hay recodificación ni decodificación de píxeles

El analizador valida firma, estructura e integridad (PNG completo con CRC y flujo zlib; JPEG hasta el fin de imagen;
WebP con contenedor coherente), pero **no decodifica los píxeles** de JPEG ni WebP ni reencoda. Un archivo
estructuralmente válido puede contener datos de imagen internamente inválidos, o datos añadidos en lugares permitidos
(tras el primer fin de imagen JPEG, en metadatos). **Mitigación:** se publica solo con tipos de imagen, con
`X-Content-Type-Options: nosniff` y `Content-Security-Policy: default-src 'none'; sandbox`; no se ejecuta nada.
**Corrección futura:** sustituir `IImageInspector` por una biblioteca de imágenes (se descartaron por licencia y por
binarios nativos; ver ADR-025).

### 3.3 Archivos huérfanos

No hay borrado físico ni limpieza. Quedan archivos sin referencia en `public` cuando:

- el proceso se cae entre guardar el archivo y confirmar la fila;
- el retiro tras una operación fallida también falla (queda un error en el log: *«queda huérfano»*);
- se reemplaza un logotipo (el anterior no se elimina);
- una imagen se desactiva (eliminación lógica: el archivo y su URL siguen accesibles).

Los nombres son identificadores no adivinables, pero **cualquiera que conozca la URL puede abrir una imagen
desactivada**. **Corrección futura:** proceso de limpieza que compare `public\` con `ImagenesSede.ClaveAlmacenamiento` y
`Establecimientos.LogoClaveAlmacenamiento`.

### 3.4 Concurrencia real en SQL Server sin validar

La consistencia de la imagen principal y del máximo de imágenes depende de un bloqueo por sede
(`sp_getapplock`, propietario de sesión, espera de 5 s). **Se validó con dobles en memoria y con SQLite**, que no
ejecutan `sp_getapplock`. El SQL del bloqueo y la interpretación de sus códigos están probados, pero **su efecto real
con varias conexiones concurrentes en SQL Server no se ha ejercitado**. Antes de producción, ejecutar una prueba
manual contra una base de desarrollo:

1. Lanzar ~10 cargas simultáneas con `isPrimary=true` a la misma sede.
2. Comprobar que todas responden `201` (o `503 BranchImage.GalleryBusy` si alguna esperó más de 5 s) y que
   `SELECT COUNT(*) FROM ImagenesSede WHERE SedeId = @s AND EsPrincipal = 1` devuelve **1**.
3. Con `MaxActiveImagesPerBranch` en 3, lanzar 10 cargas: deben ser 3 `201` y 7 `409 BranchImage.LimitReached`.

No existe respaldo en la base (no hay índice único de principal; ver ADR-025): si el bloqueo fallara, podrían quedar
dos principales. Es una condición recuperable: `PATCH …/primary` la corrige.

### 3.5 Otros límites conocidos

- Una imagen en `IsActive = false` solo se reactiva conociendo su identificador (el `GET` administrativo lista solo
  activas).
- El registro por URL externa (JSON) no limita la cantidad de imágenes.
- Si la solicitud llega más grande que el límite sin `Content-Length` declarado, el corte lo hace el servidor web
  (Kestrel/IIS) con su propia respuesta de error.

## 4. Compatibilidad de los contratos públicos con el frontend existente

Verificada comparando con el estado previo a esta función:

- **Idénticos byte a byte:** `PublicEstablishmentResponses.cs`, `PublicBranchResponses.cs`,
  `PublicEstablishmentsController.cs`, `PublicBranchesController.cs`, `PublicFiltersController.cs`,
  `PublicBranchReadService.cs`, `BranchImageResponses.cs` y `EstablishmentResponse.cs`.
- Rutas, campos y tipos de `GET /api/v1/public/establishments` y `GET /api/v1/public/establishments/{slug}`
  (`logoUrl`, `primaryImageUrl`, `branches[].images` con `id`, `url`, `alternativeText`, `isPrimary`, `sortOrder`) **no
  cambian**. No se expone `StorageKey` ni `MimeType`.
- **Único cambio observable:** con varias sedes con imagen principal, `primaryImageUrl` del listado ahora es siempre
  la misma (menor `sortOrder`, luego la más antigua, luego menor identificador); antes dependía del motor de base de
  datos.
- Las imágenes y logotipos anteriores (URL externas) se siguen devolviendo igual.
- Los endpoints JSON de imágenes y establecimientos conservan método, ruta, cuerpo y respuestas. Solo `GET
  /api/v1/branches/{branchId}/images` (administrativo, antes bloqueado para todos) pasó a exigir
  `branches:manage-images`.
- Los dos endpoints nuevos son **aditivos**: ningún cliente existente los usa.

Las URL de imagen nuevas son absolutas y apuntan a `ImageStorage:PublicBaseUrl`: el frontend las usa tal cual en
`<img src>`; si el frontend se sirve por `https`, la URL base debe ser `https`.
