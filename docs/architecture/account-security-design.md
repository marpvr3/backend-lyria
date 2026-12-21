# Seguridad de cuentas y sesiones — diseño técnico (entrega 8.1)

> **Estado: diseño (§1–§9, entrega 8.1) con la versión de seguridad y la invalidación de sesiones ya implementadas en la entrega 8.2.1 (§10).** Cambio y restablecimiento de contraseña y cambio de correo siguen sin implementar. Marco: [ADR-024](../adr/ADR-024-authorization-engine.md) y [authorization-design.md §10 y §11](authorization-design.md).

## 1. Implementado: cuenta activa en los endpoints propios

`GET /users/me` y `GET /users/me/restrictions` conservan ruta y contrato de éxito. Los handlers consultan al motor existente (`IPermissionEvaluator`) con el permiso base `profiles:read-own` y propietario = la identidad de `ICurrentUser`; cualquier resultado distinto de «permitido» (cuenta suspendida, eliminada, sin verificar, inexistente o sin identidad) responde **401** con el mismo `Authentication.NotAuthenticated`, sin datos de la cuenta. Un fallo de infraestructura se propaga y responde 500 genérico (falla cerrada).

- Antes: `/me` respondía 200 a una cuenta suspendida con token vigente hasta 15 min; `/me/restrictions` respondía 200 con lista vacía (indistinguible de un activo sin restricciones).
- Costo: una lectura de concesiones por petición (dos si el usuario no tiene permisos de rol), reutilizando la de la solicitud; no hay caché entre solicitudes (ADR-024).
- Se usó el evaluador en el handler, no en el `AuthorizationBehavior`, porque los mensajes no llevan el identificador del usuario (la identidad sale solo del token) y declarar el requisito exigiría un destino «yo mismo» en el motor. Es una decisión de implementación; el efecto es el mismo que en los demás endpoints protegidos.

## 2. Caracterización del ciclo de vida actual (respaldada por código y pruebas)

| Aspecto | Hecho verificado | Respaldo |
|---|---|---|
| Claims del access token | Exactamente `sub`, `jti`, `iat`, `nbf`, `exp`, `iss`, `aud`. Sin roles, permisos, sesión ni versión | `JwtAccessTokenCharacterizationTests` |
| `iat` | **Sí se emite** (el descriptor fija `IssuedAt`), con precisión de **un segundo** | ídem |
| Vigencia | `Jwt:AccessTokenMinutes` (15 en el diseño); `exp` coincide con la expiración anunciada | ídem |
| Validación del token | Solo firma, emisor, audiencia y vigencia; no consulta usuario ni sesión | `CurrentSessionLifecycleCharacterizationTests` |
| Estado de la cuenta | Lo comprueba el motor de autorización en **cada petición protegida** (no el JWT): una cuenta suspendida o eliminada pierde acceso a los endpoints protegidos de inmediato, aunque su token siga vigente | pruebas de la entrega 6 y 8.1 |
| Refresh tokens | Aleatorios, se guardan con hash, una fila por sesión (`UsuarioRefreshTokens`); `Jwt:RefreshTokenDays` | `AuthenticationSessionWriter` |
| Rotación | `refresh` revoca el token presentado y crea otro en una transacción; sin detección de reutilización | `RefreshAuthenticationCommandHandler` |
| Revocación | **Individual** (un token): `logout` y rotación. No hay revocación de todas las sesiones de un usuario | `IUserRefreshTokenRepository` solo tiene `GetByTokenHashAsync` |
| Suspender o eliminar un usuario | **No revoca** refresh tokens; `refresh` los rechaza porque la cuenta no es `Active`. Los access tokens vigentes dejan de servir en endpoints protegidos | prueba de caracterización |
| Cambio de contraseña (`PATCH /users/{id}/password`, contenido) | **No revoca** sesiones ni invalida tokens | prueba de caracterización |
| Cambio de correo (`PATCH /users/{id}/email`, contenido) | **No revoca** sesiones; además `User.ChangeEmail` **no reinicia** `IsEmailVerified` (incumple la regla 70) | `UserEmailVerificationGapCharacterizationTests` |

Conclusión: **autenticación** (el JWT acredita quién es), **autorización** (el motor decide por petición con el estado de la cuenta) y **revocación de sesiones** (refresh tokens) son tres cosas distintas. Hoy un cambio de contraseña o de correo no invalida ni los refresh tokens ni los access tokens: un token robado sigue válido hasta 15 min y su refresh token hasta `RefreshTokenDays`.

## 3. Invalidación de access tokens: alternativas

Todas se evalúan para el requisito de ADR-024: tras un evento de seguridad (cambio de contraseña o de correo, revocación de sesiones), **los access tokens anteriores no deben seguir autorizando operaciones sensibles**. Revocar solo los refresh tokens no basta.

| | **A. Marca temporal** `TokensValidosDesde` | **B. Versión de seguridad** `VersionSeguridad` + claim `sv` | **C. Sesión** (`sid` + tabla de sesiones) | **D. Lista de `jti` revocados** |
|---|---|---|---|---|
| Esquema | 1 columna en `Usuarios` (`datetime2` null) | 1 columna en `Usuarios` (`int` not null, default 0) | `sid` en los refresh tokens (familia) + índice | Tabla nueva, crece sin límite |
| Cambio en el JWT | **Ninguno** (usa `iat`, ya emitido) | Un claim nuevo (`sv`) | Un claim nuevo (`sid`) | Ninguno (usa `jti`) |
| Tokens ya emitidos | Compatibles | Compatibles: sin `sv` se trata como versión 0 | Los emitidos antes no tienen `sid`: ventana de transición | Compatibles |
| Precisión | **1 s** (`iat` en segundos): un token emitido en el mismo segundo del evento es ambiguo | **Exacta** (comparación de enteros) | Exacta por sesión | Exacta por token |
| Condiciones de carrera | Ventana de ≤ 1 s | Un token emitido concurrentemente con el evento lleva la versión anterior y se rechaza (falla segura) | Igual que B | Un token emitido después de consultar la lista |
| Costo por petición | Cero consultas extra (la columna se lee en la consulta de concesiones, que ya une `Usuarios`) | Cero consultas extra (ídem) | **Una consulta más** (sesión) | **Una consulta más** (lista) |
| Revocación inmediata | Sí | Sí | Sí, y por dispositivo | Sí, por token |
| Refresh tokens | Revocar todos del usuario en la misma transacción | Ídem | La familia se revoca con la sesión | Ídem |
| Impacto en clientes | Ninguno | Ninguno visible: el token es opaco; el cliente refresca como hoy | Ninguno visible | Ninguno |
| Complejidad | Baja | Baja | Media (modelo de sesión) | Media-alta (limpieza) |

**Recomendación: B (versión de seguridad).**
- Es exacta (la A tiene una ventana de un segundo que obliga a reglas de redondeo y reintentos) y no agrega consultas: el evaluador ya lee `Usuarios` en la consulta de concesiones, así que basta proyectar `VersionSeguridad` y compararla con el claim `sv` de `ICurrentUser`.
- Una sola comparación sirve a todos los caminos que usan el evaluador (Gate, Behavior, `/me`); los endpoints públicos no cambian.
- Es compatible hacia atrás: un token sin `sv` equivale a la versión 0, de modo que nadie pierde la sesión al desplegar; en cuanto un usuario sufre un evento (versión ≥ 1) sus tokens antiguos dejan de servir.
- Cada evento incrementa la versión **en la misma transacción** que el cambio (contraseña, correo, estado) y que la revocación de todos los refresh tokens del usuario; los tokens nuevos se emiten leyendo la versión dentro de la rotación.
- Se descarta A como solución final por su precisión; podría servir solo como puente sin tocar el JWT, aceptando la ventana de un segundo. C se reserva para cuando se quieran cerrar sesiones por dispositivo. D no se justifica con esta arquitectura.

El suspendido o eliminado no necesita la versión: el estado de la cuenta ya se evalúa por petición. La versión cubre contraseña, correo y revocación explícita.

## 4. Cambio de contraseña propio (diseño)

Ruta propuesta, a contrastar con las convenciones antes de fijarla: `PATCH /api/v1/users/me/password` (cuerpo `{ currentPassword, newPassword }`), coherente con `/users/me`; la ruta administrativa `PATCH /users/{id}/password` **sigue contenida** y ningún administrador puede fijar la contraseña de otro.

