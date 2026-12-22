import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { HOME_SLIDES, HomeSlide } from './home-slides';
import { PortalBannerComponent, isCategoryPath } from './portal-banner.component';

it.each([
  ['/catalogo/categoria/labiales', true],
  ['/categoria/maquillaje', true],
  ['/categoria/maquillaje/', true],
  ['/catalogo', false],
  ['/catalogo/ACO011', false],
  ['/productos', false],
  ['/', false],
  ['/admin/categories', false]
])('recognizes %s as a category page: %s', (path, expected) => {
  expect(isCategoryPath(path)).toBe(expected);
});

function render(slides: readonly HomeSlide[]) {
  TestBed.configureTestingModule({ imports: [PortalBannerComponent], providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(PortalBannerComponent);
  fixture.componentRef.setInput('banner', { title: 'Inicio' });
  fixture.componentRef.setInput('preview', slides);
  fixture.componentRef.setInput('showHeading', false);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

describe('imagen para celular', () => {
  const square = { url: 'https://blob/home-banners/1/m-mobile.webp', width: 1080, height: 1080 };

  it('serves the square image to phones and keeps the wide one for the rest', () => {
    const root = render([{ ...HOME_SLIDES[0], mobileImage: square }, HOME_SLIDES[1]]);
    const source = root.querySelector('.home-slide__media picture source');

    expect(source?.getAttribute('media')).toBe('(max-width: 640px)');
    expect(source?.getAttribute('srcset')).toBe(square.url);
    expect(source?.getAttribute('width')).toBe('1080');
    expect(root.querySelector('.home-slide__media picture img')?.getAttribute('src')).toBe(HOME_SLIDES[0].image);
    expect(root.querySelector('.home-slide__media')?.classList).toContain('home-slide__media--square');
  });

  it('keeps the wide stage when no banner has a square image', () => {
    const root = render(HOME_SLIDES);

    expect(root.querySelector('.home-slide__media--square')).toBeNull();
    expect(root.querySelector('.home-slide__media source')).toBeNull();
  });
});
