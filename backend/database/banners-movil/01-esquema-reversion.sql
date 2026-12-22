/*
  Imagen para celular de los banners del inicio. REVERSIÓN del 01. Solo si hay
  que volver atrás.

  Quita las columnas MobileImageUrl, MobileImageWidth y MobileImageHeight de
  dbo.HomeBanners (las imágenes quedan en el almacenamiento bajo home-banners/)
  y el registro de la migración. Antes hay que volver a publicar la versión
  anterior del API: el código nuevo usa las columnas.
*/
SET XACT_ABORT ON;
GO

BEGIN TRANSACTION;

IF OBJECT_ID(N'dbo.DF_HomeBanners_MobileImageWidth', N'D') IS NOT NULL
    ALTER TABLE [dbo].[HomeBanners] DROP CONSTRAINT [DF_HomeBanners_MobileImageWidth];

IF OBJECT_ID(N'dbo.DF_HomeBanners_MobileImageHeight', N'D') IS NOT NULL
    ALTER TABLE [dbo].[HomeBanners] DROP CONSTRAINT [DF_HomeBanners_MobileImageHeight];

IF COL_LENGTH(N'dbo.HomeBanners', N'MobileImageUrl') IS NOT NULL
    ALTER TABLE [dbo].[HomeBanners] DROP COLUMN [MobileImageUrl];

IF COL_LENGTH(N'dbo.HomeBanners', N'MobileImageWidth') IS NOT NULL
    ALTER TABLE [dbo].[HomeBanners] DROP COLUMN [MobileImageWidth];

IF COL_LENGTH(N'dbo.HomeBanners', N'MobileImageHeight') IS NOT NULL
    ALTER TABLE [dbo].[HomeBanners] DROP COLUMN [MobileImageHeight];

DELETE FROM [dbo].[__EFMigrationsHistory] WHERE [MigrationId] IN (N'20261222222119_AddHomeBannerMobileImage', N'20261130130218_AddHomeBannerMobileImage');

COMMIT;
GO
