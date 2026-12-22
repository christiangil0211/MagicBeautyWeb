/*
  Alegra: diagnóstico de precios por mayor. SOLO LEE: no cambia nada.

  Ojo al leer las fechas: ProductService.SetPricesAsync borra y vuelve a crear
  TODAS las filas de precio del producto, así que CreatedAt/UpdatedAt de un
  precio es la última vez que se guardó cualquier precio del producto (p. ej. la
  primera sincronización con Alegra, 25-nov), no la fecha en que se cargó ese
  valor. Para saber de dónde salió un por mayor hay que mirar la fecha de
  creación del producto y el primer movimiento de inventario.
*/
SET NOCOUNT ON;

DECLARE @retail int = (SELECT Id FROM dbo.PriceTypes WHERE Code = N'RETAIL');
DECLARE @wholesale int = (SELECT Id FROM dbo.PriceTypes WHERE Code = N'WHOLESALE');

-- 1) Por mayor sospechoso: < 40 % del detal o mayor que el detal.
SELECT p.Reference, p.Name, r.Amount AS Detal, w.Amount AS PorMayor,
       CAST(100.0 * w.Amount / NULLIF(r.Amount, 0) AS decimal(6, 1)) AS PorcentajeDelDetal,
       p.CreatedAt AS ProductoCreado, w.CreatedAt AS PrecioGuardado,
       (SELECT MIN(m.CreatedAt) FROM dbo.InventoryMovements m
        JOIN dbo.ProductVariants v ON v.Id = m.ProductVariantId
        WHERE v.ProductId = p.Id) AS PrimerMovimiento,
       l.AlegraItemId, l.LinkedAt AS AsociadoAAlegra
FROM dbo.Products p
JOIN dbo.ProductPrices r ON r.ProductId = p.Id AND r.PriceTypeId = @retail AND r.IsActive = 1
JOIN dbo.ProductPrices w ON w.ProductId = p.Id AND w.PriceTypeId = @wholesale AND w.IsActive = 1
LEFT JOIN alegra.ProductLinks l ON l.ProductId = p.Id
WHERE w.Amount < r.Amount * 0.4 OR w.Amount > r.Amount
ORDER BY PorcentajeDelDetal;

-- 2) Productos sin precio por mayor activo.
SELECT COUNT(*) AS ProductosSinPorMayor
FROM dbo.Products p
WHERE NOT EXISTS (
    SELECT 1 FROM dbo.ProductPrices w
    WHERE w.ProductId = p.Id AND w.PriceTypeId = @wholesale AND w.IsActive = 1);

-- 3) MAS002 completo.
SELECT p.Reference, t.Code, pp.Amount, pp.IsActive, pp.CreatedAt, pp.UpdatedAt, p.CreatedAt AS ProductoCreado, p.UpdatedAt AS ProductoActualizado
FROM dbo.Products p
JOIN dbo.ProductPrices pp ON pp.ProductId = p.Id
JOIN dbo.PriceTypes t ON t.Id = pp.PriceTypeId
WHERE p.Reference = N'MAS002';
