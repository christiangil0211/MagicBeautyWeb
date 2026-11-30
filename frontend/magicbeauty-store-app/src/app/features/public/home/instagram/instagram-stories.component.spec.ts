import { PLATFORM_ID } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Observable, Subject, of } from 'rxjs';
import { vi } from 'vitest';

import { InstagramService, emptyInstagramFeed } from '../../../../core/services/instagram.service';
import { InstagramFeed, InstagramStory } from '../../../../shared/models/instagram.model';
import { InstagramStoriesComponent, STORY_IMAGE_MS } from './instagram-stories.component';

const story = (id: string, overrides: Partial<InstagramStory> = {}): InstagramStory => ({
  id,
  mediaType: 'IMAGE',
  mediaUrl: `https://cdn/${id}.jpg`,
  thumbnailUrl: null,
  permalink: `https://www.instagram.com/stories/magicbeautycosmeticscali/${id}`,
  timestamp: new Date(Date.now() - 2 * 3_600_000).toISOString(),
  ...overrides
});

const withStories = (stories: InstagramStory[]): InstagramFeed => ({ ...emptyInstagramFeed(), stories });

function render(feed: Observable<InstagramFeed> | InstagramFeed, platform = 'browser') {
  const getFeed = vi.fn(() => (feed instanceof Observable ? feed : of(feed)));

  TestBed.configureTestingModule({
    imports: [InstagramStoriesComponent],
    providers: [
      { provide: InstagramService, useValue: { getFeed } },
      { provide: PLATFORM_ID, useValue: platform }
    ]
  });

  const fixture = TestBed.createComponent(InstagramStoriesComponent);
  fixture.detectChanges();

  return { fixture, root: fixture.nativeElement as HTMLElement, getFeed };
}

function openStory(fixture: ReturnType<typeof render>['fixture'], index = 0) {
  const root = fixture.nativeElement as HTMLElement;
  root.querySelectorAll<HTMLButtonElement>('.ig-story__button')[index].click();
  fixture.detectChanges();
}

const viewer = () => document.querySelector<HTMLElement>('.ig-viewer');

afterEach(() => {
  vi.useRealTimers();
  document.body.style.overflow = '';
});

