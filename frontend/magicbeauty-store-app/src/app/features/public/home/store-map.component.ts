import { Component, DestroyRef, ElementRef, afterNextRender, inject, input, signal, viewChild } from '@angular/core';
import { DomSanitizer } from '@angular/platform-browser';

import { environment } from '../../../../environments/environment';
import { STORE_CONTACT, STORE_GEO } from '../../../core/constants/store-contact';
import { GoogleMapsLoader } from '../../../core/services/google-maps-loader.service';

/** Pin de la tienda (public/images): 192×128, se muestra a la mitad para verse nítido. */
export const STORE_MAP_PIN = { src: '/images/maps-pin.png', width: 96, height: 64 } as const;

const STORE_MAP_ZOOM = 17;

/** embed: mapa embebido de Google (sin clave) · loading/ready: mapa con el pin propio. */
type StoreMapMode = 'embed' | 'loading' | 'ready';

/**
 * Mapa de la tienda física. Con clave y mapId de Google Maps (environment) dibuja
 * el mapa con el logo de Magic Beauty como pin; tocarlo abre "Cómo llegar". Sin
 * clave, o si Google falla o rechaza la clave, muestra el mapa embebido de siempre.
 * El inicio lo carga con @defer (on viewport): nada se descarga hasta acercarse.
 */
@Component({
  selector: 'app-store-map',
  template: `
    @if (mode() === 'embed') {
      <iframe
        [src]="embedUrl"
        [title]="'Mapa de ' + businessName + ' en ' + address()"
        width="640"
        height="420"
        loading="lazy"
        referrerpolicy="no-referrer-when-downgrade"></iframe>
    } @else {
      <div #canvas class="store-map__canvas" role="region" [attr.aria-label]="'Mapa de ' + businessName + ' en ' + address()"></div>
    }
  `,
  styles: `
    :host {
      display: block;
      width: 100%;
      height: 100%;
    }

    iframe,
    .store-map__canvas {
      display: block;
      width: 100%;
      height: 100%;
      min-height: inherit;
      border: 0;
    }
  `
})
export class StoreMapComponent {
  private readonly loader = inject(GoogleMapsLoader);
  private readonly canvas = viewChild<ElementRef<HTMLElement>>('canvas');

  readonly address = input.required<string>();
  /** Ruta de Google Maps hasta la tienda: la abre el pin. */
  readonly directionsUrl = input.required<string>();

  readonly businessName = STORE_CONTACT.businessName;
  readonly mode = signal<StoreMapMode>(
    environment.googleMaps.apiKey && environment.googleMaps.mapId && STORE_GEO ? 'loading' : 'embed'
  );

  /** Mapa embebido sin API key (no tiene costo): el de siempre y el respaldo. */
  readonly embedUrl = inject(DomSanitizer).bypassSecurityTrustResourceUrl(
    STORE_GEO
      ? `https://maps.google.com/maps?q=${STORE_GEO.latitude},${STORE_GEO.longitude}&z=${STORE_MAP_ZOOM}&hl=es&output=embed`
      : `https://maps.google.com/maps?q=${encodeURIComponent(STORE_CONTACT.address)}&z=${STORE_MAP_ZOOM}&hl=es&output=embed`
  );

  constructor() {
    if (this.mode() === 'embed') {
      return;
    }

    const destroyRef = inject(DestroyRef);
    const stopListening = this.loader.onAuthFailure(() => this.mode.set('embed'));
    destroyRef.onDestroy(stopListening);

    afterNextRender(() => {
      this.drawMap().catch(() => this.mode.set('embed'));
    });
  }

  private async drawMap(): Promise<void> {
    const { apiKey, mapId } = environment.googleMaps;
    const element = this.canvas()?.nativeElement;

    if (!element || !STORE_GEO) {
      this.mode.set('embed');
      return;
    }

    const google = await this.loader.load(apiKey);
    const [{ Map }, { AdvancedMarkerElement }] = await Promise.all([google.importLibrary('maps'), google.importLibrary('marker')]);
    const position = { lat: STORE_GEO.latitude, lng: STORE_GEO.longitude };

    const map = new Map(element, {
      center: position,
      zoom: STORE_MAP_ZOOM,
      mapId,
      // En el celular un dedo desplaza la página; dos dedos mueven el mapa.
      gestureHandling: 'cooperative',
      mapTypeControl: false,
      streetViewControl: false,
      fullscreenControl: false
    });

    const pin = element.ownerDocument.createElement('img');
    pin.src = STORE_MAP_PIN.src;
    pin.width = STORE_MAP_PIN.width;
    pin.height = STORE_MAP_PIN.height;
    pin.alt = this.businessName;

    const marker = new AdvancedMarkerElement({
      map,
      position,
      content: pin,
      title: `${this.businessName}: cómo llegar`,
      gmpClickable: true
    });

    marker.addListener('click', () => element.ownerDocument.defaultView?.open(this.directionsUrl(), '_blank', 'noopener'));
    this.mode.set('ready');
  }
}
