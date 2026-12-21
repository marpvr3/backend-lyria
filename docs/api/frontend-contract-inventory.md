# Inventario de contratos para el frontend

Estado: **cierre de la etapa de seguridad del backend**. Son los contratos HTTP **existentes y congelados** (87 acciones HTTP). No se añade ni se modifica ningún endpoint a partir de este documento. El detalle de cada flujo vive en los documentos enlazados; aquí se indica **qué** consumir, con qué credenciales y qué debe manejar el cliente.

## 1. Convenciones comunes

- Base: `/api/v1/...` (excepto `GET /api/health`). JSON (`Content-Type: application/json`). **HTTPS obligatorio**: los códigos, contraseñas y tokens viajan en el cuerpo.
- Autenticación: `Authorization: Bearer {accessToken}` (JWT HMAC-SHA256, 15 min). Refresh token opaco, de un solo uso (rotación obligatoria, 30 días).
- Errores: `ProblemDetails` (`application/problem+json`) con `title`, `status`, `detail` y `code` estable. Errores de validación: `ValidationProblemDetails` (`errors`). **No analizar `detail`**: usar `status` y `code`.
- Estados que el cliente debe manejar en todos los flujos: **400** validación/rechazo; **401** sin sesión válida (ver §2); **403** sin permiso (endpoints de gestión); **409** conflicto; **429** limitación (cabecera `Retry-After`, **sin cuerpo**); **503** servicio de correo no disponible (solo `email-change/request`); **500** error interno (no reintentar en bucle).
- **`401` significa fin de sesión.** Una cuenta suspendida o eliminada, o un access token emitido antes de un cambio de contraseña, de correo o de un restablecimiento, recibe 401 aunque el token no haya vencido. Ante 401 el cliente intenta **una** renovación (`/auth/refresh`); si también falla, vuelve al inicio de sesión y descarta los tokens.
- Los tokens nunca llegan en respuestas de cambio/restablecimiento de contraseña ni de cambio de correo: tras esos flujos **siempre hay que iniciar sesión de nuevo**.

## 2. Sesión

| Método y ruta | Auth | Éxito | Errores a manejar | Documento |
|---|---|---|---|---|
| `POST /auth/login` `{email, password}` | Público, limitado (10/60 s por IP) | **200** `{tokenType, accessToken, accessTokenExpiresAtUtc, refreshToken, refreshTokenExpiresAtUtc, user{userId,name,lastName,email,status}}` | 400 validación; 401 `Authentication.InvalidCredentials` (una sola respuesta para cuenta inexistente, contraseña errónea, cuenta no activa o sin verificar); 429 | [authentication-api.md](authentication-api.md) |
| `POST /auth/refresh` `{refreshToken}` | Público, limitado | **200** mismo cuerpo que login (el token anterior queda revocado) | 401 `Authentication.InvalidRefreshToken`; 429 | idem |
| `POST /auth/logout` `{refreshToken}` | Público | **204** (idempotente) | — | idem |
| `GET /users/me` | Bearer | **200** perfil | 401 | idem |
| `GET /users/me/restrictions` | Bearer | **200** lista | 401 | idem |

## 3. Alta y verificación de correo (cuenta móvil)

| Método y ruta | Auth | Éxito | Errores | Documento |
|---|---|---|---|---|
| `POST /mobile/registrations` | Público | **201** `{userId,name,lastName,email,status:"Unverified",restrictionIds}`; envía código al correo | 400; 404 (restricción inexistente); 409 correo ya registrado; 500/503 si el registro no está disponible | [mobile-registrations-api.md](mobile-registrations-api.md) |
| `POST /auth/email-verification/resend` `{email}` | Público, limitado | **202** mensaje genérico (idéntico exista o no la cuenta) | 400; 429 | [email-verification-api.md](email-verification-api.md) |
| `POST /auth/email-verification/confirm` `{email, code}` | Público, limitado | **204**: cuenta activada (ya puede iniciar sesión) | 400 `EmailVerification.InvalidCode` (único error); 429 | idem |

## 4. Cuenta propia (Bearer; la identidad sale solo del token)

