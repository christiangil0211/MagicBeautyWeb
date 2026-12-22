import { isPlatformBrowser } from '@angular/common';
import {
  Component,
  DestroyRef,
  ElementRef,
  PLATFORM_ID,
  afterNextRender,
  afterRenderEffect,
  inject,
  signal,
  viewChild
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { MessageService } from 'primeng/api';
import { ToastModule } from 'primeng/toast';
import { firstValueFrom, timeout } from 'rxjs';

import {
  STORE_ADDRESS,
  STORE_CONTACT,
  STORE_GEO,
  STORE_OPENING_HOURS,
  whatsappDisplayPhone,
  whatsappUrl
} from '../../../core/constants/store-contact';
import { AuthService } from '../../../core/services/auth.service';
import { CategoryService } from '../../../core/services/category.service';
import { CategoryTile } from '../../../shared/models/category.model';
import { LoaderComponent } from '../../../shared/components/loader/loader.component';
import { HomeBannerStore } from '../portal/home-banner-store';
import { WHOLESALE_PATH } from '../portal/portal-navigation';
import { HomePageLoader } from './home-page-loader';
import { StoreMapComponent } from './store-map.component';
import { HomeBrandLogosComponent } from './home-brand-logos.component';
import { HomeCarouselAutoplay } from './home-carousel-autoplay';
import { HomeFallbackComponent } from './home-fallback.component';
import { HomeFavoritesComponent } from './home-favorites.component';
import { HomeCategoryCarouselsComponent } from './home-category-carousels.component';
import { HOME_API_TIMEOUT_MS, HomeSectionState } from './home-sections';
import { InstagramPromoComponent } from './instagram/instagram-promo.component';
import { InstagramReelsComponent } from './instagram/instagram-reels.component';
import { InstagramStoriesComponent } from './instagram/instagram-stories.component';

/** Casillas de carga de la sección de categorías (reservan su alto). */
const CATEGORY_SKELETONS = Array.from({ length: 6 }, (_, index) => index);

/** Espera a que el carrusel pinte los banners recién llegados (dos cuadros de animación). */
function nextFrame(): Promise<void> {
  return new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve())));
}

/** 20:00 → "8:00 p. m.", como se lee en Colombia. */
function formatHour(time: string): string {
  const [hours, minutes] = time.split(':').map(Number);
  const suffix = hours < 12 ? 'a. m.' : 'p. m.';
  const hour12 = hours % 12 === 0 ? 12 : hours % 12;

  return `${hour12}:${String(minutes).padStart(2, '0')} ${suffix}`;
}

/**
 * Inicio de la tienda (`/`), para visitantes y para quien tiene sesión. El
 * carrusel de campañas y el h1 los pinta el portal (data.portalBanner); aquí van
 * las secciones comerciales. Lo que depende del API se pide solo en el navegador:
 * el HTML prerenderizado lleva lo fijo (tienda física, mayoristas, beneficios) y
 * reserva el alto de lo que llega después para no desplazar la página.
 */
@Component({
  selector: 'app-home',
  imports: [
    RouterLink,
    ToastModule,
    HomeFavoritesComponent,
    HomeFallbackComponent,
    HomeBrandLogosComponent,
    HomeCategoryCarouselsComponent,
    InstagramPromoComponent,
    InstagramStoriesComponent,
    InstagramReelsComponent,
    LoaderComponent,
    StoreMapComponent
  ],
  providers: [MessageService],
  templateUrl: './home.component.html',
  styleUrl: './home.component.scss'
})
export class HomeComponent {
  /** Las pistas de administración solo se muestran a quien puede administrar. */
  readonly canManageStore = inject(AuthService).canManageStore;

  /** Todas las destacadas, sin tope: las que no caben se recorren en el carrusel. */
  readonly tiles = signal<CategoryTile[]>([]);
  readonly categorySkeletons = CATEGORY_SKELETONS;

