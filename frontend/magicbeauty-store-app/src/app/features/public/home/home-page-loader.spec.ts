import { PLATFORM_ID } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';

import { HOME_LOADER_MAX_MS, HomePageLoader } from './home-page-loader';

function create(platform = 'browser'): HomePageLoader {
  TestBed.configureTestingModule({ providers: [{ provide: PLATFORM_ID, useValue: platform }] });
  return TestBed.inject(HomePageLoader);
}

function deferred() {
  let resolve!: () => void;
  let reject!: (error: unknown) => void;
  const promise = new Promise<void>((res, rej) => ((resolve = res), (reject = rej)));
  return { promise, resolve, reject };
}

const flush = () => vi.advanceTimersByTimeAsync(0);

beforeEach(() => vi.useFakeTimers());
afterEach(() => vi.useRealTimers());

describe('HomePageLoader', () => {
  it('stays visible until everything it waits for has finished', async () => {
    const loader = create();
    const banners = deferred();
    const stories = deferred();

    loader.track(banners.promise);
    loader.track(stories.promise);
    loader.start();

    banners.resolve();
    await flush();
    expect(loader.visible()).toBe(true);

    stories.resolve();
    await flush();
    expect(loader.visible()).toBe(false);
  });

  it('a failed section does not keep the loader on screen', async () => {
    const loader = create();
    const categories = deferred();

    loader.track(categories.promise);
    loader.start();
    categories.reject(new Error('503'));
    await flush();

    expect(loader.visible()).toBe(false);
  });

  it(`hides after ${HOME_LOADER_MAX_MS} ms even if the API is still waking up`, async () => {
    const loader = create();

    loader.track(new Promise(() => undefined));
    loader.start();

    await vi.advanceTimersByTimeAsync(HOME_LOADER_MAX_MS - 100);
    expect(loader.visible()).toBe(true);

    await vi.advanceTimersByTimeAsync(200);
    expect(loader.visible()).toBe(false);
  });

  it('only shows on the first visit to the home page', async () => {
    const loader = create();

    loader.start();
    await flush();
    expect(loader.visible()).toBe(false);

    // Volver al inicio desde otra página: nada lo vuelve a mostrar.
    loader.track(new Promise(() => undefined));
    loader.start();
    expect(loader.visible()).toBe(false);
  });

  it('is part of the server HTML and is never resolved there', async () => {
    const loader = create('server');

    loader.track(Promise.resolve());
    loader.start();
    await vi.advanceTimersByTimeAsync(HOME_LOADER_MAX_MS * 2);

    expect(loader.visible()).toBe(true);
  });
});
