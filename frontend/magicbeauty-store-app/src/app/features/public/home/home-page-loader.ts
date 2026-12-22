import { DOCUMENT, isPlatformBrowser } from '@angular/common';
import { Injectable, PLATFORM_ID, inject, signal } from '@angular/core';

/** Tope del loader: pase lo que pase con el API, la página se muestra a los 4 s. */
export const HOME_LOADER_MAX_MS = 4_000;

/**
 * Loader de página completa del inicio. Solo en la primera visita al inicio (al
 * volver desde otra página ya no aparece). Lo visible al abrir se registra con
 * `track`: los banners (datos e imagen), las categorías y las historias. El
 * loader se quita cuando todo terminó (bien o mal) o al cumplirse el tope.
 *
 * El HTML del servidor ya lo trae (sin destello de contenido antes del loader);
 * si el JavaScript no llegara a correr, el CSS lo oculta solo (home.component.scss).
 */
@Injectable({ providedIn: 'root' })
export class HomePageLoader {
  private readonly isBrowser = isPlatformBrowser(inject(PLATFORM_ID));
  private readonly document = inject(DOCUMENT);
  private readonly tasks: Promise<unknown>[] = [];
  private started = false;

  readonly visible = signal(true);

  /** Registra algo que el loader espera. Mientras no termine (o se cumpla el tope), sigue visible. */
  track(task: Promise<unknown>): void {
    if (this.isBrowser && this.visible()) {
      this.tasks.push(task.catch(() => undefined));
    }
  }

  /**
   * Empieza la espera. El inicio lo llama tras su primer render, cuando todas
   * las secciones ya registraron lo suyo.
   */
  start(): void {
    if (!this.isBrowser || this.started || !this.visible()) {
      return;
    }

    this.started = true;
    const cap = new Promise(resolve => setTimeout(resolve, HOME_LOADER_MAX_MS));

    Promise.race([Promise.all(this.tasks), cap]).then(() => this.finish());
  }

  finish(): void {
    this.visible.set(false);
    this.tasks.length = 0;
  }

  /**
   * Espera a que la imagen del banner que se ve termine de cargar (o falle). La
   * busca en la página porque el carrusel la dibuja fuera del inicio (portal).
   */
  bannerImageLoaded(): Promise<void> {
    return new Promise(resolve => {
      const image = this.document.querySelector<HTMLImageElement>('.home-slide__frame img');

      if (!image || image.complete) {
        resolve();
        return;
      }

      image.addEventListener('load', () => resolve(), { once: true });
      image.addEventListener('error', () => resolve(), { once: true });
    });
  }
}
