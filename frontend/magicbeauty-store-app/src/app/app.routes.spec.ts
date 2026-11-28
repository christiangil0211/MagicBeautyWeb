import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter, withComponentInputBinding } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import { routes } from './app.routes';

// La primera navegación de cada archivo carga las páginas completas del catálogo (~4 s);
// con la máquina ocupada supera los 5 s por defecto y la prueba falla sin motivo real.
vi.setConfig({ testTimeout: 15000 });

async function navigateAs(harness: RouterTestingHarness, url: string, authenticated = false) {
  let settled = false;
  const navigation = harness.navigateByUrl(url);
  void navigation.then(() => { settled = true; }, () => { settled = true; });
  const answerSession = () => TestBed.inject(HttpTestingController)
    .match(request => request.url.endsWith('/auth/session'))
    .forEach(request => request.flush({ isAuthenticated: authenticated, displayName: authenticated ? 'Admin' : null, canManageStore: authenticated }));
  while (!settled) {
    answerSession();
    await new Promise(resolve => setTimeout(resolve, 10));
  }
  answerSession();
  return navigation;
}

function setup() {
  TestBed.configureTestingModule({
    providers: [
      provideRouter(routes, withComponentInputBinding()),
      provideHttpClient(),
      provideHttpClientTesting()
    ]
  });
}

/** Responde como anónimo a la consulta de sesión que hacen el guard y el layout. */
function answerAnonymousSession(): void {
  TestBed.inject(HttpTestingController)
    .match(request => request.url.endsWith('/auth/session'))
    .forEach(request => request.flush({ isAuthenticated: false, displayName: null, canManageStore: false }));
}

it.each([
  ['/productos?q=labial', '/catalogo?q=labial'],
  ['/productos/ACO011', '/catalogo/ACO011'],
  ['/categoria/labios', '/catalogo/categoria/labios'],
  ['/catalogo?categoria=labios', '/catalogo/categoria/labios']
])('redirects %s to %s', async (from, to) => {
  setup();
  const harness = await RouterTestingHarness.create();
  await navigateAs(harness, from);
  expect(TestBed.inject(Router).url).toBe(to);
});

it('keeps an unknown address on its own not-found page instead of sending it home', async () => {
  setup();
  const harness = await RouterTestingHarness.create();
  await navigateAs(harness, '/nuevo');
  expect(TestBed.inject(Router).url).toBe('/nuevo');
  expect(harness.fixture.nativeElement.querySelector('app-not-found')).not.toBeNull();
});

it.each(['/', '/mayoristas', '/catalogo', '/catalogos', '/pedido', '/catalogo/ACO011', '/catalogo/categoria/labios'])('serves the portal route %s', async url => {
  setup();
  const harness = await RouterTestingHarness.create();
  await navigateAs(harness, url);
  expect(TestBed.inject(Router).url).toBe(url);
});

it.each(['/admin/products', '/admin/catalogs'])('keeps %s behind the guard for anonymous visitors', async url => {
  setup();
  const harness = await RouterTestingHarness.create();
  const navigation = harness.navigateByUrl(url);
  await new Promise(resolve => setTimeout(resolve));
  answerAnonymousSession();
  await navigation;
  expect(TestBed.inject(Router).url).toBe('/?login=1&returnUrl=' + encodeURIComponent(url));
});


it.each([
  ['/categoria/maquillaje', 'favoritos'],
  ['/productos', 'favoritos'],
  // Igual que el detalle del portal: sin banner.
  ['/productos/ACO011', undefined]
])('keeps authenticated store navigation outside the wholesale portal with the portal banner at %s', async (url, bannerTitle) => {
  setup();
  const harness = await RouterTestingHarness.create();
  await navigateAs(harness, url, true);
  expect(TestBed.inject(Router).url).toBe(url);
  const element = harness.fixture.nativeElement as HTMLElement;
  expect(element.querySelector('.hero__title')).toBeNull();
  expect(element.querySelector('app-store-layout .page-heading__title')?.textContent).toEqual(
    bannerTitle ? expect.stringContaining(bannerTitle) : undefined
  );
  expect(element.querySelector('app-portal-shell')).toBeNull();
  expect(element.querySelector('.store-menu__link--portal.active')).toBeNull();
  await navigateAs(harness, '/catalogo', true);
  expect(element.querySelector('app-portal-shell')).not.toBeNull();
  expect(element.querySelector('.page-heading__title')?.textContent).toContain('favoritos');
});