  private readonly tilesTrack = viewChild<ElementRef<HTMLElement>>('tilesTrack');
  /** Avanza solo una categoría cada pocos segundos (ver HomeCarouselAutoplay). */
  readonly categoryAutoplay = new HomeCarouselAutoplay(() => this.tilesTrack()?.nativeElement);
  /** Hay más categorías de las que caben: se muestran las flechas y la pausa. */
  readonly tilesOverflow = signal(false);

  /**
   * La sección nunca colapsa: si el API falla, tarda o no hay categorías
   * destacadas, conserva su alto y muestra el respaldo (sin salto de página).
   */
  readonly categoryState = signal<HomeSectionState>('loading');

  readonly wholesalePath = WHOLESALE_PATH;
  readonly address = `${STORE_ADDRESS.streetAddress}, ${STORE_ADDRESS.locality}, ${STORE_ADDRESS.region}`;
  readonly mapsUrl = STORE_CONTACT.mapsUrl;
  readonly whatsappHref = whatsappUrl();
  readonly whatsappPhone = whatsappDisplayPhone();
  readonly hours = STORE_OPENING_HOURS.map(slot => `${formatHour(slot.opens)} a ${formatHour(slot.closes)}`);

  /** "Cómo llegar": Google Maps abre la ruta hasta el pin de la tienda. */
  readonly directionsUrl = STORE_GEO
    ? `https://www.google.com/maps/dir/?api=1&destination=${STORE_GEO.latitude},${STORE_GEO.longitude}`
    : STORE_CONTACT.mapsUrl;

  /** Loader de página completa: solo en la primera visita al inicio (ver HomePageLoader). */
  private readonly pageLoader = inject(HomePageLoader);
  readonly showPageLoader = this.pageLoader.visible;

  constructor() {
    if (!isPlatformBrowser(inject(PLATFORM_ID))) {
      return;
    }

    this.watchTilesOverflow();

    let categoriesDone!: () => void;
    this.pageLoader.track(new Promise<void>(resolve => (categoriesDone = resolve)));

    inject(CategoryService)
      .getHomeTiles()
      .pipe(timeout({ first: HOME_API_TIMEOUT_MS }))
      .subscribe({
        next: tiles => {
          this.tiles.set(tiles);
          this.categoryState.set(tiles.length > 0 ? 'ready' : 'fallback');
          categoriesDone();
        },
        error: () => {
          this.categoryState.set('fallback');
          categoriesDone();
        }
      });

    // Banners: los datos (la misma petición que usa el carrusel) y la imagen que se ve.
    this.pageLoader.track(
      firstValueFrom(inject(HomeBannerStore).slides())
        .then(() => nextFrame())
        .then(() => this.pageLoader.bannerImageLoaded())
    );

    // Tras el primer render las secciones hijas (historias) ya registraron lo suyo.
    afterNextRender(() => this.pageLoader.start());
  }

  /**
   * Las flechas y la pausa solo aparecen si las categorías no caben. Se vuelve a
   * medir cuando cambia el ancho del carril (ventana, llegada de las categorías).
   */
  private watchTilesOverflow(): void {
    if (typeof ResizeObserver === 'undefined') return;

    const observer = new ResizeObserver(() => {
      const track = this.tilesTrack()?.nativeElement;
      this.tilesOverflow.set(!!track && track.scrollWidth > track.clientWidth + 4);
    });
    inject(DestroyRef).onDestroy(() => observer.disconnect());

    afterRenderEffect(() => {
      // El carril solo existe con las categorías listas: se observa al aparecer
      // y se vuelve a medir si cambian.
      this.tiles();
      const track = this.tilesTrack()?.nativeElement;
      observer.disconnect();
      if (!track) return;
      observer.observe(track);
      Array.from(track.children).forEach(child => observer.observe(child));
    });
  }

  categoryPath(slug: string): string {
    return '/catalogo/categoria/' + slug;
  }
}