1. Identidad solo de `ICurrentUser`; cuenta `Active` (evaluador, 401 si no).
2. Verificar la contraseña actual con `IPasswordHasher.Verify`; error genérico `Authentication.InvalidCredentials`-like sin distinguir causas.
3. Validar la nueva contraseña con las reglas existentes (las de registro) y que no sea igual a la actual.
4. **Intentos repetidos:** reutilizar el limitador de la autenticación (ventana fija) particionado por `sub` además de por IP; tras N fallos consecutivos de «contraseña actual» responder 429 y registrar `Denied`. Sin bloqueo permanente de la cuenta.
5. Transacción única (patrón `IAuthenticationSessionWriter`): actualizar el hash, incrementar `VersionSeguridad`, revocar **todos** los refresh tokens del usuario, emitir un refresh token nuevo y registrar el evento `PasswordChanged` (éxito, en la misma transacción).
6. Respuesta: tokens nuevos para el dispositivo que hizo el cambio (los demás quedan cerrados). Denegaciones y fallos como en la entrega 5 (evento independiente tras el rollback).

## 5. Restablecimiento de contraseña (diseño)

Entidad independiente `RestablecimientosContrasena` (decisión aprobada; no se reutiliza `UsuarioVerificacionesCorreo`), con el mismo patrón que la verificación de correo:

| Columna | Contenido |
|---|---|
| `RestablecimientoId`, `UsuarioId` | Identificador y usuario |
| `HashCodigo` | HMAC-SHA256 del código con un secreto **propio** (`PasswordReset:CodeSecret`, distinto de `EmailVerification:CodeSecret`); nunca en claro |
| `FechaCreacion`, `FechaExpiracion`, `FechaUso`, `FechaRevocacion` | Un solo uso y vigencia corta (propuesta: 15 min) |
| `IntentosFallidos` | Máximo 5 por código, como la verificación |

**Implementado en la entrega 8.2.4 (§13)**, con dos diferencias respecto a este diseño inicial: el HMAC reutiliza el secreto de la verificación de correo con separación de propósito (`password-reset|…`) en lugar de un `PasswordReset:CodeSecret` propio (un secreto obligatorio nuevo habría roto los despliegues existentes y exigido tocar la configuración), y la columna del hash se llama `CodigoHash`. Endpoints: `POST /api/v1/auth/password-reset/request` y `POST /api/v1/auth/password-reset/confirm`.
- **Solicitud pública con respuesta genérica** (misma respuesta y mismo trabajo para un correo existente, inexistente o de una cuenta no activa; el envío ocurre después de confirmar la transacción y solo si procede). Límite de solicitudes por correo e IP, y un único código vigente por usuario (uno nuevo revoca el anterior).
- **Confirmación:** correo + código + nueva contraseña; mismo mensaje de error para código inválido, vencido o agotado. Al usarse, el código queda inutilizado; en la misma transacción se actualiza el hash, se incrementa `VersionSeguridad`, se revocan todos los refresh tokens y se registra `PasswordResetCompleted`.
- No revela si el correo existe; no se almacenan códigos en claro; los códigos no llegan a logs ni eventos.
- **Dependencia a decidir:** `IEmailSender` hoy solo envía el código de verificación. Enviar el de restablecimiento exige ampliar ese contrato (una operación nueva) y su implementación SMTP, que esta entrega no modifica; la 8.2 requiere esa autorización o una plantilla compartida.

## 6. Cambio seguro de correo (diseño)

Entidad `CambiosCorreo` (mismo patrón): `UsuarioId`, `NuevoCorreo` (normalizado), `HashCodigo`, expiración, uso, revocación, intentos.

1. Usuario autenticado y activo solicita el cambio con la **contraseña actual**; se comprueba que el nuevo correo no exista (unicidad) y se envía el código **al nuevo correo**.
2. El correo **no cambia** hasta confirmar. Al confirmar (código correcto, no vencido): se revalida la unicidad dentro de la transacción (el índice único de `Usuarios.Email` resuelve la carrera: la violación se responde 409 de forma específica), se aplica el cambio, se marca la cuenta como verificada con el nuevo correo, se incrementa `VersionSeguridad`, se revocan los refresh tokens y se registra `EmailChanged`.
3. Aviso al **correo anterior** (después de confirmar la transacción; un fallo de envío no revierte).
4. **Incumplimiento conocido:** `User.ChangeEmail` no reinicia `IsEmailVerified`. En 8.2 se sustituye por una operación de dominio que solo se invoca tras la confirmación y deja explícito el estado de verificación; la operación administrativa actual **sigue contenida** y no se modifica en esta entrega. **Implementado en la entrega 8.2.3 (§12).**

## 7. Propuesta de persistencia (NO implementada; requiere autorización y migración)

| Cambio | Detalle |
|---|---|
| `Usuarios.VersionSeguridad` | `int NOT NULL DEFAULT 0`. Se proyecta en la consulta de concesiones existente |
| `UsuarioRefreshTokens` | Índice por `UsuarioId` filtrado a no revocados para revocar todos de forma eficiente |
| `RestablecimientosContrasena` | Tabla descrita en §5, con índice único filtrado de «vigente por usuario» (validar contra SQL Server real) |
| `CambiosCorreo` | Tabla descrita en §6, con el mismo índice filtrado |
| `EventosSeguridad` | Sin cambio de esquema: nuevos tipos de evento `PasswordChanged`, `PasswordResetRequested`, `PasswordResetCompleted`, `EmailChangeRequested`, `EmailChanged`, `SessionsRevoked` (códigos en `SecurityEventTypes`) |
| Configuración | `PasswordReset:*` y `EmailChange:*` (secretos y vigencias) con validación al arrancar, sin valores en el repositorio |

Una única migración (`AddAccountSecurity`) en la 8.2, con su script revisado antes de aplicarse; no se aplica a ninguna base sin autorización. La unicidad filtrada y la concurrencia siguen **sin validar contra SQL Server real**.

## 8. Impacto sobre los clientes existentes

- **Frontend y móvil:** sin cambios de contrato en 8.1. En 8.2 el JWT gana un claim (opaco para el cliente); los tokens vigentes siguen funcionando. Tras un cambio de contraseña o de correo, las demás sesiones reciben 401 en su siguiente petición protegida y deben volver a iniciar sesión (comportamiento deseado).
- **`/users/me`:** una cuenta suspendida o eliminada con token vigente recibe 401 (antes 200): el cliente debe tratarlo como fin de sesión.
- **`/users/me/restrictions`:** una cuenta no activa recibe 401 (antes lista vacía).
- Los endpoints administrativos de contraseña y correo siguen contenidos (403); el panel actual que los use no funcionará hasta existir los flujos propios.

## 9. Alcance propuesto para la entrega 8.2

Implementar, en este orden y con autorización explícita de cada paso de esquema: (1) `VersionSeguridad`, claim `sv` y comparación en el evaluador, con revocación de todos los refresh tokens por usuario; (2) cambio de contraseña propio; (3) cambio seguro de correo con la corrección de la verificación; (4) restablecimiento de contraseña, que depende de ampliar el contrato de envío de correo. Todo con pruebas de dominio, de aplicación, relacionales y funcionales con JWT real, y una prueba de arquitectura que exija que **todo** flujo que modifica credenciales, correo o estado pase por el mecanismo común de invalidación. Fuera de 8.2: creación administrativa de cuentas, edición de perfil ajeno, permisos de lectura, validación en SQL Server real.

## 10. Implementado en la entrega 8.2.1: versión de seguridad e invalidación de sesiones

> **Estado: implementado en el código y probado con SQLite y pruebas funcionales; la migración `20261215232343_AddSecurityVersionToUsers` está INCORPORADA al repositorio pero NO aplicada a ninguna base de datos y la concurrencia real en SQL Server NO está validada.** No es una certificación de seguridad de producción. Quedan fuera (8.2.2 y siguientes): cambio y restablecimiento de contraseña, cambio de correo seguro.

### 10.1 Qué existe

- `User.SecurityVersion` (`int`, columna `Usuarios.VersionSeguridad NOT NULL DEFAULT 0`, `CK_Usuarios_VersionSeguridad >= 0`). Sin setter público; los usuarios existentes quedan en 0; nunca se devuelve en contratos HTTP.
- Claim `sv` en el access token (entero). Se conservan `sub/jti/iat/nbf/exp/iss/aud`, algoritmo, clave, duración y contratos de login/refresh. No se añaden roles ni permisos.
- `CurrentUser` interpreta `sv` (`SecurityVersionPolicy`): presente y válido → versión; ausente → `LegacyAbsent` solo dentro de la ventana; mal formado, negativo o duplicado → rechazado.
- `PermissionEvaluator` compara la versión con la leída por `AuthorizationReadService` en **cada** decisión (política, propiedad, `/me`, `/me/restrictions`, `GET /restrictions`); discrepancia → `Unauthenticated` → 401, sin revelar la versión. Un token invalidado en `GET /restrictions` obtiene solo la vista pública.
- `UserSessionInvalidator` (interno de Infrastructure) es el **único** mecanismo que incrementa la versión: `UPDATE ... SET v = v + 1 WHERE v < int.MaxValue` (falla cerrado en el límite), revoca todos los refresh tokens activos del usuario y registra `SessionsRevoked` (solo ids, versión y conteo) con `SecurityEventRecorder`; exige transacción abierta y no hace `SaveChanges`. No hay endpoint público ni administrativo para invocarlo.
- `AdministrativeWriter.SetUserStatusAsync` lo invoca en la misma transacción al pasar a `Suspended` o `Deleted`, antes de la guarda del último administrador (que revierte todo) y manteniendo la auditoría transaccional. `Unverified → Active` no invalida (no puede haber sesiones). El dominio no permite `Suspended → Active`; una reactivación hecha fuera de la API no revive tokens porque la versión ya subió.

