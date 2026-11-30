import { Component } from '@angular/core';

import { INSTAGRAM_PROFILE_URL } from '../../../core/constants/instagram';
import { STORE_SOCIAL_LINKS } from '../../../core/constants/store-contact';

/**
 * Botones flotantes de redes, apilados encima del de WhatsApp y centrados con él:
 * TikTok arriba e Instagram en medio. Usan el mismo desplazamiento
 * (--mb-floating-offset) para no tapar las pestañas fijas del portal en el celular.
 */
@Component({
  selector: 'app-social-buttons',
  template: `
    <nav class="social" aria-label="Redes sociales">
      @if (tiktokUrl) {
        <a class="social__btn social__btn--tiktok" [href]="tiktokUrl" target="_blank" rel="noopener noreferrer" aria-label="TikTok" title="Síguenos en TikTok">
          <svg viewBox="0 0 24 24" width="24" height="24" fill="currentColor" aria-hidden="true" focusable="false">
            <path
              d="M12.53.02C13.84 0 15.14.01 16.44 0c.08 1.53.63 3.09 1.75 4.17 1.12 1.11 2.7 1.62 4.24 1.79v4.03c-1.44-.05-2.89-.35-4.2-.97-.57-.26-1.1-.59-1.62-.93-.01 2.92.01 5.84-.02 8.75-.08 1.4-.54 2.79-1.35 3.94-1.31 1.92-3.58 3.17-5.91 3.21-1.43.08-2.86-.31-4.08-1.03-2.02-1.19-3.44-3.37-3.65-5.71-.02-.5-.03-1-.01-1.49.18-1.9 1.12-3.72 2.58-4.96 1.66-1.44 3.98-2.13 6.15-1.72.02 1.48-.04 2.96-.04 4.44-.99-.32-2.15-.23-3.02.37-.63.41-1.11 1.04-1.36 1.75-.21.51-.15 1.07-.14 1.61.24 1.64 1.82 3.02 3.5 2.87 1.12-.01 2.19-.66 2.77-1.61.19-.33.4-.67.41-1.06.1-1.79.06-3.57.07-5.36.01-4.03-.01-8.05.02-12.07z" />
          </svg>
        </a>
      }

      <a class="social__btn social__btn--instagram" [href]="instagramUrl" target="_blank" rel="noopener noreferrer" aria-label="Instagram" title="Síguenos en Instagram">
        <svg viewBox="0 0 24 24" width="26" height="26" fill="none" stroke="currentColor" stroke-width="2" aria-hidden="true" focusable="false">
          <rect x="3" y="3" width="18" height="18" rx="5" />
          <circle cx="12" cy="12" r="4" />
          <circle cx="17.5" cy="6.5" r="1.2" fill="currentColor" stroke="none" />
        </svg>
      </a>
    </nav>
  `,
  styles: `
    /* Medidas del botón de WhatsApp (80 px; 70 px en móvil): estos van centrados encima. */
    .social {
      --wa-size: 80px;
      --btn-size: 56px;
      --edge: max(1.25rem, env(safe-area-inset-right));
      --base: max(1.25rem, env(safe-area-inset-bottom));

      position: fixed;
      right: calc(var(--edge) + (var(--wa-size) - var(--btn-size)) / 2);
      bottom: calc(var(--base) + var(--wa-size) + 0.5rem);
      /* Igual que WhatsApp: debajo del overlay (20) y los paneles móviles (30). */
      z-index: 15;
      display: flex;
      flex-direction: column;
      gap: 0.6rem;
    }

    .social__btn {
      display: grid;
      place-items: center;
      width: var(--btn-size);
      height: var(--btn-size);
      border-radius: 50%;
      color: #fff;
      box-shadow: 0 4px 12px rgba(0, 0, 0, 0.18);
      text-decoration: none;
      transition:
        transform 0.2s ease,
        box-shadow 0.2s ease;

      &:hover {
        transform: translateY(-2px);
        box-shadow: 0 6px 16px rgba(0, 0, 0, 0.22);
      }

      &:focus-visible {
        outline: 3px solid var(--mb-primary);
        outline-offset: 3px;
      }
    }

    .social__btn--instagram {
      background: radial-gradient(circle at 30% 107%, #fdf497 0%, #fd5949 45%, #d6249f 60%, #285aeb 90%);
    }

    /* Negro con el desfase cian y rojo característico de TikTok. */
    .social__btn--tiktok {
      background: #000;

      svg {
        filter: drop-shadow(-1.5px -1.5px 0 #25f4ee) drop-shadow(1.5px 1.5px 0 #fe2c55);
      }
    }

    @media (max-width: 640px) {
      .social {
        --wa-size: 70px;
        --btn-size: 50px;
        --edge: max(1rem, env(safe-area-inset-right));
        --base: calc(max(1rem, env(safe-area-inset-bottom)) + var(--mb-floating-offset, 0px));

        gap: 0.5rem;
      }

      .social__btn svg {
        width: 22px;
        height: 22px;
      }
    }

    @media (prefers-reduced-motion: reduce) {
      .social__btn {
        transition: none;
      }
    }
  `
})
export class SocialButtonsComponent {
  readonly instagramUrl = INSTAGRAM_PROFILE_URL;
  readonly tiktokUrl = STORE_SOCIAL_LINKS.find(link => link.name === 'TikTok')?.url;
}
