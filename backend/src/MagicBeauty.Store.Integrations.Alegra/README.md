# Integración Alegra

Actualiza los productos de la tienda con los ítems de Alegra. Por ahora corre
**bajo demanda**: el administrador pulsa "Actualizar desde Alegra" en
Admin › Productos.

## Qué hace

### Cruce por id de Alegra

Cada producto queda asociado a su ítem de Alegra en la tabla `alegra.ProductLinks`
(producto ↔ id de Alegra). El id de Alegra nunca cambia, así que el cruce sobrevive a
cambios de referencia en Alegra.

- **Primera vez** que llega un ítem: se asocia al producto con la **misma referencia**
  (3 letras y 3 números, sin distinguir mayúsculas) o, si no existe, se crea.
- **Desde ahí**: se cruza solo por id. La referencia de Alegra deja de importar.
- Si dos ítems de Alegra tienen la misma referencia, solo el primero se asocia; el otro
  se reporta para que lo corrijan en Alegra.
- Si un producto se borra en la tienda, su vínculo se descarta en la siguiente corrida.

### Velocidad

Se compara primero contra el listado de la tienda (nombre, estado, existencias y precio
predeterminado) y contra la huella de la última descripción traída de Alegra. El detalle
de un producto solo se carga cuando algo difiere.

### Datos

| Dato | Comportamiento |
|---|---|
| Nombre y descripción | Se sobrescriben si Alegra trae un valor (si viene vacío, se conserva el de la tienda). |
| Estado | `inactive` en Alegra desactiva el producto; `active` lo activa. |
| Precios | Cada lista de Alegra se asigna **por su id** a un tipo de precio de la tienda (`PriceLists`). Por cada tipo mapeado: si Alegra trae precio (> 0), se actualiza o se crea; si no lo trae, se conserva el de la tienda y queda un aviso. Los tipos de precio no mapeados no se tocan. Cambiar un precio actualiza la fecha del producto. |
| Fotos | Producto sin imagen principal: se trae la foto favorita de Alegra (o la primera) y se guarda con origen `ALEGRA` y el id de la foto. Si la principal vino de Alegra y allí cambió, se reemplaza y se borra la anterior (registro y archivo). Las imágenes subidas en el administrador (`MANUAL`) **nunca** se reemplazan. Cada producto que queda sin imagen se reporta con su motivo. |
| Inventario | La existencia de la variante única queda igual a `availableQuantity` de Alegra, con un movimiento `ADJUSTMENT` ("Sincronización con Alegra"). Los productos **con tonos** no se tocan (se avisa en el resumen). |
| Referencias nuevas | Se crean **inactivas**, sin tonos y **sin marca** (`BrandId` NULL), para que el administrador les ponga marca, categorías e imágenes. |
| Marca | La decide solo la tienda (Admin › Marcas o la ficha del producto). La sincronización **nunca crea ni cambia** una marca. |

Se omiten (y se reportan) los ítems sin referencia, con un formato de referencia
distinto al de la tienda o repetidos. Un error en un producto no detiene a los demás.
Solo corre una actualización a la vez.

Los datos de la tienda pasan por los servicios de `Application` (`IProductService`,
`IBrandService`, `IPriceTypeService`): la integración no toca las tablas ni las entidades
de la tienda. Lo único que guarda es su propia tabla de vínculos, en el esquema `alegra`.

### Marca (a futuro)

Alegra hoy no trae la marca del ítem. Si en el futuro la trajera, **solo se usaría para llenar
la marca cuando el producto no tenga una** (`BrandId` NULL). Nunca reemplazaría la marca que
la tienda ya asignó. No está implementado: queda anotado como regla para cuando exista.


## Base de datos (esquema `alegra`)

La integración tiene su propio `AlegraDbContext`, en el esquema `alegra` y con su propio
historial de migraciones (`alegra.__EFMigrationsHistory`), sin llaves foráneas hacia `dbo`.

Aplicar la migración (desde `backend/`):

