import { TestBed } from '@angular/core/testing';

import { SocialButtonsComponent } from './social-buttons.component';

function render() {
  TestBed.configureTestingModule({ imports: [SocialButtonsComponent] });
  const fixture = TestBed.createComponent(SocialButtonsComponent);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

it('stacks TikTok on top of Instagram, each opening its profile in a new tab', () => {
  const links = Array.from(render().querySelectorAll<HTMLAnchorElement>('a.social__btn'));

  expect(links.map(link => link.getAttribute('aria-label'))).toEqual(['TikTok', 'Instagram']);
  expect(links.map(link => link.getAttribute('href'))).toEqual([
    'https://www.tiktok.com/@magicbeautycosmeticscali',
    'https://www.instagram.com/magicbeautycosmeticscali/'
  ]);

  for (const link of links) {
    expect(link.target).toBe('_blank');
    expect(link.rel).toContain('noopener');
    expect(link.querySelector('svg')?.getAttribute('aria-hidden')).toBe('true');
  }
});
