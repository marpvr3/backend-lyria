BEGIN TRANSACTION;
DROP INDEX [UX_ImagenesSede_ClaveAlmacenamiento] ON [ImagenesSede];

DECLARE @var nvarchar(max);
SELECT @var = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[ImagenesSede]') AND [c].[name] = N'ClaveAlmacenamiento');
IF @var IS NOT NULL EXEC(N'ALTER TABLE [ImagenesSede] DROP CONSTRAINT ' + @var + ';');
ALTER TABLE [ImagenesSede] DROP COLUMN [ClaveAlmacenamiento];

DECLARE @var1 nvarchar(max);
SELECT @var1 = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[ImagenesSede]') AND [c].[name] = N'TipoMime');
IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [ImagenesSede] DROP CONSTRAINT ' + @var1 + ';');
ALTER TABLE [ImagenesSede] DROP COLUMN [TipoMime];

DECLARE @var2 nvarchar(max);
SELECT @var2 = QUOTENAME([d].[name])
FROM [sys].[default_constraints] [d]
INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Establecimientos]') AND [c].[name] = N'LogoClaveAlmacenamiento');
IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [Establecimientos] DROP CONSTRAINT ' + @var2 + ';');
ALTER TABLE [Establecimientos] DROP COLUMN [LogoClaveAlmacenamiento];

DELETE FROM [__EFMigrationsHistory]
WHERE [MigrationId] = N'20261221021117_AddImageStorageMetadata';

COMMIT;
GO

