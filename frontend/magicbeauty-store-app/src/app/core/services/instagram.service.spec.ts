import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';

import { InstagramFeed } from '../../shared/models/instagram.model';
import { InstagramService } from './instagram.service';

const FEED_URL = (url: string) => url.endsWith('/social/instagram');

const feed: InstagramFeed = {
  username: 'magicbeautycosmeticscali',
  profileUrl: 'https://www.instagram.com/magicbeautycosmeticscali/',
  stories: [
    { id: 's1', mediaType: 'IMAGE', mediaUrl: 'https://cdn/s1.jpg', thumbnailUrl: null, permalink: 'https://ig/s1', timestamp: '2026-11-30T21:00:00+00:00' }
  ],
  reels: [
    { id: 'r1', mediaUrl: 'https://cdn/r1.mp4', thumbnailUrl: 'https://cdn/r1.jpg', permalink: 'https://ig/r1', caption: 'Hola', timestamp: null }
  ]
};

describe('InstagramService', () => {
  let service: InstagramService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    service = TestBed.inject(InstagramService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  it('serves stories and reels from a single request', () => {
    const stories = vi.fn();
    const reels = vi.fn();

    service.getFeed().subscribe(value => stories(value.stories));
    service.getFeed().subscribe(value => reels(value.reels));
    http.expectOne(r => FEED_URL(r.url)).flush(feed);

    expect(stories).toHaveBeenCalledWith(feed.stories);
    expect(reels).toHaveBeenCalledWith(feed.reels);
  });

  it.each([
    ['a server error', (r: ReturnType<HttpTestingController['expectOne']>) => r.flush('boom', { status: 500, statusText: 'Error' })],
    ['a network failure', (r: ReturnType<HttpTestingController['expectOne']>) => r.error(new ProgressEvent('error'))]
  ])('returns an empty feed on %s and retries on the next call', (_case, fail) => {
    const received = vi.fn();

    service.getFeed().subscribe(received);
    fail(http.expectOne(r => FEED_URL(r.url)));

    expect(received).toHaveBeenCalledWith({
      username: 'magicbeautycosmeticscali',
      profileUrl: 'https://www.instagram.com/magicbeautycosmeticscali/',
      stories: [],
      reels: []
    });

    service.getFeed().subscribe();
    http.expectOne(r => FEED_URL(r.url)).flush(feed);
  });

  it('fills missing lists with empty arrays', () => {
    const received = vi.fn();

    service.getFeed().subscribe(received);
    http.expectOne(r => FEED_URL(r.url)).flush({ username: 'magicbeautycosmeticscali' });

    expect(received.mock.calls[0][0].stories).toEqual([]);
    expect(received.mock.calls[0][0].reels).toEqual([]);
  });

  it('asks again after five minutes (Meta links expire)', () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-11-30T22:00:00Z'));

    service.getFeed().subscribe();
    http.expectOne(r => FEED_URL(r.url)).flush(feed);

    vi.setSystemTime(new Date('2026-11-30T22:04:00Z'));
    service.getFeed().subscribe();
    http.expectNone(r => FEED_URL(r.url));

    vi.setSystemTime(new Date('2026-11-30T22:06:00Z'));
    service.getFeed().subscribe();
    http.expectOne(r => FEED_URL(r.url)).flush(feed);
  });
});
