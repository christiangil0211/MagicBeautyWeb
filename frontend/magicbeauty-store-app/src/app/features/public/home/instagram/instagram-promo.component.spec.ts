import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';

import { INSTAGRAM_PROMO } from '../../../../core/constants/instagram';
import { InstagramPromoComponent } from './instagram-promo.component';

function render() {
  TestBed.configureTestingModule({ imports: [InstagramPromoComponent] });
  const fixture = TestBed.createComponent(InstagramPromoComponent);
  fixture.detectChanges();
  return { fixture, root: fixture.nativeElement as HTMLElement };
}

function setClipboard(writeText: (text: string) => Promise<void>) {
  Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } });
}

afterEach(() => {
  Reflect.deleteProperty(navigator, 'clipboard');
  vi.useRealTimers();
});

it('shows the promotion with the configured keyword and discount', () => {
  const { root } = render();

  expect(root.querySelector('h2')?.textContent).toContain(`${INSTAGRAM_PROMO.discountPercent} % OFF`);
  expect(root.querySelector('.ig-promo__subtitle strong')?.textContent).toBe(INSTAGRAM_PROMO.keyword);
});

it('opens the Instagram chat in a new tab', () => {
  const { root } = render();
  const dm = root.querySelector<HTMLAnchorElement>('a.ig-promo__btn--primary')!;

  expect(dm.getAttribute('href')).toBe('https://ig.me/m/magicbeautycosmeticscali');
  expect(dm.target).toBe('_blank');
  expect(dm.rel).toContain('noopener');
  expect(dm.textContent).toContain('Escribir por Instagram');
});

it('links Instagram, TikTok and Facebook with accessible names', () => {
  const { root } = render();

  expect(Array.from(root.querySelectorAll('.ig-promo__social a'), link => link.getAttribute('aria-label'))).toEqual([
    'Instagram',
    'TikTok',
    'Facebook'
  ]);
});

it('copies the keyword and says "Copiado", then goes back to its label', async () => {
  vi.useFakeTimers();
  const writeText = vi.fn().mockResolvedValue(undefined);
  setClipboard(writeText);
  const { fixture, root } = render();
  const button = root.querySelector<HTMLButtonElement>('button.ig-promo__btn--outline')!;

  expect(button.textContent).toContain('Copiar QUIERO5');

  button.click();
  await vi.waitFor(() => expect(writeText).toHaveBeenCalledWith('QUIERO5'));
  fixture.detectChanges();

  expect(button.textContent).toContain('Copiado');
  expect(root.querySelector('[role="status"]')?.textContent).toContain('QUIERO5 copiado');

  vi.advanceTimersByTime(3_000);
  fixture.detectChanges();

  expect(button.textContent).toContain('Copiar QUIERO5');
});

it('tells the visitor the keyword when the clipboard is not available', async () => {
  setClipboard(() => Promise.reject(new Error('denied')));
  const { fixture, root } = render();
  const button = root.querySelector<HTMLButtonElement>('button.ig-promo__btn--outline')!;

  button.click();
  await fixture.whenStable();
  await new Promise(resolve => setTimeout(resolve));
  fixture.detectChanges();

  expect(button.textContent).toContain('No se pudo copiar');
  expect(root.querySelector('[role="status"]')?.textContent).toContain('La palabra clave es QUIERO5');
});
