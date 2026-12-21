/*
================================================================================
Lyria - Aprovisionamiento inicial del primer administrador (Fase 8, entrega 5)
================================================================================
ESTADO: PREPARADO PARA REVISION. NO HA SIDO EJECUTADO contra ninguna base de datos.
Requiere autorizacion expresa antes de ejecutarse y una ventana de mantenimiento.
Ver docs/operations/initial-admin-provisioning.md (precondiciones, revision y reversion).

QUE HACE (en una unica transaccion, con el bloqueo Lyria.AdminCapacity):
  1. Valida los parametros y que el usuario exista, este Active y tenga el correo verificado.
  2. Exige que NO exista ningun administrador efectivo (aprovisionamiento inicial o recuperacion).
  3. Crea un rol NUEVO y dedicado (nunca reutiliza uno existente) con exactamente los tres
     permisos administrativos aprobados.
  4. Crea una asignacion Global con Origen = Provisioning y autor NULL.
  5. Registra el evento AdminProvisioned con el operador de base de datos (SUSER_SNAME()).
  6. Comprueba que el usuario es ahora administrador efectivo; si no, ROLLBACK.

MODO DE USO (dos pasos):
  Paso 1 (validacion, no modifica nada):   @Execute = 0. Muestra el estado y un codigo de
                                           confirmacion. Siempre termina con ROLLBACK.
  Paso 2 (ejecucion):                      @Execute = 1, @ConfirmEmail y @ConfirmationCode
                                           con los valores del paso 1.

NO contiene correos, identificadores de usuario ni de rol reales: todos los valores los
suministra el operador. Los marcadores <...> deben reemplazarse; si quedan, el script aborta.
================================================================================
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

------------------------------------------------------------------ PARAMETROS DEL OPERADOR
DECLARE @Mode                nvarchar(10)     = N'<Provision|Recovery>';
DECLARE @AdminUserId         uniqueidentifier = NULL;               -- UsuarioId del futuro administrador
DECLARE @AdminEmail          nvarchar(254)    = N'<correo-del-administrador>';
DECLARE @RoleName            nvarchar(100)    = N'<nombre-del-rol-nuevo>';
DECLARE @MobileDefaultRoleId uniqueidentifier = NULL;               -- valor de MobileRegistration:DefaultRoleId
DECLARE @RecoveryReasonCode  varchar(40)      = NULL;               -- solo Recovery: NoAdministrators | AdminLockedOut | DataRepair
DECLARE @Execute             bit              = 0;                  -- 0 = validar y revertir; 1 = ejecutar
DECLARE @ConfirmEmail        nvarchar(254)    = NULL;               -- paso 2: repetir el correo
DECLARE @ConfirmationCode    varchar(8)       = NULL;               -- paso 2: codigo mostrado en el paso 1
------------------------------------------------------------------ FIN DE PARAMETROS

DECLARE @LockResource   sysname = N'Lyria.AdminCapacity';
DECLARE @LockResult     int;
DECLARE @NormalizedEmail nvarchar(254);
DECLARE @UserStatus     varchar(10);
DECLARE @EmailVerified  bit;
DECLARE @StoredEmail    nvarchar(254);
DECLARE @Admins         int;
DECLARE @MobileRolePermissions int;
DECLARE @PermissionsFound int;
DECLARE @PreviousProvisioning int;
DECLARE @ExpectedCode   varchar(8);
DECLARE @NewRoleId      uniqueidentifier = NEWID();
DECLARE @NewAssignmentId uniqueidentifier = NEWID();
DECLARE @Now            datetime2 = SYSUTCDATETIME();
DECLARE @Operator       nvarchar(128) = SUSER_SNAME();

BEGIN TRY
    -- 1. Validacion de parametros (sin tocar datos).
    IF @Mode NOT IN (N'Provision', N'Recovery')
        THROW 50010, 'Parametro @Mode invalido: use Provision o Recovery.', 1;
    IF @AdminUserId IS NULL OR @MobileDefaultRoleId IS NULL
        THROW 50011, 'Debe indicar @AdminUserId y @MobileDefaultRoleId.', 1;
    IF @AdminEmail LIKE N'<%' OR @RoleName LIKE N'<%' OR @AdminEmail NOT LIKE N'%_@_%._%'
        THROW 50012, 'Reemplace los marcadores <...> por valores reales (correo con formato valido).', 1;
    IF LEN(LTRIM(RTRIM(@RoleName))) < 2
        THROW 50013, 'El nombre del rol debe tener al menos 2 caracteres.', 1;
    IF @Mode = N'Recovery' AND ISNULL(@RecoveryReasonCode, '') NOT IN ('NoAdministrators', 'AdminLockedOut', 'DataRepair')
        THROW 50014, 'El modo Recovery exige @RecoveryReasonCode: NoAdministrators, AdminLockedOut o DataRepair.', 1;
    IF @Mode = N'Provision' AND @RecoveryReasonCode IS NOT NULL
        THROW 50015, '@RecoveryReasonCode solo se usa en el modo Recovery.', 1;

    SET @NormalizedEmail = LOWER(LTRIM(RTRIM(@AdminEmail)));
    SET @RoleName = LTRIM(RTRIM(@RoleName));

    BEGIN TRANSACTION;

    -- 2. Bloqueo comun de coordinacion (el mismo que usan las operaciones de la API).
    EXEC @LockResult = sp_getapplock
        @Resource = @LockResource,
        @LockMode = 'Exclusive',
        @LockOwner = 'Transaction',
        @LockTimeout = 10000;
    IF @LockResult < 0
        THROW 50020, 'No se obtuvo el bloqueo Lyria.AdminCapacity: hay otra operacion administrativa en curso. Reintente.', 1;

    -- 3. El usuario: identificado de forma inequivoca por UsuarioId Y correo; activo y verificado.
    SELECT @UserStatus = [Estado], @EmailVerified = [EmailVerificado], @StoredEmail = [Email]
    FROM [Usuarios]
    WHERE [UsuarioId] = @AdminUserId;

    IF @StoredEmail IS NULL
        THROW 50030, 'El usuario indicado no existe.', 1;
    IF LOWER(@StoredEmail) <> @NormalizedEmail
        THROW 50031, 'El correo no corresponde al UsuarioId indicado.', 1;
    IF @UserStatus <> 'Active'
        THROW 50032, 'El usuario no esta en estado Active.', 1;
    IF @EmailVerified <> 1
        THROW 50033, 'El correo del usuario no esta verificado.', 1;

    -- 4. Rol nuevo y dedicado: el nombre no puede existir (no se reutilizan roles ajenos) y el
    --    rol predeterminado del registro movil no puede tener permisos privilegiados.
    IF EXISTS (SELECT 1 FROM [Roles] WHERE [Nombre] = @RoleName)
        THROW 50040, 'Ya existe un rol con ese nombre: use un nombre nuevo (no se reutilizan roles).', 1;
    IF EXISTS (SELECT 1 FROM [Roles] WHERE [RolId] = @NewRoleId)
        THROW 50041, 'Colision de identificador de rol; reintente.', 1;

    SELECT @MobileRolePermissions = COUNT(*) FROM [RolPermisos] WHERE [RolId] = @MobileDefaultRoleId;
    IF @MobileRolePermissions > 0
        THROW 50042, 'El rol predeterminado del registro movil tiene permisos privilegiados: corrijalo antes de continuar.', 1;

    SELECT @PermissionsFound = COUNT(*) FROM [Permisos]
    WHERE [Codigo] IN ('admin:manage-users', 'admin:manage-roles', 'admin:assign-roles');
    IF @PermissionsFound <> 3
        THROW 50043, 'El catalogo de permisos (Permisos) no contiene los tres permisos administrativos: aplique las migraciones.', 1;

    -- 5. Administradores efectivos actuales: usuario Active, asignacion Global vigente, rol activo y
    --    union de permisos que incluya los tres permisos administrativos.
    ;WITH GlobalGrants AS (
        SELECT DISTINCT u.[UsuarioId], p.[Codigo]
        FROM [Usuarios] u
        JOIN [UsuarioRoles] ur ON ur.[UsuarioId] = u.[UsuarioId]
        JOIN [Roles] r ON r.[RolId] = ur.[RolId]
        JOIN [RolPermisos] rp ON rp.[RolId] = r.[RolId]
        JOIN [Permisos] p ON p.[PermisoId] = rp.[PermisoId]
        WHERE u.[Estado] = 'Active'
          AND ur.[Activo] = 1 AND ur.[FechaFinalizacion] IS NULL AND ur.[AlcanceTipo] = 'Global'
          AND r.[Activo] = 1
          AND p.[Codigo] IN ('admin:manage-users', 'admin:manage-roles', 'admin:assign-roles')
    )
    SELECT @Admins = COUNT(*) FROM (
        SELECT [UsuarioId] FROM GlobalGrants GROUP BY [UsuarioId] HAVING COUNT(*) = 3
    ) AS effective;

    IF @Admins <> 0
        THROW 50050, 'Ya existen administradores efectivos: el aprovisionamiento/recuperacion solo se permite con cero. Use la API.', 1;

    SELECT @PreviousProvisioning = COUNT(*) FROM [EventosSeguridad]
    WHERE [TipoEvento] = 'AdminProvisioned' AND [Resultado] = 'Succeeded';
    IF @Mode = N'Provision' AND @PreviousProvisioning > 0
        THROW 50051, 'Ya hubo un aprovisionamiento: use el modo Recovery con su motivo.', 1;

    -- 6. Informacion para el operador: asignaciones existentes del usuario (solo lectura).
    SELECT ur.[UsuarioRolId], r.[Nombre] AS [Rol], ur.[AlcanceTipo], ur.[Activo], ur.[FechaFinalizacion], ur.[OrigenAsignacion]
    FROM [UsuarioRoles] ur JOIN [Roles] r ON r.[RolId] = ur.[RolId]
    WHERE ur.[UsuarioId] = @AdminUserId;

    -- 7. Confirmacion explicita: codigo derivado de los parametros (cambia si cambian).
    SET @ExpectedCode = LEFT(CONVERT(varchar(64), HASHBYTES('SHA2_256',
        CONCAT(CONVERT(varchar(36), @AdminUserId), '|', @NormalizedEmail, '|', @RoleName, '|', @Mode)), 2), 8);

    IF @Execute = 0
    BEGIN
        SELECT @Admins AS [AdministradoresEfectivosActuales], @Mode AS [Modo], @NormalizedEmail AS [Correo],
               @RoleName AS [RolNuevo], @ExpectedCode AS [CodigoDeConfirmacion],
               'VALIDACION: no se modifico nada (ROLLBACK). Para ejecutar: @Execute = 1, @ConfirmEmail y @ConfirmationCode.' AS [Resultado];
        ROLLBACK TRANSACTION;
        RETURN;
    END;

    IF @ConfirmEmail IS NULL OR LOWER(LTRIM(RTRIM(@ConfirmEmail))) <> @NormalizedEmail
        THROW 50060, 'La confirmacion del correo no coincide.', 1;
    IF @ConfirmationCode IS NULL OR @ConfirmationCode <> @ExpectedCode
        THROW 50061, 'El codigo de confirmacion no coincide: repita el paso 1.', 1;

    -- 8. Ejecucion.
    INSERT INTO [Roles] ([RolId], [Nombre], [Descripcion], [Activo], [FechaCreacion], [FechaActualizacion])
    VALUES (@NewRoleId, @RoleName, N'Rol administrativo dedicado creado por aprovisionamiento inicial.', 1, @Now, NULL);

    INSERT INTO [RolPermisos] ([RolId], [PermisoId], [FechaCreacion])
    SELECT @NewRoleId, [PermisoId], @Now FROM [Permisos]
    WHERE [Codigo] IN ('admin:manage-users', 'admin:manage-roles', 'admin:assign-roles');

    INSERT INTO [UsuarioRoles] (
        [UsuarioRolId], [UsuarioId], [RolId], [AlcanceTipo], [EstablecimientoId], [SedeId], [Activo],
        [FechaAsignacion], [FechaFinalizacion], [OtorgadoPorUsuarioId], [FinalizadoPorUsuarioId], [OrigenAsignacion])
    VALUES (
        @NewAssignmentId, @AdminUserId, @NewRoleId, 'Global', NULL, NULL, 1,
        @Now, NULL, NULL, NULL, 'Provisioning');

    INSERT INTO [EventosSeguridad] (
        [EventoSeguridadId], [FechaEvento], [TipoEvento], [Resultado], [ActorUsuarioId], [OperadorBaseDatos],
        [RecursoTipo], [RecursoId], [Codigo], [Detalle], [CorrelacionId])
    VALUES (
        NEWID(), @Now, 'AdminProvisioned', 'Succeeded', NULL, @Operator,
        'UserRole', @NewAssignmentId, NULL,
        CONCAT('mode=', @Mode, ';targetUser=', CONVERT(varchar(36), @AdminUserId),
               ';role=', CONVERT(varchar(36), @NewRoleId),
               CASE WHEN @Mode = N'Recovery' THEN CONCAT(';reason=', @RecoveryReasonCode) ELSE '' END),
        NULL);

    -- 9. Comprobacion posterior: el usuario debe ser ahora un administrador efectivo.
    IF (SELECT COUNT(DISTINCT p.[Codigo])
        FROM [UsuarioRoles] ur
        JOIN [Roles] r ON r.[RolId] = ur.[RolId]
        JOIN [RolPermisos] rp ON rp.[RolId] = r.[RolId]
        JOIN [Permisos] p ON p.[PermisoId] = rp.[PermisoId]
        JOIN [Usuarios] u ON u.[UsuarioId] = ur.[UsuarioId]
        WHERE ur.[UsuarioId] = @AdminUserId AND u.[Estado] = 'Active'
          AND ur.[Activo] = 1 AND ur.[FechaFinalizacion] IS NULL AND ur.[AlcanceTipo] = 'Global' AND r.[Activo] = 1
          AND p.[Codigo] IN ('admin:manage-users', 'admin:manage-roles', 'admin:assign-roles')) <> 3
        THROW 50070, 'Comprobacion posterior fallida: el usuario no es administrador efectivo. Se revierte.', 1;

    COMMIT TRANSACTION;

    SELECT 'APROVISIONADO' AS [Resultado], @NewRoleId AS [RolId], @NewAssignmentId AS [UsuarioRolId], @Operator AS [Operador];
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
