import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, map, of, shareReplay, timeout } from 'rxjs';

import { environment } from '../../../environments/environment';
import { INSTAGRAM_PROFILE_URL, INSTAGRAM_USERNAME } from '../constants/instagram';
import { InstagramFeed } from '../../shared/models/instagram.model';

/** Pasado este tiempo sin respuesta, historias y reels se ocultan (el API puede estar despertando). */
const INSTAGRAM_TIMEOUT_MS = 10_000;

/** Lo mismo que el Cache-Control del API (max-age=300). */
const INSTAGRAM_FEED_TTL_MS = 5 * 60_000;

export function emptyInstagramFeed(): InstagramFeed {
  return { username: INSTAGRAM_USERNAME, profileUrl: INSTAGRAM_PROFILE_URL, stories: [], reels: [] };
}

/**
 * Historias y reels de Instagram (GET api/social/instagram). Historias y reels
 * comparten una sola petición. Nunca falla: ante cualquier error entrega el feed
 * vacío y la siguiente visita al inicio lo vuelve a intentar.
 */
@Injectable({
  providedIn: 'root'
})
export class InstagramService {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/social/instagram`;
  private feed$?: Observable<InstagramFeed>;
  private requestedAt = 0;

  getFeed(): Observable<InstagramFeed> {
    // Las URL de Meta caducan y las historias vencen: en una visita larga se vuelve a pedir.
    if (Date.now() - this.requestedAt > INSTAGRAM_FEED_TTL_MS) {
      this.feed$ = undefined;
    }

    if (!this.feed$) {
      this.requestedAt = Date.now();
    }

    this.feed$ ??= this.http.get<Partial<InstagramFeed> | null>(this.url).pipe(
      timeout({ first: INSTAGRAM_TIMEOUT_MS }),
      map(feed => ({
        username: feed?.username || INSTAGRAM_USERNAME,
        profileUrl: feed?.profileUrl || INSTAGRAM_PROFILE_URL,
        stories: Array.isArray(feed?.stories) ? feed.stories : [],
        reels: Array.isArray(feed?.reels) ? feed.reels : []
      })),
      catchError(() => {
        this.feed$ = undefined;
        return of(emptyInstagramFeed());
      }),
      shareReplay({ bufferSize: 1, refCount: false })
    );

    return this.feed$;
  }
}
