/*
  Imagen para celular de los banners del inicio. 01: ESQUEMA. Se ejecuta ANTES
  de publicar el código.

  - Agrega a dbo.HomeBanners tres columnas: MobileImageUrl (NULL),
    MobileImageWidth y MobileImageHeight (0 por defecto). El código que hoy está
    en producción no las usa, así que sigue funcionando después de ejecutarlo.
  - Idempotente: revisa el esquema real antes de cada paso. Se puede ejecutar
    varias veces.
  - Registra la migración EF 20261222222119_AddHomeBannerMobileImage para que el
    historial del código y la base coincidan.

  Después: ejecuta 01-esquema-verificacion.sql. Si todo sale OK, se puede publicar.
  Las imágenes para celular se cargan luego desde Admin › Banners del inicio.
*/
SET XACT_ABORT ON;
GO

BEGIN TRANSACTION;

IF COL_LENGTH(N'dbo.HomeBanners', N'MobileImageUrl') IS NULL
    ALTER TABLE [dbo].[HomeBanners] ADD [MobileImageUrl] nvarchar(500) NULL;

IF COL_LENGTH(N'dbo.HomeBanners', N'MobileImageWidth') IS NULL
    ALTER TABLE [dbo].[HomeBanners] ADD [MobileImageWidth] int NOT NULL CONSTRAINT [DF_HomeBanners_MobileImageWidth] DEFAULT 0;

IF COL_LENGTH(N'dbo.HomeBanners', N'MobileImageHeight') IS NULL
    ALTER TABLE [dbo].[HomeBanners] ADD [MobileImageHeight] int NOT NULL CONSTRAINT [DF_HomeBanners_MobileImageHeight] DEFAULT 0;

-- Una versión anterior de este script registraba la migración como 20261130130218;
-- se renumeró para que quede después de AddProductImageSource (ya en producción).
DELETE FROM [dbo].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261130130218_AddHomeBannerMobileImage';

IF NOT EXISTS (SELECT 1 FROM [dbo].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261222222119_AddHomeBannerMobileImage')
    INSERT INTO [dbo].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261222222119_AddHomeBannerMobileImage', N'10.0.8');

COMMIT;
GO