### 10.2 Ventana de compatibilidad

Los tokens emitidos antes de 8.2.1 no llevan `sv`. Se aceptan como versión 0 **solo** mientras la cuenta esté en versión 0 y hasta `SecurityVersionPolicy.LegacyTokenCompatibilityEndsAtUtc` (2027-01-14, excede la vida de un access token y un refresh token de la 8.2.1 emitidos hoy con `sv`). Para retirar la compatibilidad: eliminar `LegacyAbsent` de `SecurityVersionPolicy.Interpret` (ausente → rechazado), borrar la constante y las pruebas de ventana; los clientes ya renuevan con `sv` por login/refresh.

### 10.3 Concurrencia (diseño; no demostrada en SQL Server)

El primer statement de login y rotación es `UPDATE Usuarios SET v = v WHERE Id AND Estado = 'Active' AND v = @esperada`: toma el bloqueo X de la fila, evalúa sobre el último valor confirmado (también con RCSI) y, si no afecta una fila, el resultado es `Superseded` (credenciales/refresh inválidos). El invalidador sube la versión primero y revoca después; la revocación del refresh token presentado es condicional (debe afectar 1 fila). No se usa `Lyria.AdminCapacity` en operaciones de autenticación. Las pruebas SQLite reproducen **secuencias** (invalidación confirmada entre lectura y escritura), no interleavings: **pendiente** validar con SQL Server real login vs suspensión, refresh vs suspensión, refresh vs revocación masiva, incrementos concurrentes y operaciones administrativas concurrentes.

### 10.4 Índice sobre `UsuarioRefreshTokens`

Rechazado: ya existe un índice por `UsuarioId` y la revocación masiva filtra por usuario; un índice filtrado `(UsuarioId) WHERE RevocadoEnUtc IS NULL` añadiría escritura en cada rotación para un volumen por usuario pequeño. Reevaluar con datos reales.

### 10.5 Pruebas

Automatizadas: dominio, aplicación, API (parsing de `sv`), funcionales con JWT real (stale/newer/ausente/mal formado/duplicado/manipulado, `/me`, `/me/restrictions`, `GET /restrictions`), arquitectura (único escritor, uso desde suspensión/eliminación, todo `[Authorize]` cubierto por motor). Relacionales (SQLite): invalidador, reversión por fallo de persistencia y de auditoría, último administrador, cancelación. Pendiente: SQL Server real y concurrencia.

### 10.6 Migración incorporada

`20261215232343_AddSecurityVersionToUsers` (+ Designer + `ModelSnapshot`) está en `src/Lyria.Infrastructure/Persistence/Migrations`, idéntica a la propuesta validada (mismos hashes). Orden: posterior a `20261214170125_AddAuthorizationPermissions`. Up: solo `ADD [VersionSeguridad] int NOT NULL DEFAULT 0` y `ADD CONSTRAINT [CK_Usuarios_VersionSeguridad] CHECK ([VersionSeguridad] >= 0)`; sin índices, tablas ni operaciones destructivas (una prueba de arquitectura lo exige). **No se ha aplicado**: aplicarla es una decisión de despliegue.

### 10.7 Reversión: el `Down` NO es una estrategia de rollback de seguridad

Qué pasa realmente al volver al backend anterior (el código previo ignora `sv`; la firma, el emisor, la audiencia y la vigencia se validan igual):

| Dato | Efecto del retorno | ¿Recupera validez? |
|---|---|---|
| Refresh tokens revocados en masa | La revocación es un dato (`UsuarioRefreshTokens.RevocadoEnUtc`); el `Down` no lo toca ni el código anterior lo ignora | **No** |
| Access tokens con `sv` desfasado (≤ 15 min, `ClockSkew = 0`) | El código anterior no compara `sv`: los acepta mientras no expiren y mientras su verificación de cuenta (en 8.1, cuenta activa por solicitud) los permita | **Sí, hasta su vencimiento**, solo para cuentas que sigan activas |
| Cuentas suspendidas/eliminadas | Siguen no activas: el código 8.1 las rechaza por solicitud; versiones anteriores a 8.1 solo rechazan el refresh y dejan vivir el access token hasta 15 min (comportamiento previo, no nuevo) | Solo en ese caso previo |
| `Down` aplicado (columna eliminada) y re-despliegue posterior | La versión vuelve a empezar en 0: un token antiguo con `sv` = N podría volver a coincidir cuando la cuenta alcance N | **Riesgo real** si hay reactivaciones fuera de la API |

Como la única vía de la API que sube la versión es suspender/eliminar (sin reactivación por API), el exceso de validez tras el retorno exige además una reactivación fuera de la API o un código anterior que no verifique la cuenta. Aun así, el diseño no debe depender de ello.

**Estrategia operativa segura (documentada, NO ejecutada):**
1. **No aplicar `Down` por defecto.** Dejar la columna y su restricción (el código anterior las ignora; el `DEFAULT 0` mantiene válidos los `INSERT` antiguos). El `Down` solo se justifica si hay que eliminar el esquema y debe ir precedido de lo siguiente.
2. Antes de volver al backend anterior, colocar el servicio en **modo de acceso restringido** (mantenimiento en el proxy/IIS) durante al menos `Jwt:AccessTokenMinutes` (15 min, `ClockSkew = 0`) para que expiren todos los access tokens emitidos con `sv` desfasado; o bien
3. **Rotar la clave de firma** (`Jwt:SigningKey`) al volver: invalida todos los access tokens vivos de golpe; los refresh tokens vigentes siguen sirviendo para obtener nuevos (los revocados no revivían). Es la opción con efecto inmediato; su coste es un refresh forzado a todos los clientes. La clave real no se toca desde este repositorio.
4. Antes de re-desplegar la 8.2.1 tras un `Down`, **no reiniciar versiones a 0** con tokens vivos: rotar también la clave o esperar 15 min con acceso restringido.
5. Auditar cuentas con `VersionSeguridad > 0` y estado `Active` (no deberían existir salvo reactivación manual): `SELECT UsuarioId FROM Usuarios WHERE VersionSeguridad > 0 AND Estado = 'Active';` y revisar cada una antes de reabrir el servicio.

### 10.8 Revisión de la concurrencia (inspección + pruebas; NO validada en SQL Server)

- **Transacción y contexto**: login, rotación y la invalidación usan el mismo `LyriaDbContext`/conexión dentro de una transacción explícita (`BeginTransactionAsync(ct)` en la execution strategy; el invalidador exige `CurrentTransaction`). Conteo de filas comprobado: guarda `== 1`, revocación del token presentado `== 1`, incremento `== 1`.
- **Orden de bloqueos**: todos los caminos toman primero la fila de `Usuarios` y después las de `UsuarioRefreshTokens` (login/rotación: guarda y luego escritura de tokens; invalidación: incremento y luego revocación). Logout toma solo la fila del token y no pide la del usuario (sin ciclo). `Lyria.AdminCapacity` la toma solo el camino administrativo, siempre antes que cualquier fila, y la autenticación nunca la pide: no hay ciclo posible por esa vía. Una operación administrativa puede esperar brevemente tras la fila de un usuario en pleno login (latencia, no deadlock).
- **Guarda de `UPDATE`**: `SET v = v` toma bloqueo de actualización/exclusivo sobre la fila; con U o X incompatibles con otros U/X, la invalidación espera a la transacción que se adelantó o la guarda ve la versión ya subida y devuelve `Superseded`. Esto no depende de que SQL Server conmute el bloqueo en una «actualización sin cambio». Con RCSI, el `UPDATE` relee el último valor confirmado. **No verificado empíricamente.**
- **Sin incrementos perdidos**: `SET v = v + 1` atómico en una sentencia, acotado a `< int.MaxValue`; sin lectura-modificación-escritura en la aplicación.
- **Emisión del access token**: solo tras `SessionWriteOutcome.Committed` y con la versión confirmada por la guarda (prueba de arquitectura + pruebas de aplicación).
- **Cancelación**: el `CancellationToken` llega a cada sentencia y a la transacción; pruebas de login, rotación y suspensión.
- **Defecto concreto hallado**: ninguno. No se añadieron mecanismos de bloqueo.
- **Límites de lo verificado**: las pruebas SQLite cubren secuencias (invalidación confirmada entre lectura y escritura), reversión y orden en el código; **no** el interleaving, el aislamiento ni los bloqueos de SQL Server. Pendiente: pruebas concurrentes reales (login/refresh/logout vs. suspensión, incrementos paralelos, dos administradores) y observación de deadlocks.
- **Observación para 8.2.2**: el seguimiento de EF escribe solo propiedades modificadas; cuando exista cambio de contraseña, el login que regenera el hash no debe pisar un cambio concurrente (ver diseño de §4).