it('highlights the parent category when browsing an authenticated subcategory', async () => {
  setup();
  const harness = await RouterTestingHarness.create();
  await navigateAs(harness, '/categoria/rostro', true);
  TestBed.inject(HttpTestingController).match(request => request.url.endsWith('/categories/menu'))
    .forEach(request => request.flush([{ id: 2, name: 'Maquillaje', slug: 'maquillaje', children: [
      { id: 4, name: 'Rostro', slug: 'rostro', children: [] }
    ] }]));
  await harness.fixture.whenStable();
  harness.fixture.detectChanges();
  const element = harness.fixture.nativeElement as HTMLElement;
  expect(element.querySelector('.store-menu__link.active')?.textContent).toContain('Maquillaje');
  expect(element.querySelector('.store-menu__link--portal.active')).toBeNull();
});


it('returns to the store home after login and category navigation, with "Hazte mayorista" active only on its page', async () => {
  setup();
  const harness = await RouterTestingHarness.create();
  await navigateAs(harness, '/categoria/maquillaje', true);
  await navigateAs(harness, '/', true);
  const element = harness.fixture.nativeElement as HTMLElement;
  expect(TestBed.inject(Router).url).toBe('/');
  expect(element.querySelector('app-store-layout')).toBeNull();
  expect(element.querySelector('app-portal-shell app-home')).not.toBeNull();
  expect(element.querySelector('.home-slide__link img')?.getAttribute('src')).toBe('/images/campaigns/banner-calendario-magic-beauty-2026.jpg');
  expect(element.querySelector('.desktop-search')).not.toBeNull();
  expect(element.querySelector('.store-menu__link--portal')?.getAttribute('href')).toBe('/mayoristas');
  expect(element.querySelector('.store-menu__link--portal.active')).toBeNull();

  await navigateAs(harness, '/mayoristas', true);
  harness.fixture.detectChanges();
  expect(element.querySelector('app-benefits')).not.toBeNull();
  expect(element.querySelector('.store-menu__link--portal.active')).not.toBeNull();
});

it.each([false, true])('sends the old /mi-tienda home to the single store home (authenticated: %s)', async authenticated => {
  setup();
  const harness = await RouterTestingHarness.create();
  await navigateAs(harness, '/mi-tienda', authenticated);
  expect(TestBed.inject(Router).url).toBe('/');
  expect(harness.fixture.nativeElement.querySelector('app-portal-shell app-home')).not.toBeNull();
});

it('shows the store home to anonymous visitors with the header search and categories but without the admin menu', async () => {
  setup();
  const harness = await RouterTestingHarness.create();
  await navigateAs(harness, '/');
  const element = harness.fixture.nativeElement as HTMLElement;
  expect(element.querySelector('app-portal-shell app-home')).not.toBeNull();
  expect(element.querySelector('.desktop-search')).not.toBeNull();
  expect(element.querySelector('.store-menu')).not.toBeNull();
  expect(element.textContent).not.toContain('Gestionar y administrar');
  expect(element.textContent).not.toContain('Administrar tienda');
});

it.each([false, true])('sends the old /inicio URL to the home page (authenticated: %s)', async authenticated => {
  setup();
  const harness = await RouterTestingHarness.create();
  await navigateAs(harness, '/inicio', authenticated);
  expect(TestBed.inject(Router).url).toBe('/');
});

it.each([false, true])('keeps the campaign public regardless of session (%s)', async authenticated => {
  setup();
  const harness = await RouterTestingHarness.create();
  await navigateAs(harness, '/calendarios-de-adviento', authenticated);
  expect(TestBed.inject(Router).url).toBe('/calendarios-de-adviento');
  expect(harness.fixture.nativeElement.querySelector('app-advent-calendar')).not.toBeNull();
  expect(harness.fixture.nativeElement.querySelector('app-portal-shell')).toBeNull();
});