```powershell
# Desarrollo: directo contra tu base (la misma cadena DefaultConnection del API)
dotnet ef database update --project src/MagicBeauty.Store.Integrations.Alegra --startup-project src/MagicBeauty.Store.Integrations.Alegra --context AlegraDbContext --connection "<cadena de conexión>"

# Producción: script idempotente para revisarlo y ejecutarlo en Azure SQL
dotnet ef migrations script --idempotent --project src/MagicBeauty.Store.Integrations.Alegra --startup-project src/MagicBeauty.Store.Integrations.Alegra --context AlegraDbContext -o alegra.sql
```

Nuevas migraciones de la integración:

```powershell
dotnet ef migrations add <Nombre> --project src/MagicBeauty.Store.Integrations.Alegra --startup-project src/MagicBeauty.Store.Integrations.Alegra --context AlegraDbContext --output-dir Persistence/Migrations
```

## Configuración

Sección `Integrations:Alegra` (en Azure: `Integrations__Alegra__Token`, etc.):

```json
"Integrations": {
  "Alegra": {
    "Enabled": true,
    "Email": "correo-de-la-cuenta@alegra",
    "Token": "token-de-la-api",
    "PriceLists": [
      { "PriceListId": 1, "PriceTypeCode": "RETAIL" },
      { "PriceListId": 2, "PriceTypeCode": "WHOLESALE" }
    ]
  }
}
```

`PriceLists` asigna cada lista de precios de Alegra (por su **id**, en Alegra ›
Inventario › Listas de precios) a un tipo de precio de la tienda (por su código).
En la cuenta de Magic Beauty: lista 1 = General (Detal) y lista 2 = "Mayorista"
(tipo `amount`: Alegra trae el precio ya calculado en cada ítem). Alegra envía
`idPriceList` como texto ("2") o número; los dos se comparan bien con el id configurado.
Un mapeo con id 0 o negativo se ignora y se avisa en el resumen.

Inventario: se usa `inventory.availableQuantity`, el **total de todas las bodegas**
(p. ej. BodegaPasoancho + Principal), no una bodega en particular. Un valor negativo se
guarda como 0 y queda un aviso.

Fotos: la imagen principal es la de `images[].favorite = true` o, si no hay, la primera.
Se guarda su `images[].id` como referencia; la URL nunca se usa para comparar (lleva
firma y vencimiento). Una foto sin id se trae, pero no se puede detectar si cambió.

Para un tipo de precio nuevo (p. ej. distribuidor) basta con agregar una entrada. En
Azure: `Integrations__Alegra__PriceLists__0__PriceListId`, `..._0__PriceTypeCode`,
`..._1__PriceListId`, etc.

Si `PriceLists` está vacía se usa la configuración antigua de una sola lista:
`PriceListId` (por defecto 1) → `PriceTypeCode` (vacío = el tipo predeterminado).

El correo y el token son secretos: van en `appsettings.{Ambiente}.json` (no
versionado) o en la configuración de la App Service, nunca en el repositorio.
Con `Enabled: false` o sin credenciales, el botón no aparece y el endpoint responde 404.

## Endpoints (solo administradores)

- `GET  /api/integrations/alegra/status` → `{ "enabled": true }`
- `POST /api/integrations/alegra/products/sync` → resumen (`total`, `created`, `updated`,
  `unchanged`, `skipped`, `failed`, `issues[]`). 409 si ya hay una en curso, 502 si Alegra falla.

## Cómo retirarla

1. Backend: borrar esta carpeta, su línea en `MagicBeauty.Store.slnx`, la referencia en
   `MagicBeauty.Store.Api.csproj` y las dos líneas de `Program.cs`
   (`AddAlegraIntegration` y `MapAlegraIntegration`). Borrar `AlegraIntegrationTests.cs`.
2. Frontend: borrar `src/app/integrations/alegra/` y quitar `<app-alegra-sync-button>`
   (y su import) de la pantalla de productos.
3. Quitar la sección `Integrations:Alegra` de la configuración.
4. Base de datos: `DROP TABLE alegra.ProductLinks; DROP TABLE alegra.__EFMigrationsHistory; DROP SCHEMA alegra;`
   (no afecta ninguna tabla de la tienda).