### 10.9 Retirada de la compatibilidad `LegacyAbsent`

Límite exacto en UTC: `2027-01-14T00:00:00Z`; un token sin `sv` se acepta si y solo si el instante es estrictamente anterior (último instante aceptado: `2027-01-13T23:59:59.9999999Z`) **y** la versión de la cuenta es 0. Un access token dura 15 minutos y el reloj es `TimeProvider` (inyectable): las pruebas usan reloj fijo. Retiro: (1) borrar `LegacyAbsent` de `SecurityVersionClaimKind`/`SecurityVersionClaim`, (2) `Interpret` devuelve `Rejected` si no hay `sv`, (3) eliminar `LegacyTokenCompatibilityEndsAtUtc` y las pruebas de ventana, (4) ajustar `SecurityVersionArchitectureTests`. Puede hacerse antes de la fecha una vez desplegada la 8.2.1 y pasados 15 minutos.

## 11. Implementado en la entrega 8.2.2: cambio de contraseña propio

> **Estado: implementado y probado con dobles, SQLite y pruebas funcionales; la concurrencia real en SQL Server NO está validada y no se declara seguridad certificada para producción.** Sin migración nueva (no hay columnas ni tablas nuevas). Siguen sin implementar: restablecimiento de contraseña y cambio seguro de correo (entregas posteriores).

`PATCH /api/v1/users/me/password`, cuerpo `{ currentPassword, newPassword }`, `[Authorize]` sin política (igual que `/me`); responde **204 sin cuerpo y sin tokens** (decisión de la entrega: se sustituye el «token nuevo para el dispositivo» de §4 por «la persona debe autenticarse de nuevo»). Errores: 400 (contraseña actual incorrecta, nueva inválida o igual a la actual), 401 (sin token, token desactualizado, cuenta no activa), 409 (la cuenta cambió mientras se procesaba; reintentable), 429 (límite).

- **Identidad**: solo `ICurrentUser`; el comando no lleva identificador. El evaluador exige cuenta `Active` y versión de seguridad vigente (permiso base `profiles:update-own` sobre uno mismo).
- **Validación**: la nueva contraseña usa las reglas del registro móvil (8–128); la actual se acota a 128. Igualdad con la actual: misma cadena o verificación positiva contra el hash actual. Hashing existente (`IPasswordHasher`); sin historial ni tablas. La verificación de la contraseña actual ocurre **fuera** de la transacción (no mantiene bloqueos durante el hashing).
- **Transacción** (`PasswordChangeWriter`): (1) `AccountSecurityGuard` — `UPDATE ... SET v = v WHERE Id AND Estado='Active' AND VersionSeguridad=@versión-del-token AND HashContrasena=@hash-verificado` (primera escritura: toma la fila del usuario); (2) nuevo hash por el dominio; (3) `UserSessionInvalidator` (versión +1, todos los refresh tokens revocados, evento `SessionsRevoked`); (4) evento `PasswordChanged` (éxito) en la misma transacción; (5) `SaveChanges` y commit. Cualquier fallo (incluida la auditoría obligatoria) revierte todo. Si la guarda no afecta una fila → 409 y no cambia nada.
- **Concurrencia (diseño; no demostrada en SQL Server)**: dos cambios verificados contra la misma contraseña anterior se serializan en la guarda y el segundo ve otro hash y otra versión; un login o refresh que leyó antes queda `Superseded` (la versión subió); una suspensión intermedia deja la cuenta no activa y la guarda falla; un rehash del login entre la verificación y la escritura cambia el hash y produce 409 (benigno, reintentable). Orden de bloqueo idéntico al resto (usuario → refresh tokens); sin `Lyria.AdminCapacity`. Comparación del hash en SQL Server con la intercalación por defecto (no sensible a mayúsculas): irrelevante criptográficamente, porque además se exige la versión. **Pendiente:** pruebas concurrentes reales.
- **Auditoría**: éxito `PasswordChanged`/`Succeeded` (detalle `sessionsRevoked=n`) + `SessionsRevoked`, ambos en la transacción; contraseña actual incorrecta → `PasswordChanged`/`Denied` código `InvalidCurrentPassword` por el registrador independiente (mejor esfuerzo, sin contraseñas ni hashes). Sin cambios de esquema en `EventosSeguridad`.
- **Intentos repetidos**: política nombrada `LyriaPasswordChangeRateLimit` (por defecto 5 solicitudes / 900 s; opciones `RateLimiting:PasswordChange`, sin tocar `appsettings.json`) que **reutiliza** el limitador de ventana fija existente y particiona por **persona autenticada** (claim `sub` de un token ya validado; un token falsificado no consume la cuota ajena y cae a la IP remota real, sin cabeceras manipulables). Para ello `UseRateLimiter` pasa a ejecutarse **después** de `UseAuthentication` (antes de la autorización); las políticas anteriores se particionan por IP y no cambian. Limitaciones: cuenta todas las solicitudes (no solo las fallidas), es en memoria por instancia (se reinicia con el proceso y no se comparte entre instancias) y una sola partición por política (no combina persona e IP). Un limitador persistente por intentos fallidos requeriría estructuras nuevas y queda como propuesta.
- **Sin cambios**: `PATCH /users/{userId}/password` administrativo sigue contenido (403 para todos).

### 11.1 Deuda técnica: `ChangeUserPasswordCommandHandler` (ruta administrativa contenida)

- **Estado.** El handler anterior escribe el hash con `User.ChangePasswordHash` y `SaveChanges`. No sube `VersionSeguridad`, no revoca refresh tokens y no deja evento de seguridad: es un camino de escritura que evita `UserSessionInvalidator`. Solo es inofensivo porque `PATCH /api/v1/users/{userId}/password` está bajo `Lyria.Contained` (403 para todos, también para un administrador con todos los permisos).
- **Decisión.** El handler y la ruta se conservan sin cambios; no se habilita la ruta ni se implementa un cambio administrativo de contraseña.
- **Protecciones.** Una prueba de arquitectura falla si se retira o sustituye `Lyria.Contained` mientras el handler mantenga la escritura directa del hash sin invalidar sesiones; otra fija los únicos llamadores de `ChangePasswordHash`; una prueba funcional confirma el 403 para un administrador con todos los permisos del catálogo, sin escritura alguna.
- **Condición para habilitarla (todas, con autorización expresa).** (1) Rehacer el handler sobre una escritura transaccional que reutilice `UserSessionInvalidator` (versión, revocación de todos los refresh tokens y evento obligatorio en la misma transacción, con guarda de versión y de hash); (2) definir el permiso y el alcance administrativos aprobados y su auditoría (actor distinto del titular); (3) decidir la política sobre contraseñas conocidas por terceros (por ejemplo, forzar cambio en el siguiente inicio de sesión); (4) pruebas equivalentes a las del cambio propio, incluidas las de concurrencia pendientes en SQL Server real.

## 12. Implementado en la entrega 8.2.3: cambio seguro de correo propio

**Endpoints** (rutas contrastadas con `/me`, `/me/password` y `/email-verification/{resend,confirm}`): `POST /api/v1/users/me/email-change/request` (`{ currentPassword, newEmail }` → 202 `{ expiresAtUtc }`) y `POST /api/v1/users/me/email-change/confirm` (`{ code }` → 204). Contratos completos en [authentication-api.md](../api/authentication-api.md). Sin `UserId` del cliente: la identidad sale solo de `ICurrentUser`; la cuenta activa y la versión de seguridad vigente las decide el motor (permiso base `profiles:update-own` con destino propio). No se emiten tokens: la persona inicia sesión de nuevo con el nuevo correo.

**Flujo.** *Solicitud:* (1) identidad, cuenta activa y versión; (2) contraseña actual (fuera de la transacción; si falla, evento `EmailChangeRequested`/`Denied`); (3) correo nuevo distinto del actual y no usado por otra cuenta (409); (4) límites persistidos; (5) código de seis dígitos con el generador existente y HMAC (hasher y secreto de la verificación de correo, con separación de dominio: `email-change|{usuario}|{correo nuevo}|{código}`); (6) transacción: guarda de cuenta (activa + versión del token), revocación de las solicitudes vigentes anteriores, inserción y evento `EmailChangeRequested`; (7) **después del commit**, envío del código al **nuevo** correo. *Confirmación:* (1) identidad, motor; (2) solicitud vigente de la propia cuenta (no hay forma de nombrar otra); (3) vigente = no usada, no revocada, no vencida, con intentos y emitida bajo la versión de seguridad actual; (4) código por HMAC en tiempo constante; si no coincide, **se contabiliza el intento de forma persistente y atómica** (aunque la confirmación se deniegue), se revoca al agotar 5 intentos y se registra `EmailChanged`/`Denied` sin el código; (5) transacción, en este orden: guarda de cuenta → unicidad del correo nuevo → `User.ConfirmEmailChange` (correo nuevo **verificado**) → consumo de la solicitud (una sola sentencia condicionada) → `UserSessionInvalidator` (versión +1 y revocación de **todos** los refresh tokens, evento `SessionsRevoked`) → evento `EmailChanged` → `SaveChanges` → commit; cualquier fallo, incluida la auditoría obligatoria, revierte todo; (6) **después del commit**, aviso al correo **anterior** con el nuevo correo enmascarado.

