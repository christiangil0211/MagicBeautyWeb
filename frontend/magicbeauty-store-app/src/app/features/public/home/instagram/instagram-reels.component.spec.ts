import { PLATFORM_ID } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { vi } from 'vitest';

import { InstagramService, emptyInstagramFeed } from '../../../../core/services/instagram.service';
import { InstagramReel } from '../../../../shared/models/instagram.model';
import { InstagramReelsComponent } from './instagram-reels.component';
import { captionPreview } from './instagram-media';

const reel = (id: string, overrides: Partial<InstagramReel> = {}): InstagramReel => ({
  id,
  mediaUrl: `https://cdn/${id}.mp4`,
  thumbnailUrl: `https://cdn/${id}.jpg`,
  permalink: `https://www.instagram.com/reel/${id}/`,
  caption: `Reel ${id}\nSegunda línea`,
  timestamp: '2026-11-29T10:00:00+00:00',
  ...overrides
});

function render(reels: InstagramReel[], platform = 'browser') {
  const getFeed = vi.fn(() => of({ ...emptyInstagramFeed(), reels }));

  TestBed.configureTestingModule({
    imports: [InstagramReelsComponent],
    providers: [
      { provide: InstagramService, useValue: { getFeed } },
      { provide: PLATFORM_ID, useValue: platform }
    ]
  });

  const fixture = TestBed.createComponent(InstagramReelsComponent);
  fixture.detectChanges();

  return { fixture, root: fixture.nativeElement as HTMLElement, getFeed };
}

const modal = () => document.querySelector<HTMLElement>('.ig-reel-modal');

afterEach(() => {
  document.body.style.overflow = '';
});

describe('InstagramReelsComponent', () => {
  it('does not render anything when there are no reels', () => {
    const { root } = render([]);

    expect(root.querySelector('.ig-reels')).toBeNull();
    expect(root.textContent?.trim()).toBe('');
    expect(root.classList).toContain('is-empty');
  });

  it('does not ask for the feed on the server', () => {
    const { root, getFeed } = render([reel('r1')], 'server');

    expect(getFeed).not.toHaveBeenCalled();
    expect(root.querySelector('.ig-reels')).toBeNull();
  });

  it('shows a 9:16 card per reel with a lazy thumbnail, play icon and the first caption line', () => {
    const { root } = render([reel('r1'), reel('r2')]);
    const cards = root.querySelectorAll('.ig-reel__card');

    expect(cards).toHaveLength(2);
    const img = cards[0].querySelector('img')!;
    expect(img.getAttribute('src')).toBe('https://cdn/r1.jpg');
    expect(img.getAttribute('loading')).toBe('lazy');
    expect(cards[0].querySelector('.ig-reel__play')).not.toBeNull();
    expect(cards[0].querySelector('.ig-reel__caption')?.textContent).toBe('Reel r1');
  });

  it('uses the first video frame (metadata only) when a reel has no thumbnail', () => {
    const { root } = render([reel('r1', { thumbnailUrl: null })]);
    const video = root.querySelector('.ig-reel__media video')!;

    expect(video.getAttribute('src')).toBe('https://cdn/r1.mp4#t=0.1');
    expect(video.getAttribute('preload')).toBe('metadata');
  });

  it('plays the reel in a modal, muted, inline and with controls', () => {
    const { fixture, root } = render([reel('r1')]);

    root.querySelector<HTMLButtonElement>('button.ig-reel__card')!.click();
    fixture.detectChanges();

    const dialog = modal()!;
    expect(dialog.getAttribute('role')).toBe('dialog');
    const video = dialog.querySelector('video')!;
    expect(video.getAttribute('src')).toBe('https://cdn/r1.mp4');
    expect(video.muted).toBe(true);
    expect(video.hasAttribute('controls')).toBe(true);
    expect(video.hasAttribute('playsinline')).toBe(true);
    expect(dialog.querySelector('.ig-reel-modal__link')?.getAttribute('href')).toBe('https://www.instagram.com/reel/r1/');
  });

  it('closes the modal with Escape and with the close button', () => {
    const { fixture, root } = render([reel('r1')]);
    const card = root.querySelector<HTMLButtonElement>('button.ig-reel__card')!;

    card.click();
    fixture.detectChanges();
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    fixture.detectChanges();
    expect(modal()).toBeNull();

    card.click();
    fixture.detectChanges();
    modal()!.querySelector<HTMLButtonElement>('[aria-label="Cerrar reel"]')!.click();
    fixture.detectChanges();
    expect(modal()).toBeNull();
    expect(document.body.style.overflow).toBe('');
  });

  it('falls back to a link to the permalink in a new tab when the reel has no video', () => {
    const { fixture, root } = render([reel('r1', { mediaUrl: null })]);
    const link = root.querySelector<HTMLAnchorElement>('a.ig-reel__card')!;

    expect(root.querySelector('button.ig-reel__card')).toBeNull();
    expect(link.getAttribute('href')).toBe('https://www.instagram.com/reel/r1/');
    expect(link.target).toBe('_blank');
    expect(link.rel).toContain('noopener');

    link.dispatchEvent(new MouseEvent('click', { cancelable: true }));
    fixture.detectChanges();
    expect(modal()).toBeNull();
  });

  it('invites to follow the account', () => {
    const { root } = render([reel('r1')]);
    const follow = root.querySelector<HTMLAnchorElement>('.ig-reels__btn')!;

    expect(follow.textContent).toContain('Seguir a @magicbeautycosmeticscali');
    expect(follow.getAttribute('href')).toBe('https://www.instagram.com/magicbeautycosmeticscali/');
  });
});

describe('captionPreview', () => {
  it('keeps the first non-empty line and truncates long text', () => {
    expect(captionPreview('\n  Hola mundo  \nOtra')).toBe('Hola mundo');
    expect(captionPreview('a'.repeat(100), 20)).toBe('a'.repeat(19) + '…');
    expect(captionPreview(null)).toBe('');
  });
});
