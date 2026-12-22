import { isPlatformBrowser } from '@angular/common';
import {
  Component,
  DestroyRef,
  ElementRef,
  PLATFORM_ID,
  afterRenderEffect,
  inject,
  input,
  output,
  signal,
  viewChild
} from '@angular/core';
import { RouterLink } from '@angular/router';

/** Una marca de la franja: su nombre (el del filtro), su logo si lo tiene y cuántos productos aporta. */
export interface CatalogBrandStripItem {
  name: string;
  logoUrl: string | null;
  count: number;
}

/**
 * Franja de logos de las marcas del listado, encima de los resultados del
 * catálogo digital. Tocar una marca la usa como filtro (y otra vez la quita):
 * no se sale de la página ni se pierde la categoría o la búsqueda. Si no caben,
 * se recorren con las flechas o con el dedo; no avanza sola, porque es parte de
 * una página de resultados. Cierra con "Ver todas las marcas" (/marcas).
 */
@Component({
  selector: 'app-catalog-brand-strip',
  imports: [RouterLink],
  styleUrl: './catalog-brand-strip.component.scss',
  template: `
    <nav class="brand-strip" aria-label="Marcas de estos resultados">
      <button
        type="button"
        class="brand-strip__arrow"
        [class.brand-strip__arrow--idle]="!overflow()"
        aria-label="Ver marcas anteriores"
        (click)="scrollPage(-1)">
        <i class="pi pi-angle-left" aria-hidden="true"></i>
      </button>

      <ul #track class="brand-strip__track">
        @for (brand of brands(); track brand.name) {
          <li>
            <button
              type="button"
              class="brand-chip"
              [class.brand-chip--selected]="selected().has(brand.name)"
              [attr.aria-pressed]="selected().has(brand.name)"
              [attr.aria-label]="brand.name + ', ' + brand.count + (brand.count === 1 ? ' producto' : ' productos')"
              [title]="brand.name"
              (click)="toggle.emit(brand.name)">
              <span class="brand-chip__logo">
                @if (brand.logoUrl) {
                  <img [src]="brand.logoUrl" alt="" width="120" height="60" loading="lazy" decoding="async" />
                } @else {
                  <!-- Sin logo, la marca no desaparece: va su nombre. -->
                  <span class="brand-chip__initials">{{ brand.name }}</span>
                }
                @if (selected().has(brand.name)) {
                  <i class="pi pi-check brand-chip__check" aria-hidden="true"></i>
                }
              </span>
              <span class="brand-chip__name">{{ brand.name }}</span>
            </button>
          </li>
        }
        <li>
          <a class="brand-chip brand-chip--all" routerLink="/marcas">
            <span class="brand-chip__logo"><i class="pi pi-plus" aria-hidden="true"></i></span>
            <span class="brand-chip__name">Ver todas las marcas</span>
          </a>
        </li>
      </ul>

      <button
        type="button"
        class="brand-strip__arrow"
        [class.brand-strip__arrow--idle]="!overflow()"
        aria-label="Ver más marcas"
        (click)="scrollPage(1)">
        <i class="pi pi-angle-right" aria-hidden="true"></i>
      </button>
    </nav>
  `
})
export class CatalogBrandStripComponent {
  readonly brands = input.required<CatalogBrandStripItem[]>();
  readonly selected = input<ReadonlySet<string>>(new Set());
  /** Nombre de la marca tocada: quien usa la franja la marca o la quita del filtro. */
  readonly toggle = output<string>();

  /** Hay más marcas de las que caben: se muestran las flechas. */
  readonly overflow = signal(false);
  private readonly track = viewChild.required<ElementRef<HTMLElement>>('track');

  constructor() {
    if (!isPlatformBrowser(inject(PLATFORM_ID)) || typeof ResizeObserver === 'undefined') return;

    const observer = new ResizeObserver(() => {
      const track = this.track().nativeElement;
      this.overflow.set(track.scrollWidth > track.clientWidth + 4);
    });
    inject(DestroyRef).onDestroy(() => observer.disconnect());

    afterRenderEffect(() => {
      // Se vuelve a medir cuando cambian las marcas (otra categoría, búsqueda o filtro).
      this.brands();
      const track = this.track().nativeElement;
      observer.disconnect();
      observer.observe(track);
      Array.from(track.children).forEach(child => observer.observe(child));
    });
  }

  /** Flechas: avanza o retrocede casi un ancho visible. */
  scrollPage(direction: 1 | -1): void {
    const track = this.track().nativeElement;
    track.scrollBy?.({ left: direction * track.clientWidth * 0.9, behavior: 'smooth' });
  }
}