**Dominio.** `User.ChangeEmail` (solo la operación administrativa, contenida) ahora reinicia `IsEmailVerified` cuando el correo cambia: un correo modificado sin verificación ya no conserva el estado verificado (regla 70). `User.ConfirmEmailChange` es la única operación que deja el correo nuevo verificado y solo la invoca la confirmación transaccional (prueba de arquitectura).

**Entidad `CambiosCorreo`** (`EmailChangeRequest`, invariantes en el dominio): `CambioCorreoId`, `UsuarioId` (FK sin cascada), `NuevoCorreo` (normalizado, ≤254), `CodigoHash` (HMAC hex de 64; el código nunca se persiste), `VersionCuentaSolicitud` (versión de seguridad que autorizó la solicitud), `FechaCreacion`, `FechaExpiracion` (15 min), `FechaUso`, `FechaRevocacion`, `IntentosFallidos` (≥0, máximo 5). La solicitud no guarda el correo anterior ni contraseñas ni tokens. **Una solicitud antigua no sirve** tras cambio de contraseña, suspensión u otro evento que invalide sesiones porque ese evento sube la versión de la cuenta y la solicitud exige la versión con la que se emitió (en el manejador y otra vez dentro de la sentencia de consumo). Índices: único filtrado `UX_CambiosCorreo_UsuarioId_Vigente` (`UsuarioId` WHERE `FechaUso IS NULL AND FechaRevocacion IS NULL`: como máximo una solicitud vigente por cuenta; mismo patrón que `UX_UsuarioRoles_Vigente`) e `IX_CambiosCorreo_UsuarioId_FechaCreacion` (último envío y conteo por ventana). **`EventosSeguridad` no cambia**: solo hay tipos nuevos (`EmailChangeRequested`, `EmailChanged`).

**Migración `AddEmailChangeRequests`** (`20261216162620`, **incorporada al repositorio en el cierre de la 8.2.3; no aplicada a ninguna base**; estrategia de despliegue y reversión en §12.1): crea únicamente la tabla, su PK, dos `CHECK`, la FK y los dos índices; la instantánea solo gana líneas (76 añadidas, 0 quitadas). *Impacto:* no toca datos existentes ni otras tablas; no hay solicitudes preexistentes. *Reversión (`Down`):* `DROP TABLE CambiosCorreo`; descarta las solicitudes pendientes y su historial, que no afectan a cuentas ni sesiones. Si se revierte con el código nuevo desplegado, los dos endpoints fallan (500 controlado): retirar primero el código o restringir esos endpoints. Los cambios de correo ya confirmados no se deshacen (el correo y la versión viven en `Usuarios`). La unicidad filtrada y la concurrencia siguen **sin validar contra SQL Server real**.

**Límites (justificación).** *Por persona autenticada, en memoria por instancia* (capa 1, mismo mecanismo que 8.2.2): solicitud 3 por 900 s (cada solicitud verifica una contraseña y envía un correo); confirmación 10 por 900 s (los intentos reales los limita la solicitud). *Persistidos por cuenta* (capa 2, no se eluden reiniciando el proceso ni cambiando de instancia): ≥60 s entre solicitudes y ≤5 solicitudes por 24 h, contando solicitudes de cualquier estado; 5 intentos fallidos por solicitud. Pedir códigos nuevos **no reinicia** el tope diario: como máximo 25 intentos de código por cuenta y día (≈ 25/10⁶ de probabilidad de acierto por día, y el atacante necesita además la sesión y la contraseña actual). Configurables con `EmailChange:*` y `RateLimiting:EmailChange{Request,Confirm}:*` (con valores por defecto; no se modificó `appsettings.json`).

**Envío de correo.** `IEmailSender` gana exactamente dos métodos (`SendEmailChangeCodeAsync` al nuevo correo y `SendEmailChangedNoticeAsync` al anterior); el adaptador SMTP reutiliza una única rutina de conexión/TLS/autenticación/envío (el mensaje de verificación no cambia de comportamiento). Nunca hay SMTP dentro de una transacción. *Si falla el envío inicial:* la solicitud ya está registrada (no se revierte; vence sola y la siguiente la revoca); la respuesta es **503** con un mensaje que dice que el código no se envió y nunca un éxito engañoso; el correo de la cuenta no cambió. *Si falla el aviso posterior al commit:* se registra una advertencia sin datos sensibles y la respuesta sigue siendo **204** (el cambio es efectivo; nunca se sugiere que se revirtió). *Limitaciones:* sin cola, reintento ni bandeja de salida (no se introduce infraestructura de mensajería sin autorización); el aviso al correo anterior puede perderse sin reintento; un buzón comprometido recibe el aviso solo si el cambio ocurre.

**Concurrencia (reutiliza `AccountSecurityGuard` y `UserSessionInvalidator`; orden usuario → refresh tokens; sin `Lyria.AdminCapacity`).** Dos confirmaciones del mismo código: la guarda las serializa y la segunda ve otra versión (`Superseded`); si la versión coincidiera, la sentencia de consumo no afecta ninguna fila. Dos cuentas con el mismo correo: la primera confirma; la segunda ve el correo ocupado (`EmailTaken`, 409) y, si la carrera cae entre la comprobación y la escritura, el índice único de `Usuarios.Email` la rechaza y se traduce igual. Cambio de contraseña ↔ confirmación, suspensión ↔ confirmación, login/refresh ↔ cambio de correo y nueva solicitud ↔ confirmación de la anterior (la nueva revoca la antigua) reproducidas en SQLite. **SQLite solo reproduce secuencias, no el aislamiento ni los bloqueos de SQL Server: la concurrencia real sigue sin validar.**

**Endpoint administrativo.** `PATCH /users/{userId}/email` y `ChangeUserEmailCommandHandler` se conservan sin cambios y **contenidos** (403 incluso para un administrador con todos los permisos). El handler escribe el correo sin código, sin verificar el nuevo correo y sin invalidar sesiones; una prueba de arquitectura exige `Lyria.Contained` mientras sea así. Habilitarlo requeriría autorización expresa y rehacerlo sobre este flujo. No se habilitan cambios de correo de terceros.

**Impacto sobre los clientes.** Contratos existentes sin cambios. Tras confirmar, todas las sesiones reciben 401 y la persona debe iniciar sesión con el **nuevo** correo. Se añaden los códigos de error `Users.NewEmailMustDiffer`, `Users.EmailChangeCodeInvalid`, `Users.EmailChangeConflict`, `Users.EmailChangeTooManyRequests` y `Users.EmailChangeDeliveryFailed`, y los estados HTTP 429 (límite persistido) y 503 en `ProblemDetails` (los valores nuevos de `ErrorType` se añadieron al final).

### 12.1 Cierre técnico de la 8.2.3: migración, despliegue y reversión

**Contratos HTTP definitivos (aprobados):** `POST /users/me/email-change/request` → **202** `{ expiresAtUtc }`; `POST /users/me/email-change/confirm` → **204**. Errores y `ProblemDetails` como en [authentication-api.md](../api/authentication-api.md). Login, refresh, logout, cambio de contraseña y verificación de correo no cambiaron. Inventario: **85 endpoints**.

**Migración incorporada.** `20261216162620_AddEmailChangeRequests` (+ Designer y actualización de la instantánea: 76 líneas añadidas, 0 quitadas) es posterior a `AddSecurityVersionToUsers`. Su `Up` crea solo `CambiosCorreo` (PK, dos `CHECK`, FK con `RESTRICT`, índice `IX_CambiosCorreo_UsuarioId_FechaCreacion` y único filtrado `UX_CambiosCorreo_UsuarioId_Vigente`); su `Down` solo hace `DROP TABLE`. El SQL generado coincide con el de la propuesta validada. Pruebas de arquitectura fijan el contenido exacto, el orden, las huellas de todas las migraciones históricas y la coherencia entre instantánea, diseñador, migración y configuración; `has-pending-model-changes` sale sin cambios pendientes.

