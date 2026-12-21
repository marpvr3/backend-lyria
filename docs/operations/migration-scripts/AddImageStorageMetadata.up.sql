BEGIN TRANSACTION;
ALTER TABLE [ImagenesSede] ADD [ClaveAlmacenamiento] varchar(300) NULL;

ALTER TABLE [ImagenesSede] ADD [TipoMime] varchar(100) NULL;

ALTER TABLE [Establecimientos] ADD [LogoClaveAlmacenamiento] varchar(300) NULL;

CREATE UNIQUE INDEX [UX_ImagenesSede_ClaveAlmacenamiento] ON [ImagenesSede] ([ClaveAlmacenamiento]) WHERE [ClaveAlmacenamiento] IS NOT NULL;

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261221021117_AddImageStorageMetadata', N'10.0.9');

COMMIT;
GO

