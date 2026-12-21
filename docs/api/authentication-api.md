# Autenticación móvil — API

Primera versión de la autenticación para usuarios de la aplicación móvil de Lyria.

> ⚠️ **Bloqueo de despliegue.** Esta funcionalidad no debe habilitarse en producción
> mientras la API pública siga expuesta únicamente sobre HTTP. Ver
> [HTTPS obligatorio](#https-obligatorio).

## Alcance

Incluye inicio de sesión, emisión y renovación de tokens con rotación, cierre de sesión
y consulta del perfil autenticado.

**No incluye** (requerimientos posteriores): MFA,
inicio con proveedores externos, cookies, autorización por roles, administración de
sesiones ni las restricciones alimenticias dentro del perfil.

La confirmación de correo se documenta aparte:
[Verificación de correo — API](email-verification-api.md).

## Endpoints

| Método | Ruta | Autenticación | Rate limit |
|--------|------|---------------|------------|
| `POST` | `/api/v1/auth/login` | Anónimo | Sí |
| `POST` | `/api/v1/auth/refresh` | Anónimo | Sí |
| `POST` | `/api/v1/auth/logout` | Anónimo | No |
| `GET` | `/api/v1/users/me` | `Bearer` | No |
| `GET` | `/api/v1/users/me/restrictions` | `Bearer` | No |
| `PATCH` | `/api/v1/users/me/password` | `Bearer` | Sí (por persona) |
| `POST` | `/api/v1/users/me/email-change/request` y `/confirm` | `Bearer` | Sí (por persona) |
| `POST` | `/api/v1/auth/password-reset/request` y `/confirm` | Anónimo | Sí (por IP) |

El registro móvil (`POST /api/v1/mobile/registrations`) y el catálogo público son anónimos. Los endpoints administrativos exigen autenticación y permisos (ver la [matriz de endpoints](../architecture/authorization-endpoint-matrix.md)). El inventario completo para el frontend está en [frontend-contract-inventory.md](frontend-contract-inventory.md).


> **Estado definitivo (cierre de la etapa de seguridad).** El motor de autorización está implementado: los endpoints administrativos y de gestión exigen autenticación y permisos evaluados en el backend (401 sin sesión válida, 403 sin permiso; las operaciones sin diseño aprobado siguen **contenidas** con 403 para todos). Ver [Diseño de autorización](../architecture/authorization-design.md) y la [matriz de endpoints](../architecture/authorization-endpoint-matrix.md).
>
> **Impacto en clientes:** los endpoints autenticados exigen cuenta **activa** y un access token con la **versión de seguridad** vigente; una cuenta suspendida o eliminada, o un token emitido antes de un cambio de contraseña, de correo o de un restablecimiento, recibe `401` aunque el token no haya vencido. La aplicación debe tratar `401` como fin de sesión y volver al inicio de sesión.

---

## Flujo de inicio de sesión

`POST /api/v1/auth/login`

```json
{
  "email": "andres@email.com",
  "password": "Password123"
}
```

Respuesta `200 OK`:

```json
{
  "tokenType": "Bearer",
  "accessToken": "eyJhbGciOi...",
  "accessTokenExpiresAtUtc": "2026-08-04T23:15:00Z",
  "refreshToken": "9Kt3...",
  "refreshTokenExpiresAtUtc": "2026-09-03T23:00:00Z",
  "user": {
    "userId": "0f8f...",
    "name": "Andres",
    "lastName": "Perez",
    "email": "andres@email.com",
    "status": "Active"
  }
}
```

Pasos que ejecuta el backend:

1. Normaliza el correo con las mismas reglas del registro (`trim` + minúsculas).
2. Busca al usuario por correo normalizado.
3. Verifica la contraseña contra el hash almacenado. **Si el usuario no existe, la
   verificación se ejecuta igualmente contra un hash señuelo**, para que el tiempo de
   respuesta no revele si la cuenta existe.
4. Valida que el estado de la cuenta permita autenticarse.
5. Si el hash quedó obsoleto (`SuccessRehashNeeded`), lo regenera con el algoritmo vigente.
6. Registra la última conexión.
7. Genera el refresh token y crea la sesión.
8. Confirma los pasos 5, 6 y 7 **en una sola transacción**.
9. Emite el access token.

### Estados que pueden iniciar sesión

| Estado | ¿Puede iniciar sesión? |
|--------|------------------------|
| `Unverified` | No |
| `Active` | Sí |
| `Suspended` | No |
| `Deleted` | No |

Solo `Active` puede autenticarse. Desde que existe la
[verificación de correo](email-verification-api.md), `Unverified` es el estado
transitorio con el que el registro móvil crea la cuenta hasta que el usuario canjea su
código; mientras tanto no puede iniciar sesión. El inicio de sesión no modifica el estado
de la cuenta: la transición `Unverified → Active` solo ocurre al confirmar el correo.

> No existe un mensaje del tipo "debe verificar su correo": revelaría que la cuenta
> existe. El rechazo de una cuenta sin verificar es indistinguible del de una contraseña
> incorrecta.

### Respuesta genérica ante fallo

Correo inexistente, contraseña incorrecta, cuenta sin verificar, cuenta suspendida y
cuenta eliminada producen **exactamente la misma respuesta**:

```
401 Unauthorized
```

```json
{
  "title": "No autenticado",
  "status": 401,
  "detail": "El correo o la contraseña no son válidos.",
  "code": "Authentication.InvalidCredentials"
}
```

La respuesta no revela si el correo existe, si la contraseña era incorrecta, ni el
estado almacenado de la cuenta.

---

## Flujo de renovación

`POST /api/v1/auth/refresh`

```json
{ "refreshToken": "9Kt3..." }
```

Devuelve un par de tokens nuevo con la misma forma que el inicio de sesión.

El backend calcula el hash del token recibido, localiza la sesión y comprueba que
exista, no esté revocada, no haya vencido, y que el usuario siga existiendo y en un
estado que permita autenticarse. Después **revoca la sesión anterior y crea la nueva en
la misma transacción**.

**La rotación es obligatoria**: un refresh token solo puede usarse una vez. Reenviar un
token ya rotado devuelve `401`.

Al exigirse `Active`, una sesión abierta antes de que existiera la verificación de correo
deja de poder renovarse mientras la cuenta siga sin verificar. Las sesiones **no** se
eliminan de forma automática: simplemente caducan cuando vence su refresh token.

Token inexistente, vencido, revocado o reutilizado producen la misma respuesta:

```
401 Unauthorized
```

```json
{
  "title": "No autenticado",
  "status": 401,
  "detail": "La sesión no es válida o ha expirado.",
  "code": "Authentication.InvalidRefreshToken"
}
```

---

## Flujo de cierre de sesión

`POST /api/v1/auth/logout`

```json
{ "refreshToken": "9Kt3..." }
```

Respuesta: `204 No Content`.

La operación es **idempotente**: un token inexistente o ya revocado devuelve igualmente
`204`, sin revelar si la sesión existía. La revocación es **lógica**: la fila conserva su
historial y solo se establece `FechaRevocacion`. No hay borrado físico de sesiones.

---

## Perfil autenticado

`GET /api/v1/users/me`

```
Authorization: Bearer {accessToken}
```

Respuesta `200 OK`:

```json
{
  "userId": "0f8f...",
  "name": "Andres",
  "lastName": "Perez",
  "email": "andres@email.com",
  "phone": "3001234567",
  "birthDate": "1978-12-25",
  "photoUrl": null,
  "status": "Active",
  "isEmailVerified": true
}
```

La identidad se resuelve **exclusivamente** desde el claim `sub` del access token
validado. El endpoint no admite identificadores enviados por el cliente en el cuerpo, la
query string ni cabeceras personalizadas.

Sin token, con token inválido, vencido, con firma incorrecta, con emisor o audiencia no
esperados, o sin `sub` válido: `401 Unauthorized`.

---

## Restricciones del usuario autenticado

`GET /api/v1/users/me/restrictions`

```
Authorization: Bearer {accessToken}
```

Devuelve las restricciones asociadas al usuario autenticado, para la aplicación móvil. Es
equivalente a esta consulta, con el usuario tomado del token:

```sql
SELECT DISTINCT u.Nombre + ' ' + u.Apellido, r.Nombre, r.RestriccionId
FROM Usuarios u
JOIN UsuarioRestricciones ur ON ur.UsuarioId = u.UsuarioId
JOIN Restricciones r ON r.RestriccionId = ur.RestriccionId
WHERE u.UsuarioId = @UsuarioId AND u.Estado = 'Active';
```

Respuesta `200 OK`, una fila por restricción (sin paginación):

```json
[
  {
    "name": "Andres Perez",
    "restrictionName": "Sin TACC",
    "restrictionId": "6c1d0f0e-2b1f-4f5e-9a58-0d3f0a1b2c3d"
  }
]
```

| Campo | Descripción |
|-------|-------------|
| `name` | Nombre y apellido del usuario. |
| `restrictionName` | Nombre de la restricción. |
| `restrictionId` | Identificador de la restricción. |

**Autorización.** La identidad se resuelve **exclusivamente** desde el claim `sub` del
access token validado. El endpoint no recibe identificadores por ruta, query string,
cuerpo ni cabeceras, y no existe forma de consultar las restricciones de otro usuario. No
introduce roles ni políticas nuevas: basta un access token válido.

| Código | Cuándo |
|--------|--------|
| `200` | Token válido. La lista es vacía (`[]`) si el usuario no tiene restricciones. |
| `401` | Sin token, token inválido, vencido, con firma, emisor o audiencia incorrectos, o sin `sub` válido. |

**Usuario inexistente o no activo.** Con un token válido, un usuario que no existe o cuyo
estado no es `Active` recibe `200` con `[]`, igual que la consulta de referencia: el filtro
de estado se aplica en la propia consulta y no se distingue de un usuario activo sin
restricciones.

Las restricciones se administran con los endpoints existentes de
`/api/v1/users/{userId}/restrictions`; este endpoint es solo de lectura.

---

## Cambio de contraseña propio

`PATCH /api/v1/users/me/password` (entrega 8.2.2). Requiere `Authorization: Bearer {accessToken}` con la versión de seguridad vigente y cuenta activa.

```json
{ "currentPassword": "…", "newPassword": "…" }
```

- **204** sin cuerpo: la contraseña cambió y **todas** las sesiones (access y refresh tokens, también la de este dispositivo) dejaron de ser válidas. No se devuelven tokens: inicie sesión de nuevo con `POST /api/v1/auth/login`.
- **400** contraseña actual incorrecta (`Users.CurrentPasswordIncorrect`), nueva contraseña inválida (8–128 caracteres) o igual a la actual (`Users.NewPasswordMustDiffer`).
- **401** sin token, token invalidado o cuenta no activa.
- **409** la cuenta cambió mientras se procesaba (`Users.PasswordChangeConflict`); puede reintentarse.
- **429** demasiados intentos (por persona autenticada; `Retry-After`). Valores por defecto: 5 solicitudes por 900 s (`RateLimiting:PasswordChange`).

Las respuestas nunca contienen contraseñas ni hashes. Detalle técnico: [account-security-design.md §11](../architecture/account-security-design.md).

## Cambio de correo propio

Dos pasos (entrega 8.2.3). Ambos requieren `Authorization: Bearer {accessToken}` con la versión de seguridad vigente y cuenta activa; la identidad sale solo del token (no se envía `userId`).

**1. Solicitar** — `POST /api/v1/users/me/email-change/request`

```json
{ "currentPassword": "…", "newEmail": "nuevo@correo.com" }
```

- **202** `{ "expiresAtUtc": "…" }`: se envió un código de seis dígitos al **nuevo** correo (vigencia 15 min) y un aviso preventivo —**sin código**— al correo **actual** (si ese aviso falla, la solicitud sigue adelante). El correo actual **no cambia**; el código nunca se devuelve. Una solicitud nueva invalida la anterior.
- **400** contraseña actual incorrecta (`Users.CurrentPasswordIncorrect`), correo inválido o igual al actual (`Users.NewEmailMustDiffer`).
- **401** sin token, token invalidado o cuenta no activa.
- **409** el correo ya está en uso (`Users.EmailAlreadyExists`) o la cuenta cambió mientras se procesaba (`Users.EmailChangeConflict`).
- **429** límite por persona (`Retry-After`; 3 por 900 s, `RateLimiting:EmailChangeRequest`) o límite persistido por cuenta (`Users.EmailChangeTooManyRequests`: mínimo 60 s entre solicitudes y 5 por 24 h; se evalúa dentro de la transacción, así que las solicitudes simultáneas no lo superan).
- **503** no se pudo enviar el código (`Users.EmailChangeDeliveryFailed`): la solicitud quedó registrada sin efecto sobre el correo; solicitar de nuevo tras el intervalo mínimo.

**2. Confirmar** — `POST /api/v1/users/me/email-change/confirm`

```json
{ "code": "482731" }
```

- **204** sin cuerpo: el correo cambió y quedó **verificado**, y **todas** las sesiones (también la de este dispositivo) dejaron de ser válidas. No se devuelven tokens: inicie sesión de nuevo con el **nuevo** correo. Se avisa al correo anterior (si ese aviso falla, el cambio sigue siendo efectivo).
- **400** código incorrecto, vencido, consumido, de una solicitud invalidada o emitida con otra versión de seguridad, o con intentos agotados: siempre el mismo error genérico (`Users.EmailChangeCodeInvalid`). Tras 5 intentos fallidos la solicitud se invalida.
- **401** como en la solicitud.
- **409** el correo pasó a estar en uso por otra cuenta (`Users.EmailAlreadyExists`) o la cuenta cambió mientras se procesaba.
- **429** demasiados intentos (por persona; 10 por 900 s, `RateLimiting:EmailChangeConfirm`).

Requisito de despliegue: la tabla `CambiosCorreo` (migración `AddEmailChangeRequests`, incorporada al repositorio y **no aplicada** por esta entrega); sin ella los dos endpoints responden 500. Los códigos de este flujo no sirven en `POST /email-verification/confirm` ni al revés (están ligados a usuario, nuevo correo y finalidad).

Las respuestas nunca contienen códigos, contraseñas ni correos completos. La ruta administrativa `PATCH /users/{userId}/email` sigue contenida (403 para todos). Detalle técnico: [account-security-design.md §12](../architecture/account-security-design.md).

## Restablecimiento de contraseña (olvidé mi contraseña)

Dos pasos (entrega 8.2.4). Ambos endpoints son **anónimos** (no llevan `Authorization`) y están limitados por dirección IP. Ninguno devuelve tokens ni inicia sesión.

**1. Solicitar el código** — `POST /api/v1/auth/password-reset/request`

```json
{ "email": "usuario@correo.com" }
```

- **202** `{ "message": "Si existe una cuenta con ese correo, se enviará un código para restablecer la contraseña." }`: **siempre el mismo cuerpo**, exista o no la cuenta, esté suspendida, eliminada o sin verificar, se haya alcanzado un límite por cuenta o haya fallado el envío del correo. Solo una cuenta **activa con correo verificado** recibe un código de seis dígitos (vigencia 15 min). Un código nuevo invalida el anterior. La solicitud no cambia la contraseña ni cierra sesiones.
- **400** correo vacío, demasiado largo o con formato inválido.
- **429** límite por IP (`Retry-After`; 5 por 900 s, `RateLimiting:PasswordResetRequest`), sin cuerpo y sin relación con la existencia de la cuenta. Los límites por cuenta (60 s entre solicitudes y 5 por 24 h) **no** producen 429: se aplican en silencio.

**2. Confirmar y fijar la nueva contraseña** — `POST /api/v1/auth/password-reset/confirm`

```json
{ "email": "usuario@correo.com", "code": "123456", "newPassword": "NuevaContraseñaSegura" }
```

- **204** sin cuerpo: la contraseña cambió y **todas** las sesiones de la cuenta dejaron de ser válidas (refresh tokens revocados y access tokens anteriores rechazados). Se avisa por correo (si el aviso falla, el cambio sigue siendo efectivo). El cliente debe iniciar sesión con `POST /api/v1/auth/login` y la nueva contraseña.
- **400** `PasswordReset.InvalidCode`: **un único error** para correo inexistente, cuenta no activa o sin correo verificado, y código incorrecto, vencido, usado, de una solicitud invalidada, emitido con otra versión de seguridad o con intentos agotados. Tras 5 intentos fallidos la solicitud se invalida y hay que pedir otro código.
- **400** de validación (`errors`): código que no tiene seis dígitos, correo vacío o largo, o nueva contraseña fuera de la política del registro (8–128 caracteres). **No** consume el código.
- **429** límite por IP (`Retry-After`; 10 por 900 s, `RateLimiting:PasswordResetConfirm`).

Requisito de despliegue: la tabla `RestablecimientosContrasena` (migración `AddPasswordResetRequests`, **incorporada al repositorio y NO aplicada** por el cierre). Los códigos de este flujo no sirven en la verificación de correo ni en el cambio de correo ni al revés (están ligados a finalidad, usuario, solicitud y correo). Las respuestas nunca contienen códigos, contraseñas ni hashes. Detalle técnico y flujo para el frontend: [account-security-design.md §13](../architecture/account-security-design.md).

## Access token

JWT firmado con HMAC-SHA256. Vigencia predeterminada: **15 minutos**.

Claims emitidos, y solo estos:

| Claim | Contenido |
|-------|-----------|
| `sub` | Identificador del usuario |
| `jti` | Identificador único del token |
| `iat` | Emisión |
| `nbf` | Inicio de validez |
| `exp` | Expiración |
| `iss` | Emisor |
| `aud` | Audiencia |

**No** transporta correo, teléfono, fecha de nacimiento, foto, roles, hash de contraseña
ni el refresh token.

Validaciones obligatorias al recibirlo: firma, emisor, audiencia y expiración.
`ClockSkew` está fijado en cero, de modo que el token expira exactamente cuando indica
su claim `exp` (sin los 5 minutos de tolerancia predeterminados de ASP.NET Core).

Los roles **no** participan en la autenticación de esta versión. No se usa `Role.Name`
como identificador —no es único— ni se reincorpora `Role.Code`.

## Refresh token

Token **opaco**, no un JWT. 32 bytes de `RandomNumberGenerator` codificados en Base64Url.
Vigencia predeterminada: **30 días**.

- Se entrega al cliente **una única vez**. El servidor no puede volver a mostrarlo.
- Se almacena **solo su hash SHA-256** en hexadecimal (64 caracteres).
- La búsqueda de sesiones se hace siempre por hash: el token en claro nunca llega a la
  base de datos.

> Usar SHA-256 aquí es correcto y no contradice el uso de un password hasher lento: el
> token ya tiene 256 bits de entropía, así que no existe un espacio de búsqueda que un
> atacante pueda recorrer, que es justamente el riesgo del que protege un hasher con
> factor de trabajo. **SHA-256 no se usa —ni debe usarse— para contraseñas.**

## Contraseñas

La verificación usa el password hasher existente (PBKDF2 de ASP.NET Core Identity, con
sal por contraseña), confinado en Infrastructure. Nunca se comparan hashes como cadenas
ni se intenta revertirlos.

Cuando la verificación indica que el hash almacenado quedó obsoleto, el inicio de sesión
lo regenera con el algoritmo vigente y confirma ese cambio junto con el resto de la
operación.

---

## Almacenamiento seguro en la aplicación móvil

- El **refresh token** debe guardarse en el almacén seguro del sistema operativo:
  Keychain en iOS, EncryptedSharedPreferences o Keystore en Android.
- **No** guardarlo en `UserDefaults`, `SharedPreferences` sin cifrar, `localStorage`,
  archivos de texto ni bases de datos sin cifrar.
- **No** registrarlo en logs, trazas, informes de fallos ni herramientas de analítica.
- El **access token** puede mantenerse en memoria durante la sesión; no necesita
  persistirse, dado que se renueva con el refresh token.
- Al cerrar sesión, invocar `logout` y borrar ambos tokens del dispositivo.

---

## Configuración

Sección `Jwt` en `appsettings.json` (valores no sensibles):

```json
{
  "Jwt": {
    "Issuer": "Lyria.Api",
    "Audience": "Lyria.Mobile",
    "SigningKey": "",
    "AccessTokenMinutes": 15,
    "RefreshTokenDays": 30
  }
}
```

### Variables de entorno de producción

```
Jwt__Issuer=Lyria.Api
Jwt__Audience=Lyria.Mobile
Jwt__SigningKey=VALOR_SEGURO
Jwt__AccessTokenMinutes=15
Jwt__RefreshTokenDays=30
```

**La clave de firma se configura únicamente por variable de entorno.** No debe aparecer
en `appsettings.json`, en `appsettings.Development.json` versionado, en el código, en
pruebas compartidas, en el README ni en los logs. Debe ser criptográficamente fuerte y
tener al menos 32 caracteres.

Generar una clave adecuada:

```bash
openssl rand -base64 64
```

La configuración se valida **al arrancar** (`ValidateOnStart`): emisor, audiencia, clave
presente y suficientemente larga, y vigencias mayores que cero. Una configuración
incompleta impide el inicio de la API en lugar de emitir tokens inseguros.

### Rate limiting

```json
{
  "RateLimiting": {
    "Authentication": {
      "PermitLimit": 10,
      "WindowSeconds": 60
    }
  }
}
```

Ventana fija por dirección IP de la conexión, aplicada **solo** a `login` y `refresh`
mediante una política nombrada. No existe límite global: health, Swagger, el catálogo
público, el registro móvil y `logout` no se ven afectados. Al superarse se responde
`429 Too Many Requests` con cabecera `Retry-After`.

> La partición usa `RemoteIpAddress`, **no** `X-Forwarded-For`: esa cabecera la puede
> falsificar cualquier cliente y hoy la aplicación no tiene configurado
> `ForwardedHeaders` con una lista de proxies de confianza. Al desplegar detrás de un
> proxy con TLS habrá que configurar `ForwardedHeaders` y revisar esta partición.

---

## HTTPS obligatorio

Credenciales, access tokens y refresh tokens **no deben viajar por HTTP plano**. Quien
observe la red obtiene la contraseña y la sesión completa del usuario.

**Estado actual:** la API se publica sobre HTTPS con TLS terminado en IIS. El repositorio no
incluye certificados ni configuración TLS de forma deliberada: el certificado y el enlace
HTTPS pertenecen al servidor. El perfil `https` de `launchSettings.json` escucha sobre
`http://localhost:50003` y solo sirve para desarrollo local.

**Requisitos:**

- **Desarrollo local**: puede usarse el certificado de desarrollo
  (`dotnet dev-certs https --trust`).
- **Producción**: TLS terminado en IIS, en un reverse proxy o directamente en Kestrel.
  Si se termina TLS en un proxy, configurar además `ForwardedHeaders` con los proxies de
  confianza para que la aplicación reconozca el esquema original.
- No basta con que la aplicación móvil use HTTPS: el servidor debe rechazar o redirigir
  el tráfico en claro.
- No imprimir tokens en Swagger ni en los logs.

La URL pública debe usarse siempre con `https://`. El acceso por HTTP plano no debe
publicarse ni usarse desde la aplicación móvil.

---

## Registro de eventos

Se registran: inicio de sesión, renovación y cierre de sesión correctos, cada uno con el
`UserId`; los rehashes de contraseña; y los fallos de configuración o técnicos.

**Nunca** se registran: contraseñas, hashes de contraseña, access tokens, refresh tokens,
hashes de refresh token, la clave de firma, la cabecera `Authorization` ni el correo en
intentos fallidos. Los intentos fallidos usan mensajes genéricos, para que los logs no
permitan reconstruir qué cuentas existen.

---

## Persistencia

Tabla `dbo.UsuarioRefreshTokens`:

| Columna | Tipo | Nulo |
|---------|------|------|
| `RefreshTokenId` | `uniqueidentifier` | No |
| `UsuarioId` | `uniqueidentifier` | No |
| `TokenHash` | `varchar(64)` | No |
| `FechaCreacion` | `datetime2` | No |
| `FechaExpiracion` | `datetime2` | No |
| `FechaRevocacion` | `datetime2` | Sí |

- PK: `PK_UsuarioRefreshTokens` sobre `RefreshTokenId`.
- FK: `FK_UsuarioRefreshTokens_Usuarios_UsuarioId` con `ON DELETE RESTRICT`. No hay
  borrado en cascada: eliminar un usuario no puede borrar en silencio su historial de
  sesiones.
- Índice único `UX_UsuarioRefreshTokens_TokenHash`.
- Índice `IX_UsuarioRefreshTokens_UsuarioId`.

### Migración

Nombre: `AddUserRefreshTokens`. Crea únicamente esta tabla con sus columnas, clave
primaria, clave foránea e índices. No modifica ninguna tabla existente ni ningún dato.

```bash
dotnet ef migrations add AddUserRefreshTokens \
  --project src/Lyria.Infrastructure/Lyria.Infrastructure.csproj \
  --startup-project src/Lyria.Api/Lyria.Api.csproj \
  --output-dir Persistence/Migrations
```

Se aplica con el mecanismo habitual del proyecto: las migraciones pendientes se ejecutan
durante el inicio de la API cuando `Database__ApplyMigrationsOnStartup=true`. Ver
[Migraciones automáticas al iniciar la API](../operations/database-migrations-on-startup.md).

## Atomicidad

| Operación | Se confirma en una transacción |
|-----------|-------------------------------|
| Login | Última conexión + rehash de contraseña (si procede) + creación de la sesión |
| Refresh | Revocación de la sesión anterior + creación de la nueva |
| Logout | Revocación de la sesión |

Si cualquier escritura falla, ninguna del grupo queda confirmada. La transacción vive
completamente en Infrastructure, siguiendo el mismo patrón que el registro móvil: ningún
repositorio abre la suya y Application nunca controla el commit.