**Estrategia de despliegue.** (1) Revisar el script (`up.sql`: una transacción, solo `CREATE TABLE` y dos `CREATE INDEX`; no toca filas existentes). (2) Con `Database__ApplyMigrationsOnStartup=true` ([ADR-023](../adr/ADR-023-automatic-migrations-on-startup.md)) la migración se aplica sola al arrancar la nueva versión de la API; con `false`, aplicar el script antes de desplegar. (3) **No desplegar el código sin la tabla**: los dos endpoints nuevos responderían 500 (el resto de la API no usa `CambiosCorreo`). (4) Respaldo previo habitual de la base antes de aplicar. Nada de esto se ejecutó: **no se aplicó ninguna migración a ninguna base**.

**Estrategia de reversión.** *Código:* volver a la versión anterior de la API deja `CambiosCorreo` sin uso inofensivo (nadie la lee); es la reversión preferible. *Esquema (`Down`):* `DROP TABLE CambiosCorreo`; elimina las solicitudes pendientes y su historial (códigos HMAC, intentos, fechas), que **no son datos de cuenta**: ninguna cuenta, sesión ni correo depende de ellas. **El `Down` NO revierte los cambios de correo ya confirmados**: el correo nuevo, su estado verificado y la versión de seguridad viven en `Usuarios` y permanecen; las sesiones revocadas siguen revocadas y los access tokens anteriores siguen rechazados (la versión no baja). Tras eliminar la tabla con la versión nueva desplegada, los dos endpoints fallan con 500. Para devolver una cuenta a su correo anterior hay que hacerlo como operación explícita y auditada, no con el `Down`. Si se retrocede el código a una versión que no conoce el claim `sv`, aplica lo de §10.7 (los tokens con versión antigua podrían aceptarse hasta 15 min): restringir el acceso o rotar la clave de firma.

### 12.2 Revisión de seguridad (hallazgos)

Clasificación: **D** defecto comprobado, **R** riesgo potencial, **X** decisión de diseño.

| Punto | Evidencia | Estado |
|---|---|---|
| Identidad solo desde `ICurrentUser`; comandos sin identificadores | Pruebas de arquitectura y de aplicación (comandos sin `Guid`/`UserId`); funcional: `userId` del cuerpo ignorado | Cumple |
| Contraseña actual, cuenta activa y versión vigente | Manejadores (motor + `AcceptedVersion`); funcionales 401/400 | Cumple |
| Normalización y unicidad | `User.NormalizeEmail`; comprobación al solicitar y **otra vez dentro de la transacción**; índice único de `Usuarios.Email` como último recurso | Cumple |
| Código criptográfico, consumo único, comparación segura | `RandomNumberGenerator.GetInt32`; HMAC-SHA256 con `FixedTimeEquals`; consumo en una sentencia condicionada | Cumple |
| Separación de propósito con la verificación de correo | El HMAC cubre `email-change\|{usuario}\|{correo}\|{código}`; el de verificación cubre solo `{código}`: nunca coinciden aunque compartan secreto (prueba con el hasher real). Un código no sirve para otro usuario, correo, solicitud ni funcionalidad | Cumple |
| Intentos fallidos persistentes y revocación | Incremento atómico y revocación al agotar 5; pruebas relacionales | Cumple |
| Solicitudes anteriores y cambios de versión | Una nueva revoca la anterior; la versión de la cuenta debe coincidir con la de la solicitud | Cumple |
| Sin secretos en logs ni eventos | Pruebas de eventos, de logs de los manejadores y del adaptador SMTP | Cumple |
| Reversión integral | Triggers que fallan en la revocación de tokens y en la auditoría: todo revierte | Cumple |
| Esquema: CHECK, FK, índice único filtrado | Pruebas que ejecutan SQL contra el modelo (CHECK negativos rechazados; FK `RESTRICT`; un solo vigente por cuenta) | Cumple. El `varchar(64)` y el filtro del índice los hace cumplir SQL Server; SQLite no valida la longitud |
| **D — Aviso posterior cancelado** | El aviso al correo anterior usaba una excepción de cancelación que se propagaba y convertía un cambio ya confirmado en error | **Corregido en el cierre**: se absorbe y se registra; el cambio responde 204. Prueba incluida |
| R — Tope por ventana exacto | El tope (5/24 h) se evaluaba antes de la transacción: solicitudes simultáneas en vuelo podían superarlo en una unidad cada una | **Corregido en las correcciones de la 8.2.3 previas a la 8.2.4 (§12.6):** la comprobación está dentro de la transacción, tras la guarda |
| R — Enumeración de correos | Una persona autenticada que conoce su contraseña puede saber si un correo está registrado (409) | Aceptado por diseño (como el flujo de cuentas existente); limitado por 3 solicitudes/15 min y 5/24 h |
| X — Intentos por solicitud | Cada solicitud nueva reinicia solo su contador; el tope diario acota a 25 intentos/día/cuenta | Decisión de diseño |
| X — Comprobación del correo nuevo al solicitar | Revela existencia del correo a quien tiene sesión y contraseña | Decisión de diseño |

No se declara certificada la seguridad para producción.

### 12.3 Notificaciones de correo: comportamiento y consecuencias

- **Falla el envío del código:** la solicitud queda registrada (no se revierte) y la respuesta es 503 («no se pudo enviar el código»). Consecuencias: cuenta como una de las 5 solicitudes por 24 h y activa el intervalo de 60 s; no hay código recuperable (solo existe su HMAC), por lo que la persona debe solicitar de nuevo; la solicitud huérfana vence a los 15 min y la siguiente la revoca; el correo de la cuenta no cambió. No hay reintento ni cola.
- **Falla el aviso al correo anterior:** el cambio ya es efectivo; se registra una advertencia sin datos sensibles y se responde 204. Sin reintento.
- **Se pide otro código:** el anterior se revoca de inmediato (aunque siga vigente) y deja de servir; el intervalo y el tope persistidos se aplican siempre.
- **Cancelación tras el commit:** en la confirmación no altera el resultado (cambio efectivo, aviso absorbido). En la solicitud, si el cliente cancela durante el envío, la excepción de cancelación se propaga: la solicitud quedó registrada sin código entregado y no se reporta éxito.
- **Solicitud anterior aún vigente:** nunca coexisten dos (índice único filtrado y revocación en la misma transacción).
- **Notificar al correo anterior al solicitar (recomendación OWASP).** El flujo aprobado avisa **después de confirmar**. Las guías de OWASP para cambio de correo en cuentas sin autenticación multifactor recomiendan, además, notificar o pedir confirmación al correo **anterior** desde la solicitud (y no solo tras el cambio) para que el titular legítimo pueda reaccionar mientras la solicitud sigue pendiente. El flujo aprobado mitiga con: contraseña actual obligatoria, código enviado al nuevo correo, vigencia de 15 min, límites persistidos, invalidación total de sesiones y aviso posterior; **no** ofrecía una ventana de reacción previa. **Implementado después, con autorización (§12.6):** aviso preventivo al correo anterior al solicitar, sin código y sin conservar el aviso posterior. No se incorporó una confirmación obligatoria por el correo anterior, ni colas, reintentos, servicios externos o dependencias.

### 12.4 Concurrencia (revisión final)

Orden de bloqueo en todos los caminos: **fila del usuario (guarda) → `CambiosCorreo` → refresh tokens**; sin `Lyria.AdminCapacity`. Las solicitudes y confirmaciones de una misma cuenta se serializan en la guarda; los intentos fallidos son sentencias atómicas independientes (no necesitan la guarda). Una violación de unicidad de `Usuarios.Email` revierte la transacción y se traduce a `EmailTaken` (409) tras comprobar que otra cuenta tiene el correo; cualquier otra `DbUpdateException` se propaga (fail-closed). Secuencias reproducidas en SQLite: confirmaciones simultáneas del mismo código, solicitudes simultáneas del mismo usuario (queda una vigente), dos cuentas con el mismo correo, confirmación frente a cambio de contraseña (en ambos órdenes), suspensión, login y refresh, intentos fallidos concurrentes y creación simultánea frente al tope persistido (puede superarlo; ver 12.2). **SQLite no demuestra el aislamiento ni los bloqueos de SQL Server: la concurrencia real sigue sin validar y requiere pruebas en un servidor real autorizado.**

### 12.5 Ruta administrativa y condiciones para habilitarla

`PATCH /users/{userId}/email` sigue contenida con `Lyria.Contained` (403 incluso para un administrador con todos los permisos) y el handler no se habilitó. Condiciones previas: (1) autorización expresa; (2) reescribirlo sobre este flujo (solicitud con código al correo nuevo, verificación, `UserSessionInvalidator`, eventos y transacción única) o definir otra política aprobada; (3) permiso y alcance administrativos aprobados con actor distinto del titular en la auditoría; (4) aviso obligatorio al correo anterior y al nuevo; (5) decidir qué ocurre con las sesiones y contraseña del titular; (6) pruebas equivalentes a las del cambio propio y validación de concurrencia en SQL Server real.

