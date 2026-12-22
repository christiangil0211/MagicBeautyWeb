import { TestBed } from '@angular/core/testing';
import { vi } from 'vitest';

import { environment } from '../../../../environments/environment';
import { GoogleMapsApi, GoogleMapsLoader } from '../../../core/services/google-maps-loader.service';
import { STORE_MAP_PIN, StoreMapComponent } from './store-map.component';

const DIRECTIONS = 'https://www.google.com/maps/dir/?api=1&destination=3.4137043,-76.533103';

/** Google Maps simulado: guarda lo que la tienda le pide dibujar. */
function fakeGoogle() {
  const maps: { element: HTMLElement; options: Record<string, unknown> }[] = [];
  const markers: { options: Record<string, unknown>; listeners: Record<string, () => void> }[] = [];

  class FakeMap {
    constructor(element: HTMLElement, options: Record<string, unknown>) {
      maps.push({ element, options });
    }
  }

  class FakeMarker {
    readonly listeners: Record<string, () => void> = {};
    constructor(readonly options: Record<string, unknown>) {
      markers.push(this);
    }
    addListener(event: string, handler: () => void) {
      this.listeners[event] = handler;
    }
  }

  const api = {
    importLibrary: (name: string) => Promise.resolve(name === 'maps' ? { Map: FakeMap } : { AdvancedMarkerElement: FakeMarker })
  } as unknown as GoogleMapsApi;

  return { api, maps, markers };
}

async function render(loader: Partial<GoogleMapsLoader>) {
  TestBed.configureTestingModule({
    imports: [StoreMapComponent],
    providers: [{ provide: GoogleMapsLoader, useValue: { onAuthFailure: () => () => undefined, ...loader } }]
  });

  const fixture = TestBed.createComponent(StoreMapComponent);
  fixture.componentRef.setInput('address', 'Calle 13 # 44A - 26, Cali, Valle del Cauca');
  fixture.componentRef.setInput('directionsUrl', DIRECTIONS);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();

  return { fixture, root: fixture.nativeElement as HTMLElement };
}

describe('StoreMapComponent', () => {
  const original = { ...environment.googleMaps };

  afterEach(() => Object.assign(environment.googleMaps, original));

  describe('without a Google Maps key', () => {
    beforeEach(() => Object.assign(environment.googleMaps, { apiKey: '', mapId: '' }));

    it('shows the embedded Google map, without loading the Maps API', async () => {
      const load = vi.fn();
      const { root } = await render({ load });
      const iframe = root.querySelector('iframe')!;

      expect(load).not.toHaveBeenCalled();
      expect(iframe.getAttribute('src')).toContain('output=embed');
      expect(iframe.getAttribute('loading')).toBe('lazy');
      expect(iframe.getAttribute('title')).toContain('Mapa de Magic Beauty Cosmetics');
    });
  });

  describe('with a Google Maps key and map id', () => {
    beforeEach(() => Object.assign(environment.googleMaps, { apiKey: 'clave-de-prueba', mapId: 'mapa-de-prueba' }));

    it('draws the map centered on the store with the Magic Beauty pin', async () => {
      const google = fakeGoogle();
      const load = vi.fn().mockResolvedValue(google.api);
      const { root } = await render({ load });
      await vi.waitFor(() => expect(google.markers).toHaveLength(1));

      expect(load).toHaveBeenCalledWith('clave-de-prueba');
      expect(root.querySelector('iframe')).toBeNull();

      const [map] = google.maps;
      expect(map.options['center']).toEqual({ lat: 3.4137043, lng: -76.533103 });
      expect(map.options['mapId']).toBe('mapa-de-prueba');
      expect(map.options['gestureHandling']).toBe('cooperative');
      expect(map.element.getAttribute('role')).toBe('region');

      const [marker] = google.markers;
      const pin = marker.options['content'] as HTMLImageElement;
      expect(pin.getAttribute('src')).toBe(STORE_MAP_PIN.src);
      expect(pin.alt).toBe('Magic Beauty Cosmetics');
      expect(marker.options['title']).toBe('Magic Beauty Cosmetics: cómo llegar');
    });

    it('opens the directions when the pin is tapped', async () => {
      const google = fakeGoogle();
      const open = vi.spyOn(window, 'open').mockReturnValue(null);
      await render({ load: vi.fn().mockResolvedValue(google.api) });
      await vi.waitFor(() => expect(google.markers).toHaveLength(1));

      google.markers[0].listeners['click']();

      expect(open).toHaveBeenCalledWith(DIRECTIONS, '_blank', 'noopener');
      open.mockRestore();
    });

    it('falls back to the embedded map when Google Maps cannot load', async () => {
      const { fixture, root } = await render({ load: vi.fn().mockRejectedValue(new Error('offline')) });
      await vi.waitFor(() => {
        fixture.detectChanges();
        expect(root.querySelector('iframe')).not.toBeNull();
      });

      expect(root.querySelector('iframe')?.getAttribute('src')).toContain('output=embed');
    });

    it('falls back to the embedded map when Google rejects the key', async () => {
      let rejectKey!: () => void;
      const google = fakeGoogle();
      const { fixture, root } = await render({
        load: vi.fn().mockResolvedValue(google.api),
        onAuthFailure: listener => ((rejectKey = listener), () => undefined)
      });

      rejectKey();
      fixture.detectChanges();

      expect(root.querySelector('iframe')?.getAttribute('src')).toContain('output=embed');
    });
  });
});
