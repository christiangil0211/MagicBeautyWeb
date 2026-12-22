import { DeferBlockBehavior, DeferBlockState, TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { provideRouter } from '@angular/router';
import { NEVER, Observable, of, throwError } from 'rxjs';

import { AuthService } from '../../../core/services/auth.service';
import { BrandService } from '../../../core/services/brand.service';
import { CatalogService } from '../../../core/services/catalog.service';
import { CategoryService } from '../../../core/services/category.service';
import { OrderDraftService } from '../../../core/services/order-draft.service';
import { CatalogProductListItem } from '../../../shared/models/product.model';
import { HomeComponent } from './home.component';

const product = (id: number, overrides: Partial<CatalogProductListItem> = {}): CatalogProductListItem => ({
  id,
  reference: 'ABC' + String(id).padStart(3, '0'),
  name: 'Producto ' + id,
  brandName: '',
  hasVariants: false,
  availableQuantity: 3,
  mainImageUrl: '/media/p' + id + '.jpg',
  categoryIds: [id],
  prices: [{ priceTypeCode: 'RETAIL', priceTypeName: 'Detal', amount: 10000 }],
  ...overrides
});

async function render(
  options: {
    tiles?: unknown[];
    products?: CatalogProductListItem[];
    admin?: boolean;
    tiles$?: Observable<unknown[]>;
    products$?: Observable<CatalogProductListItem[]>;
  } = {}
) {
  TestBed.configureTestingModule({
    imports: [HomeComponent],
    providers: [
      provideRouter([]),
      { provide: AuthService, useValue: { canManageStore: signal(options.admin ?? false), priceAudienceKey: signal('anonymous') } },
      { provide: CategoryService, useValue: { getHomeTiles: () => options.tiles$ ?? of(options.tiles ?? []), getHomeCarousels: () => of([]) } },
      { provide: CatalogService, useValue: { getBestSellers: () => of([]), getProducts: () => options.products$ ?? of(options.products ?? []) } },
      { provide: BrandService, useValue: { getPublicBrands: () => of([]) } }
    ],
    deferBlockBehavior: DeferBlockBehavior.Manual
  });
  await TestBed.compileComponents();

  const fixture = TestBed.createComponent(HomeComponent);
  fixture.detectChanges();
  // Favoritos y mapa se cargan al entrar en pantalla: aquí se muestran ya.
  for (const block of await fixture.getDeferBlocks()) {
    await block.render(DeferBlockState.Complete);
  }
  fixture.detectChanges();

  return { fixture, root: fixture.nativeElement as HTMLElement };
}

const text = (element: Element | null) => (element?.textContent ?? '').replace(/\s+/g, ' ');

it('links every featured category to its public catalog page, with no limit', async () => {
  const tiles = Array.from({ length: 10 }, (_, i) => ({ id: i, name: 'Cat ' + i, slug: 'cat-' + i, imageUrl: '/c' + i + '.jpg' }));
  const { root } = await render({ tiles });
  const links = Array.from(root.querySelectorAll('.tiles a.tile'));

  expect(links.length).toBe(10);
  expect(links[9].textContent).toContain('Cat 9');
  expect(links[0].getAttribute('href')).toBe('/catalogo/categoria/cat-0');
  expect(links[0].querySelector('img')?.getAttribute('loading')).toBe('lazy');
  // El nombre ya está en el enlace: la imagen es decorativa (alt vacío, sin repetir).
  expect(links[0].querySelector('img')?.getAttribute('alt')).toBe('');
  expect(links[0].textContent).toContain('Cat 0');
});

it('shows the category carousel controls only when the categories do not fit', async () => {
  const tiles = Array.from({ length: 3 }, (_, i) => ({ id: i, name: 'Cat ' + i, slug: 'cat-' + i, imageUrl: null }));
  const { root, fixture } = await render({ tiles });
  const arrows = () => Array.from(root.querySelectorAll('.tiles-carousel__arrow'));

  // Caben: las flechas guardan su lugar pero no se ven.
  expect(arrows().length).toBe(2);
  expect(arrows().every(arrow => arrow.classList.contains('tiles-carousel__arrow--idle'))).toBe(true);

  fixture.componentInstance.tilesOverflow.set(true);
  fixture.detectChanges();
  expect(arrows().some(arrow => arrow.classList.contains('tiles-carousel__arrow--idle'))).toBe(false);
});

const fallbackText = (root: HTMLElement, selector: string) => text(root.querySelector(selector + ' app-home-fallback'));

it.each([
  ['there are no featured categories', { tiles: [] }],
  ['the API fails', { tiles$: throwError(() => new Error('503')) }]
])('keeps the category section and its height with a static fallback when %s', async (_case, options) => {
  const { root } = await render(options);
  const section = root.querySelector('.shop-by-category')!;

  expect(section).not.toBeNull();
  // Las casillas siguen en la página (invisibles) para conservar el alto.
  expect(section.querySelectorAll('.tiles--reserve .tile--skeleton').length).toBe(6);
  expect(fallbackText(root, '.shop-by-category')).toContain('Explora nuestro catálogo');
  const links = Array.from(section.querySelectorAll('app-home-fallback a'), link => link.getAttribute('href'));
  expect(links[0]).toBe('/catalogo');
  expect(links[1]).toContain('https://wa.me/573127381185');
});

it('shows the fallback when the API takes longer than ten seconds', async () => {
  vi.useFakeTimers();
  try {
    const { root, fixture } = await render({ tiles$: NEVER, products$: NEVER });
    expect(root.querySelector('.shop-by-category .tile--skeleton')).not.toBeNull();
    expect(root.querySelector('app-home-fallback')).toBeNull();

    vi.advanceTimersByTime(10_000);
    fixture.detectChanges();

    expect(fallbackText(root, '.shop-by-category')).toContain('Explora nuestro catálogo');
    expect(fallbackText(root, 'app-home-favorites')).toContain('No pudimos mostrar los favoritos');
  } finally {
    vi.useRealTimers();
  }
});

it('tells an administrator how to fill an empty category section', async () => {
  const { root } = await render({ tiles: [], admin: true });
  expect(root.querySelector('.admin-hint a')?.getAttribute('href')).toBe('/admin/categories');
  expect(root.querySelector('.shop-by-category app-home-fallback')).toBeNull();
});

it('never shows out-of-stock or photo-less products among the favorites, and allows products without a brand', async () => {
  const products = [
    product(1),
    product(2, { availableQuantity: 0 }),
    product(3, { mainImageUrl: null }),
    product(4, { prices: [{ priceTypeCode: 'WHOLESALE', priceTypeName: 'Por mayor', amount: 8000 }] }),
    product(5, { brandName: 'Milagros' })
  ];
  const { root } = await render({ products });
  const cards = Array.from(root.querySelectorAll('app-home-favorites app-product-card'), card => text(card));

  expect(cards.length).toBe(3);
  expect(cards.join(' ')).toContain('Producto 1');
  expect(cards.join(' ')).toContain('Producto 4');
  expect(cards.join(' ')).toContain('Producto 5');
});

it('adds a favorite to the real order, like the digital catalog', async () => {
  const { root, fixture } = await render({ products: [product(1)] });
  const draft = TestBed.inject(OrderDraftService);
  const before = draft.itemCount();

  (root.querySelector('app-home-favorites .product-card__action') as HTMLButtonElement).click();
  fixture.detectChanges();

  expect(draft.itemCount()).toBe(before + 1);
  expect(draft.lines().some(line => line.reference === 'ABC001')).toBe(true);
});

it.each([
  ['no product is ready for the home page', { products: [product(1, { availableQuantity: 0 })] }],
  ['the catalog fails', { products$: throwError(() => new Error('503')) }]
])('keeps the favorites section with a fallback to the catalog and WhatsApp when %s', async (_case, options) => {
  const { root } = await render(options);
  const favorites = root.querySelector('app-home-favorites')!;

  expect(favorites.querySelector('h2')?.textContent).toBe('Productos favoritos');
  expect(favorites.querySelector('app-product-card')).toBeNull();
  expect(fallbackText(root, 'app-home-favorites')).toContain('No pudimos mostrar los favoritos');
  expect(favorites.querySelector('app-home-fallback a')?.getAttribute('href')).toBe('/catalogo');
});

it('shows the physical store with address, hours, WhatsApp, directions and a lazy map', async () => {
  const { root } = await render();
  const visit = root.querySelector('.visit') as HTMLElement;

  expect(visit.querySelector('h2')?.textContent).toBe('Visítanos en Cali');
  expect(text(visit)).toContain('Calle 13 # 44A - 26, Cali');
  expect(text(visit)).toContain('Lunes a sábado: 10:00 a. m. a 8:00 p. m.');
  expect(text(visit)).toContain('Domingo: cerrado');
  expect(text(visit)).toContain('+57 312 738 1185');
  const directions = Array.from(visit.querySelectorAll('a')).find(link => text(link).includes('Cómo llegar'));
  expect(directions?.getAttribute('href')).toBe('https://www.google.com/maps/dir/?api=1&destination=3.4137043,-76.533103');
  expect(directions?.getAttribute('target')).toBe('_blank');
  // El mapa (pin propio o embebido de respaldo) se prueba en store-map.component.spec.ts.
  expect(visit.querySelector('.visit__map app-store-map')).not.toBeNull();
});

it('invites businesses to the wholesale page and keeps the benefits strip', async () => {
  const { root } = await render();
  const strip = root.querySelector('.wholesale-strip') as HTMLElement;

  expect(text(strip)).toContain('¿Tienes un negocio?');
  expect(text(strip)).toContain('$100.000');
  expect(strip.querySelector('a')?.getAttribute('href')).toBe('/mayoristas');
  expect(root.querySelectorAll('.benefits .benefit').length).toBe(4);
});

it('has no h1 of its own: the fixed page title comes from the portal', async () => {
  const { root } = await render();
  expect(root.querySelector('h1')).toBeNull();
});
