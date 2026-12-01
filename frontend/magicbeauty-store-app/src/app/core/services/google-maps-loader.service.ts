import { DOCUMENT } from '@angular/common';
import { Injectable, inject } from '@angular/core';

/** Si el script de Google no responde en este tiempo, se usa el mapa embebido. */
const GOOGLE_MAPS_TIMEOUT_MS = 10_000;

/** Lo mínimo de la Maps JavaScript API que usa la tienda (sin @types/google.maps). */
export interface GoogleMapsApi {
  importLibrary(name: 'maps'): Promise<{ Map: new (element: HTMLElement, options: Record<string, unknown>) => unknown }>;
  importLibrary(name: 'marker'): Promise<{
    AdvancedMarkerElement: new (options: Record<string, unknown>) => { addListener(event: string, handler: () => void): unknown };
  }>;
}

type GoogleMapsWindow = Window & {
  google?: { maps?: GoogleMapsApi };
  gm_authFailure?: () => void;
  __mbGoogleMapsReady?: () => void;
};

/**
 * Carga una sola vez la Maps JavaScript API. Rechaza si el script falla, tarda o
 * Google rechaza la clave (gm_authFailure), para que el mapa vuelva al embebido.
 */
@Injectable({ providedIn: 'root' })
export class GoogleMapsLoader {
  private readonly document = inject(DOCUMENT);
  private loading?: Promise<GoogleMapsApi>;
  private authFailed = false;
  private readonly authListeners = new Set<() => void>();

  load(apiKey: string): Promise<GoogleMapsApi> {
    this.loading ??= this.inject(apiKey).catch(error => {
      this.loading = undefined;
      throw error;
    });

    return this.loading;
  }

  /**
   * Google avisa una clave inválida o no autorizada después de cargar, con la
   * función global gm_authFailure. Devuelve cómo dejar de escuchar.
   */
  onAuthFailure(listener: () => void): () => void {
    if (this.authFailed) {
      listener();
    }

    this.authListeners.add(listener);
    return () => this.authListeners.delete(listener);
  }

  private inject(apiKey: string): Promise<GoogleMapsApi> {
    const win = this.document.defaultView as GoogleMapsWindow | null;

    if (!win) {
      return Promise.reject(new Error('Sin ventana: Google Maps solo carga en el navegador.'));
    }

    if (win.google?.maps?.importLibrary) {
      return Promise.resolve(win.google.maps);
    }

    win.gm_authFailure = () => {
      this.authFailed = true;
      this.authListeners.forEach(listener => listener());
    };

    return new Promise<GoogleMapsApi>((resolve, reject) => {
      const timer = win.setTimeout(() => reject(new Error('Google Maps no respondió.')), GOOGLE_MAPS_TIMEOUT_MS);

      win.__mbGoogleMapsReady = () => {
        win.clearTimeout(timer);
        const maps = win.google?.maps;
        if (maps) {
          resolve(maps);
        } else {
          reject(new Error('Google Maps cargó sin su API.'));
        }
      };

      const params = new URLSearchParams({
        key: apiKey,
        v: 'weekly',
        loading: 'async',
        language: 'es',
        region: 'CO',
        callback: '__mbGoogleMapsReady'
      });

      const script = this.document.createElement('script');
      script.src = `https://maps.googleapis.com/maps/api/js?${params}`;
      script.async = true;
      script.onerror = () => {
        win.clearTimeout(timer);
        reject(new Error('No se pudo descargar Google Maps.'));
      };
      this.document.head.appendChild(script);
    });
  }
}