### 12.6 Correcciones de la 8.2.3 previas a la 8.2.4

Autorizadas expresamente en el encargo de la 8.2.4. **Sin cambios de esquema ni de contratos HTTP** (el inventario sigue en 85 endpoints antes de la 8.2.4; la migración `AddEmailChangeRequests` no se tocó).

1. **Límites persistidos dentro de la transacción.** `EmailChangeWriter.RequestAsync` evalúa el intervalo mínimo (60 s) y el tope por ventana (5 solicitudes/24 h) **después de la guarda de cuenta** (que toma el bloqueo de la fila del usuario) y antes de revocar e insertar. Resultado nuevo `EmailChangeRequestOutcome.RateLimited` (→ 429 `Users.EmailChangeTooManyRequests`). El manejador ya no lee el conteo. Dos solicitudes simultáneas de la misma cuenta se serializan en la guarda y la segunda ve lo que la primera confirmó: el tope no se supera. La prueba que antes *demostraba* el sobrepaso ahora demuestra que no ocurre (en SQLite, que reproduce la secuencia; **el bloqueo real de SQL Server sigue sin validar**).
2. **Aviso preventivo al correo anterior.** Al solicitar, tras el commit y antes de enviar el código, se envía `SendEmailChangeRequestedNoticeAsync` al correo **actual**: nuevo correo enmascarado, vigencia de la solicitud y qué hacer si no fue la persona; **sin código**. Su fallo o cancelación se registra y no cambia la respuesta (el código al nuevo correo se envía igualmente); si el envío del código falla (503), el aviso ya salió porque la solicitud existe. Se conserva el aviso posterior a la confirmación. No hay confirmación obligatoria desde el correo anterior, ni endpoints, colas ni dependencias nuevas.
3. **Vinculación a la solicitud concreta.** El HMAC del código cubre ahora `email-change|{usuario}|{solicitud}|{correo nuevo}|{código}`. El identificador de la solicitud ya existía (clave primaria): **no requirió columnas ni migración**. Los códigos emitidos antes de esta corrección **dejan de coincidir** (afecta como máximo a solicitudes pendientes de ≤15 min en el momento del despliegue: la persona pide un código nuevo); no hay contratos que cambien.
4. **Hallazgo adicional corregido (defecto comprobado).** El registro de fallos HTTP (`HttpFailureLoggingMiddleware`) solo omitía el cuerpo en rutas `/auth`, `/login`, `/token`, `/refresh-token`, `/password` y `/reset-password`, y el redactor solo enmascaraba la clave `password`: una solicitud a `/users/me/email-change/*` que terminara en 400/409 habría guardado `currentPassword` en claro en la base de registros. Corrección: `/email-change` se añade a las rutas sensibles (sin cuerpos) y `currentPassword` y `newPassword` al redactor. Pruebas en `Lyria.Api.UnitTests`. El cambio de contraseña propio (`/users/me/password`) ya estaba cubierto por la ruta `/password`.

Línea base tras estas correcciones: **4438 pruebas, 0 fallos** (+9 sobre 4429; ver el informe de la 8.2.4 para el desglose).

## 13. Implementado en la entrega 8.2.4: recuperación y restablecimiento de contraseña

**Contratos definitivos.** `POST /api/v1/auth/password-reset/request` `{ "email" }` → **202** `{ "message" }` (idéntico siempre); `POST /api/v1/auth/password-reset/confirm` `{ "email", "code", "newPassword" }` → **204** sin cuerpo. Ambos **anónimos** (`[AllowAnonymous]`; no requieren ni usan access token), JSON, `ProblemDetails` en errores. Inventario: **87 endpoints** (85 + 2; ninguno retirado ni modificado). Rutas en `Lyria.Api/Controllers/V1/PasswordResetController.cs`, con la misma convención que `auth/email-verification/*`.

**Arquitectura.** Entidad `PasswordResetRequest` (tabla `RestablecimientosContrasena`), independiente de las verificaciones y de los cambios de correo (no se reutilizan sus entidades). `IPasswordResetWriter` (transaccional) e `IPasswordResetRequestRepository` (lectura sin seguimiento); `RequestPasswordResetCommandHandler` y `ConfirmPasswordResetCommandHandler` (CQRS con `Mediator`); `PasswordResetBinding` (ligadura del código); `IPasswordResetDefaults`/`PasswordResetOptions` (política con valores por defecto: **sin tocar `appsettings.json`**). Se reutilizan: `User.NormalizeEmail`, `IUserRepository.GetByEmailAsync`, `IEmailVerificationCodeGenerator` (CSPRNG) e `IEmailVerificationCodeHasher` (HMAC-SHA256 con comparación en tiempo constante y el secreto existente), `AccountSecurityGuard`, `UserSessionInvalidator`, `SecurityEventFactory`/`SecurityEventTypes`/`ISecurityEventRecorder`, `IPasswordHasher`, la política de contraseñas del registro, `IEmailSender`/`SmtpEmailSender` (dos métodos nuevos: código y aviso posterior) y el mecanismo de rate limiting.

### 13.1 Solicitud
- Normaliza el correo; solo una cuenta **Active** con correo **verificado** recibe código. Cualquier otra situación (inexistente, suspendida, eliminada, sin verificar), un límite persistido alcanzado, una carrera con otro evento de cuenta o un fallo del proveedor de correo devuelve **la misma respuesta 202**. No hay camino público que devuelva un error dependiente de la cuenta.
- No modifica contraseña, estado ni versión de seguridad, no cierra sesiones y no bloquea la cuenta.
- Transacción del escritor: guarda de cuenta (activa + versión leída) → límites persistidos → revoca solicitudes anteriores → inserta la nueva → evento `PasswordResetRequested` → commit. Envío del código **después** del commit; un fallo se registra (sin datos sensibles) y no cambia la respuesta. Una cancelación del cliente durante el envío se propaga (la solicitud quedó registrada; no se reporta éxito).
- Residual conocido (temporización): la ruta de una cuenta elegible hace más trabajo (escritura y envío) que la de una inexistente; con mediciones finas de tiempo podrían distinguirse. No se añadió relleno temporal ni colas (requeriría autorización: p. ej. retardo mínimo constante o envío fuera de banda). Mitigan: límite por IP, límites persistidos por cuenta y respuestas idénticas en contenido.

### 13.2 Confirmación
Validaciones: cuenta activa y correo verificado; solicitud pendiente de la cuenta; no vencida, usada ni revocada; intentos < 5; **emitida bajo la versión de seguridad vigente**; código correcto (HMAC ligado a propósito, usuario, **solicitud**, correo; comparación en tiempo constante). Todos los rechazos son el mismo 400 `PasswordReset.InvalidCode`. Una contraseña nueva que incumple la política recibe un 400 de **validación** antes de consultar la cuenta (no depende de su estado) y **no consume el código**. Un código incorrecto sobre una solicitud aplicable cuenta un intento de forma **persistente** (sentencia atómica independiente) y registra un evento `PasswordReset` de denegación sin el código; al 5.º intento la solicitud se revoca.

Transacción del escritor (orden de la guarda): (1) `AccountSecurityGuard` con la versión leída → (2) consumo de la solicitud en **una sola sentencia condicionada** (no usada, no revocada, no vencida, intentos < máx., versión esperada) → (3) revoca las demás solicitudes pendientes → (4) `User.ChangePasswordHash` → (5) `UserSessionInvalidator` (sube `VersionSeguridad`, revoca **todos** los refresh tokens y registra `SessionsRevoked`) → (6) evento `PasswordReset` (éxito, `sessionsRevoked=N`) → (7) `SaveChanges` y commit. Cualquier fallo (incluida la auditoría obligatoria) revierte todo. El hashing de la nueva contraseña se hace **fuera** de la transacción y solo con el código ya demostrado. No hay actualización directa del hash que evite al invalidador (prueba de arquitectura: solo `PasswordChangeWriter`, `PasswordResetWriter`, el rehash de login y el handler administrativo contenido llaman a `ChangePasswordHash`).

### 13.3 Sesiones
Tras restablecer: `VersionSeguridad` +1, **todos** los refresh tokens revocados, access tokens anteriores rechazados (401 por `sv`), solicitudes de recuperación pendientes invalidadas y **solicitudes de cambio de correo pendientes inservibles** (su versión ya no corresponde; prueba con `EmailChangeWriter`). No se generan tokens ni se inicia sesión: el cliente debe llamar a `POST /api/v1/auth/login` con la nueva contraseña. La contraseña anterior deja de servir (el hash cambió; probado con el hasher real).