| Método y ruta | Cuerpo | Éxito | Errores | Efecto en sesiones |
|---|---|---|---|---|
| `PATCH /users/me/password` | `{currentPassword, newPassword}` | **204** | 400 (`Users.CurrentPasswordIncorrect`, política, igual a la actual); 401; 409 `Users.PasswordChangeConflict`; 429 (5/900 s por persona) | **Todas** las sesiones se invalidan: iniciar sesión de nuevo |
| `POST /users/me/email-change/request` | `{currentPassword, newEmail}` | **202** `{expiresAtUtc}`; código al **nuevo** correo y aviso (sin código) al actual | 400 (`Users.CurrentPasswordIncorrect`, `Users.NewEmailMustDiffer`); 401; 409 (`Users.EmailAlreadyExists`, `Users.EmailChangeConflict`); 429 (3/900 s por persona, y límite por cuenta `Users.EmailChangeTooManyRequests`); 503 `Users.EmailChangeDeliveryFailed` | Ninguno hasta confirmar |
| `POST /users/me/email-change/confirm` | `{code}` | **204** (correo cambiado y verificado) | 400 `Users.EmailChangeCodeInvalid` (único error); 401; 409; 429 (10/900 s) | **Todas** las sesiones se invalidan; iniciar sesión con el **nuevo** correo |

Detalle: [authentication-api.md](authentication-api.md) (secciones «Cambio de contraseña propio» y «Cambio de correo propio»).

## 5. Recuperación de contraseña (anónimo)

| Método y ruta | Cuerpo | Éxito | Errores | Documento |
|---|---|---|---|---|
| `POST /auth/password-reset/request` | `{email}` | **202** `{message}` **siempre igual** | 400 (correo vacío/inválido); 429 por IP (5/900 s) | [authentication-api.md](authentication-api.md) |
| `POST /auth/password-reset/confirm` | `{email, code, newPassword}` | **204** sin tokens | 400 `PasswordReset.InvalidCode` (único error de rechazo) o 400 de validación (no consume el código); 429 por IP (10/900 s) | idem |

Flujo para la interfaz: [account-security-design.md §13.9](../architecture/account-security-design.md). El mensaje del 202 **no** debe interpretarse como «la cuenta existe». Tras 5 códigos erróneos hay que pedir otro. El código puede empezar por 0 (tratarlo como texto de 6 dígitos).

## 6. Catálogo público (sin credenciales)

`GET /public/catalogs`, `GET /public/establishments`, `GET /public/establishments/{slug}`, `GET /public/branches/{branchId}`, `GET /public/branches/{branchId}/open-status`, `GET /establishment-categories`, `GET /api/health`. Detalle y filtros en [establishment-categories-api.md](establishment-categories-api.md) y la [matriz](../architecture/authorization-endpoint-matrix.md).

## 7. Gestión (Bearer + permiso; para un panel administrativo, no para la app móvil)

Usuarios (`/users`, `/users/{id}`, estado), roles y asignaciones (`/roles`, `/users/{id}/roles`), restricciones (`/restrictions`, `/users/{id}/restrictions`), catálogos de servicios y categorías, establecimientos, sedes y su contenido (imágenes, horarios, horarios especiales, servicios, restricciones, zona horaria). Cada endpoint exige el permiso indicado en la [matriz de endpoints](../architecture/authorization-endpoint-matrix.md): 401 sin sesión, **403** sin permiso o sin alcance. Las operaciones **contenidas** responden **403 para todos** hasta que se apruebe su diseño: `POST /users`, `PATCH /users/{id}/email`, `PATCH /users/{id}/password`, y las lecturas que la matriz marca como contenidas. **El frontend no debe depender de ellas.**

## 8. Lo que el frontend debe implementar (checklist)

1. Almacenar tokens de forma segura; renovar con `/auth/refresh` una vez ante 401; cerrar sesión con `/auth/logout`.
2. Tratar `401` como fin de sesión y `403` como falta de permiso (sin reintento).
3. Respetar `Retry-After` en 429 y deshabilitar reenvíos ~60 s en los flujos con código.
4. Tras cambiar contraseña, cambiar correo o restablecerla: descartar tokens y pedir inicio de sesión.
5. No revelar si un correo existe (mensajes genéricos en recuperación, reenvío y login).
6. Nunca registrar ni persistir códigos ni contraseñas.