describe('InstagramStoriesComponent', () => {
  it('reserves the row with shimmering skeleton circles while loading', () => {
    const { root } = render(new Subject<InstagramFeed>());

    expect(root.querySelectorAll('.ig-story--skeleton')).toHaveLength(6);
    expect(root.querySelector('.ig-stories')?.getAttribute('aria-busy')).toBe('true');
  });

  it('renders only the skeleton on the server, without asking for the feed', () => {
    const { root, getFeed } = render(withStories([story('s1')]), 'server');

    expect(getFeed).not.toHaveBeenCalled();
    expect(root.querySelectorAll('.ig-story--skeleton')).toHaveLength(6);
  });

  it('collapses completely when there are no stories (no title, no space)', () => {
    const feed$ = new Subject<InstagramFeed>();
    const { fixture, root } = render(feed$);

    feed$.next(emptyInstagramFeed());
    fixture.detectChanges();

    expect(root.querySelector('.ig-stories')).toBeNull();
    expect(root.textContent?.trim()).toBe('');
    expect(root.classList).toContain('is-empty');
  });

  it('shows a circle per story with the title and the follow panel', () => {
    const { root } = render(withStories([story('s1'), story('s2')]));

    expect(root.querySelector('h2')?.textContent).toBe('Historias de Instagram');
    expect(root.querySelector('.ig-stories__caption')?.textContent).toBe('Novedades de hoy');
    expect(root.querySelectorAll('button.ig-story__button')).toHaveLength(2);
    expect(root.querySelector('button.ig-story__button')?.getAttribute('aria-label')).toMatch(/^Ver historia 1 de 2/);

    const follow = root.querySelector('.ig-stories__follow')!;
    expect(follow.querySelector('.ig-stories__follow-title')?.textContent).toBe('No te pierdas ninguna novedad');
    expect(follow.querySelector('.ig-stories__follow-user')?.textContent).toBe('@magicbeautycosmeticscali');
    const button = follow.querySelector<HTMLAnchorElement>('.ig-stories__follow-btn')!;
    expect(button.textContent).toBe('Síguenos en Instagram');
    expect(button.getAttribute('href')).toBe('https://www.instagram.com/magicbeautycosmeticscali/');
    expect(button.target).toBe('_blank');
  });

  it('keeps the follow panel next to the skeleton while loading (same height as when ready)', () => {
    const { root } = render(new Subject<InstagramFeed>());

    expect(root.querySelector('.ig-stories__follow')).not.toBeNull();
  });

  it('shows the arrows only when there are stories out of view, and scrolls with them', () => {
    const many = Array.from({ length: 15 }, (_, index) => story('s' + index));
    const { fixture, root } = render(withStories(many));
    const rail = root.querySelector<HTMLElement>('.ig-stories__list')!;

    expect(root.querySelector('.ig-stories__arrow')).toBeNull();

    // jsdom no mide: se simula una fila de 400 px con 1.500 px de historias.
    Object.defineProperty(rail, 'clientWidth', { configurable: true, value: 400 });
    Object.defineProperty(rail, 'scrollWidth', { configurable: true, value: 1500 });
    rail.scrollBy = vi.fn();
    rail.dispatchEvent(new Event('scroll'));
    fixture.detectChanges();

    expect(root.querySelector('[aria-label="Ver historias anteriores"]')).toBeNull();
    root.querySelector<HTMLButtonElement>('[aria-label="Ver más historias"]')!.click();
    expect(rail.scrollBy).toHaveBeenCalledWith({ left: 320, behavior: 'smooth' });

    rail.scrollLeft = 1100;
    rail.dispatchEvent(new Event('scroll'));
    fixture.detectChanges();

    expect(root.querySelector('[aria-label="Ver historias anteriores"]')).not.toBeNull();
    expect(root.querySelector('[aria-label="Ver más historias"]')).toBeNull();
  });

  it('picks the thumbnail, the first video frame or the image', () => {
    const { root } = render(
      withStories([
        story('thumb', { mediaType: 'VIDEO', mediaUrl: 'https://cdn/v.mp4', thumbnailUrl: 'https://cdn/t.jpg' }),
        story('video', { mediaType: 'VIDEO', mediaUrl: 'https://cdn/v2.mp4', thumbnailUrl: null }),
        story('image')
      ])
    );
    const thumbs = root.querySelectorAll('.ig-story__thumb');

    expect(thumbs[0].querySelector('img')?.getAttribute('src')).toBe('https://cdn/t.jpg');
    expect(thumbs[0].querySelector('img')?.getAttribute('loading')).toBe('lazy');

    const video = thumbs[1].querySelector('video')!;
    expect(video.getAttribute('src')).toBe('https://cdn/v2.mp4#t=0.1');
    expect(video.getAttribute('preload')).toBe('metadata');
    expect(video.muted).toBe(true);

    expect(thumbs[2].querySelector('img')?.getAttribute('src')).toBe('https://cdn/image.jpg');
  });

  it('opens the viewer as a modal dialog and locks the page scroll', () => {
    const { fixture } = render(withStories([story('s1'), story('s2')]));

    openStory(fixture, 1);

    const dialog = viewer()!;
    expect(dialog.getAttribute('role')).toBe('dialog');
    expect(dialog.getAttribute('aria-modal')).toBe('true');
    expect(dialog.querySelector('.ig-viewer__media img')?.getAttribute('src')).toBe('https://cdn/s2.jpg');
    expect(dialog.querySelectorAll('.ig-viewer__bar')).toHaveLength(2);
    expect(document.body.style.overflow).toBe('hidden');
  });

  it('closes with the X button and returns the focus to the story circle', () => {
    const { fixture, root } = render(withStories([story('s1')]));
    const circle = root.querySelector<HTMLButtonElement>('.ig-story__button')!;

    circle.focus();
    openStory(fixture);
    viewer()!.querySelector<HTMLButtonElement>('[aria-label="Cerrar historias"]')!.click();
    fixture.detectChanges();

    expect(viewer()).toBeNull();
    expect(document.activeElement).toBe(circle);
    expect(document.body.style.overflow).toBe('');
  });

  it('closes with Escape', () => {
    const { fixture } = render(withStories([story('s1')]));

    openStory(fixture);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    fixture.detectChanges();

    expect(viewer()).toBeNull();
  });

  it('closes with a downward swipe', () => {
    const { fixture } = render(withStories([story('s1')]));

    openStory(fixture);
    const dialog = viewer()!;
    dialog.dispatchEvent(new PointerEvent('pointerdown', { clientY: 100 }));
    dialog.dispatchEvent(new PointerEvent('pointerup', { clientY: 260 }));
    fixture.detectChanges();

    expect(viewer()).toBeNull();
  });

  it('moves with the tap zones and the arrow keys', () => {
    const { fixture } = render(withStories([story('s1'), story('s2'), story('s3')]));
    const current = () => viewer()!.querySelector('.ig-viewer__media img')?.getAttribute('src');

    openStory(fixture);
    viewer()!.querySelector<HTMLButtonElement>('[aria-label="Historia siguiente"]')!.click();
    fixture.detectChanges();
    expect(current()).toBe('https://cdn/s2.jpg');

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight' }));
    fixture.detectChanges();
    expect(current()).toBe('https://cdn/s3.jpg');

    viewer()!.querySelector<HTMLButtonElement>('[aria-label="Historia anterior"]')!.click();
    fixture.detectChanges();
    expect(current()).toBe('https://cdn/s2.jpg');
  });

  it('advances an image story after 5 seconds and closes after the last one', () => {
    vi.useFakeTimers();
    const { fixture } = render(withStories([story('s1'), story('s2')]));

    openStory(fixture);
    vi.advanceTimersByTime(STORY_IMAGE_MS + 100);
    fixture.detectChanges();
    expect(viewer()!.querySelector('.ig-viewer__media img')?.getAttribute('src')).toBe('https://cdn/s2.jpg');

    vi.advanceTimersByTime(STORY_IMAGE_MS + 100);
    fixture.detectChanges();
    expect(viewer()).toBeNull();
  });

  it('plays a video muted and inline, with a button to turn the sound on', () => {
    const { fixture } = render(withStories([story('v1', { mediaType: 'VIDEO', mediaUrl: 'https://cdn/v1.mp4' })]));

    openStory(fixture);
    const video = viewer()!.querySelector<HTMLVideoElement>('.ig-viewer__media video')!;
    expect(video.getAttribute('src')).toBe('https://cdn/v1.mp4');
    expect(video.muted).toBe(true);
    expect(video.hasAttribute('autoplay')).toBe(true);
    expect(video.hasAttribute('playsinline')).toBe(true);

    const sound = viewer()!.querySelector<HTMLButtonElement>('[aria-label="Activar sonido"]')!;
    sound.click();
    fixture.detectChanges();

    expect(video.muted).toBe(false);
    expect(viewer()!.querySelector('[aria-label="Silenciar"]')).not.toBeNull();
  });

  it('falls back to the thumbnail and "Ver en Instagram" when there is no media url', () => {
    const permalink = 'https://www.instagram.com/stories/magicbeautycosmeticscali/x1';
    const { fixture } = render(
      withStories([story('x1', { mediaType: 'VIDEO', mediaUrl: null, thumbnailUrl: 'https://cdn/x1.jpg', permalink })])
    );

    openStory(fixture);
    const dialog = viewer()!;

    expect(dialog.querySelector('.ig-viewer__media video')).toBeNull();
    expect(dialog.querySelector('.ig-viewer__unavailable img')?.getAttribute('src')).toBe('https://cdn/x1.jpg');
    const cta = dialog.querySelector<HTMLAnchorElement>('.ig-viewer__cta')!;
    expect(cta.getAttribute('href')).toBe(permalink);
    expect(cta.target).toBe('_blank');
    expect(cta.textContent).toContain('Ver en Instagram');
  });

  it('falls back to "Ver en Instagram" when the media fails to load', () => {
    const { fixture } = render(withStories([story('s1')]));

    openStory(fixture);
    viewer()!.querySelector('.ig-viewer__media img')!.dispatchEvent(new Event('error'));
    fixture.detectChanges();

    expect(viewer()!.querySelector('.ig-viewer__cta')?.getAttribute('href')).toBe(story('s1').permalink);
  });

  it('always links the current story to Instagram', () => {
    const { fixture } = render(withStories([story('s1')]));

    openStory(fixture);
    const link = viewer()!.querySelector<HTMLAnchorElement>('.ig-viewer__link')!;

    expect(link.getAttribute('href')).toBe(story('s1').permalink);
    expect(link.rel).toContain('noopener');
  });
});