### 13.4 Criptografía
Mismo secreto y generador que la verificación y el cambio de correo, con **separación de propósito** en la cadena que se firma: `password-reset|{usuario}|{solicitud}|{correo}|{código}` (verificación: solo `{código}`; cambio de correo: `email-change|{usuario}|{solicitud}|{correo nuevo}|{código}`). Un código no sirve para otra funcionalidad, usuario, solicitud ni correo. Solo se persiste el HMAC (64 hex); el código viaja una vez por correo y no se registra en logs ni eventos. No se incorporan secretos a archivos de configuración.

### 13.5 Límites (todos configurables; valores por defecto)
| Capa | Valor | Dónde / justificación |
|---|---|---|
| Solicitud por **IP** | 5 / 900 s (`RateLimiting:PasswordResetRequest`) | En memoria por instancia; cada solicitud elegible provoca un correo. El 429 llega igual para cualquier correo (no depende de la existencia de la cuenta) |
| Confirmación por **IP** | 10 / 900 s (`RateLimiting:PasswordResetConfirm`) | En memoria; se suma a los intentos por solicitud |
| Intervalo mínimo por **cuenta** | 60 s (`PasswordReset:RequestCooldownSeconds`) | **Persistido**, dentro de la transacción; respuesta **silenciosa** (misma 202) |
| Tope por **cuenta** | 5 solicitudes / 24 h (`PasswordReset:MaximumRequestsPerWindow`, `RequestWindowHours`) | **Persistido**, cuenta solicitudes de cualquier estado: pedir un código nuevo no reinicia el conteo. Acota el volumen de correos hacia la víctima y los intentos totales a 25/día/cuenta |
| Intentos por **solicitud** | 5 (`PasswordReset:MaximumFailedAttempts`) | Persistido y atómico; al agotarse la solicitud se revoca |
| Vigencia | 15 min (`PasswordReset:ExpirationMinutes`) | Como verificación y cambio de correo |
Los 429 del limitador por IP no incluyen cuerpo ni información de la cuenta. Límite por correo en la capa en memoria: no se implementó (exigiría leer el cuerpo antes de autenticar y alojar estado por correo sin acotar); el límite por cuenta es el persistido. Sin CAPTCHA, Redis ni dependencias nuevas.

### 13.6 Concurrencia
Orden de bloqueo común: **fila del usuario (guarda) → `RestablecimientosContrasena` → refresh tokens**; sin `Lyria.AdminCapacity`. Secuencias reproducidas en SQLite (`PasswordResetWriterTests`): dos confirmaciones del mismo código (la segunda, `Superseded`); dos solicitudes simultáneas (queda una vigente, la última); solicitudes frente al tope persistido (no hay sobrepaso: la segunda es `RateLimited`); restablecimiento frente a cambio de contraseña (en ambos órdenes), cambio de correo, suspensión, login y refresh (ninguna sesión sobrevive); consumo concurrente de intentos fallidos (incrementos atómicos); solicitud nueva entre la lectura y la confirmación (la anterior se revoca); fallos al revocar tokens o al escribir auditoría (rollback total); cancelación; versión en el límite (`int.MaxValue`, fail-closed). **Qué requiere SQL Server real (sin validar):** que `UPDATE` de la guarda tome el bloqueo exclusivo de la fila bajo `READ COMMITTED` y serialice realmente las transacciones simultáneas; que el índice único filtrado `UX_RestablecimientosContrasena_UsuarioId_Vigente` rechace la segunda vigente; ausencia de interbloqueos con login/refresh/suspensión bajo carga. **SQLite no certifica nada de esto.**

### 13.7 Notificaciones
Código de recuperación (al correo verificado) y aviso posterior al restablecimiento (sin contraseñas ni códigos; recomienda contactar a soporte si no fue la persona). Ambos con `SmtpEmailSender`; el aviso se envía **después** del commit y su fallo o cancelación no convierte el éxito en error. Sin reintentos ni colas. Pruebas con dobles (ningún correo real).

### 13.8 Migración (INCORPORADA al repositorio en el cierre; NO aplicada a ninguna base)
`20261219090619_AddPasswordResetRequests` (+ Designer y actualización de la instantánea: 70 líneas añadidas, 0 quitadas), idéntica a la propuesta validada (los scripts `up.sql` y `down.sql` generados están en `…\scratchpad\propuesta-8.2.4\`). `dotnet ef migrations has-pending-model-changes` sale con código 0 («No changes have been made to the model since the last migration»).

- **`Up`:** solo `CREATE TABLE RestablecimientosContrasena` (9 columnas, PK, `CK_…_IntentosFallidos >= 0`, `CK_…_VersionCuentaSolicitud >= 0`, FK a `Usuarios` `ON DELETE NO ACTION`) y dos índices: `IX_RestablecimientosContrasena_UsuarioId_FechaCreacion` (último envío y conteo por ventana) y único filtrado `UX_RestablecimientosContrasena_UsuarioId_Vigente` (`WHERE FechaUso IS NULL AND FechaRevocacion IS NULL`: una sola vigente por cuenta, respaldo de la guarda). No toca tablas existentes ni filas. Justificación de columnas: no se añade ninguna que no sea necesaria (no se guarda el correo: el HMAC ya lo liga y un cambio de correo sube la versión).
- **`Down`:** `DROP TABLE RestablecimientosContrasena` y borrado de la fila del historial. Elimina solicitudes pendientes e historial (no son datos de cuenta). **No revierte restablecimientos ya confirmados**: el hash nuevo y la versión viven en `Usuarios` y permanecen; las sesiones revocadas siguen revocadas.
- **Despliegue (propuesto):** igual que §12.1 — con `Database__ApplyMigrationsOnStartup=true` ([ADR-023](../adr/ADR-023-automatic-migrations-on-startup.md)) la migración se aplica sola al arrancar; con `false`, aplicar el script antes. **No desplegar el código sin la tabla**: con una cuenta elegible, `request` y `confirm` responderían 500 (fallo cerrado del escritor); con una cuenta no elegible seguirían respondiendo 202 y 400, de modo que durante esa ventana el 500 delataría qué cuentas son elegibles. Respaldo previo habitual.
- **Reversión:** preferible volver al código anterior (la tabla sin uso es inofensiva); `Down` solo si se decide retirar el esquema.
- **Pruebas de arquitectura actualizadas en el cierre** (sin debilitarlas; cada una conserva sus aserciones y añade la nueva migración): `ThereAreNoMigrationsBeyondAddPasswordResetRequests…` y `TheSecurityVersionMigration_IsFollowedOnlyByTheApprovedEmailChangeAndPasswordResetMigrations…` (orden de las cuatro últimas), `TheMigration_FollowsAddSecurityVersionToUsers_…` (orden de las tres últimas) y `TheHistoricalMigrations_AreUnchanged…` (sigue fijando las huellas de todas las históricas; la nueva queda cubierta por la prueba nueva `ThePasswordResetMigration_UpCreatesOnlyItsTable_…`, que exige que el `Up` solo cree la tabla, sus restricciones, FK e índices y que el `Down` solo la elimine).

### 13.9 Flujo para el frontend (a implementar posteriormente; no se modificó el frontend)
1. Pantalla «Olvidé mi contraseña»: pide el correo → `POST /auth/password-reset/request`. Mostrar siempre el mensaje devuelto (o uno genérico) y avanzar a la pantalla de código; **no** afirmar que el correo existe. Manejar **429** (`Retry-After`) y deshabilitar el reenvío unos 60 s.
2. Pantalla de código y nueva contraseña: correo (conservado), código de 6 dígitos (puede empezar por 0) y nueva contraseña (misma política que el registro, 8–128 caracteres) → `POST /auth/password-reset/confirm`.
3. **204:** informar que la contraseña cambió y que debe iniciar sesión de nuevo; **descartar cualquier token local** (todas las sesiones quedaron cerradas) y llevar a `POST /auth/login`. No hay tokens en la respuesta.
4. **400 `PasswordReset.InvalidCode`:** «código inválido o vencido» (una sola causa para el usuario); ofrecer pedir un código nuevo. Un 400 de validación (`errors`) indica contraseña/código/correo con forma inválida y **no consumió** el código.
5. **429:** esperar `Retry-After`. Tras 5 intentos fallidos de un código hay que solicitar otro. No almacenar el código ni la contraseña.

### 13.10 Riesgos y limitaciones pendientes
Concurrencia real en SQL Server sin validar (§13.6); temporización residual entre cuentas elegibles e inexistentes (§13.1); limitadores por IP en memoria y por instancia (se reinician con el proceso y no se comparten entre instancias; el límite persistido por cuenta sí); un tercero puede provocar hasta 5 correos de recuperación por día a una víctima (acotado por el tope persistido); el aviso posterior no tiene reintentos; un fallo de base de datos en la ruta de una cuenta elegible produce 500 (fallo cerrado, no 202), que en una caída de la base o con la tabla ausente permite distinguir cuentas elegibles; la ruta administrativa `PATCH /users/{userId}/password` sigue contenida (403). **No se declara certificada la seguridad para producción.**
