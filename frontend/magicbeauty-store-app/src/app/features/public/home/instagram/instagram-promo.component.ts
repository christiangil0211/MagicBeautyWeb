import { DOCUMENT } from '@angular/common';
import { Component, DestroyRef, inject, signal } from '@angular/core';

import { INSTAGRAM_DM_URL, INSTAGRAM_PROMO } from '../../../../core/constants/instagram';
import { STORE_SOCIAL_LINKS } from '../../../../core/constants/store-contact';

/** Tiempo que el botón muestra "Copiado" antes de volver a su texto. */
const COPIED_FEEDBACK_MS = 2_500;

type CopyState = 'idle' | 'copied' | 'failed';

/**
 * Tarjeta "Síguenos y llévate 5 % OFF". Siempre visible y sin datos del API: se
 * dibuja en el servidor y su alto no cambia en el navegador (el aviso de copiado
 * reemplaza el texto del botón en vez de agregar una línea).
 */
@Component({
  selector: 'app-instagram-promo',
  templateUrl: './instagram-promo.component.html',
  styleUrl: './instagram-promo.component.scss'
})
export class InstagramPromoComponent {
  private readonly document = inject(DOCUMENT);
  private resetTimer?: ReturnType<typeof setTimeout>;

  readonly keyword = INSTAGRAM_PROMO.keyword;
  readonly discount = INSTAGRAM_PROMO.discountPercent;
  readonly dmUrl = INSTAGRAM_DM_URL;
  readonly socialLinks = STORE_SOCIAL_LINKS;

  readonly copyState = signal<CopyState>('idle');

  constructor() {
    inject(DestroyRef).onDestroy(() => clearTimeout(this.resetTimer));
  }

  async copyKeyword(): Promise<void> {
    const clipboard = this.document.defaultView?.navigator.clipboard;

    try {
      if (!clipboard) {
        throw new Error('Portapapeles no disponible');
      }

      await clipboard.writeText(this.keyword);
      this.copyState.set('copied');
    } catch {
      this.copyState.set('failed');
    }

    clearTimeout(this.resetTimer);
    this.resetTimer = setTimeout(() => this.copyState.set('idle'), COPIED_FEEDBACK_MS);
  }
}
