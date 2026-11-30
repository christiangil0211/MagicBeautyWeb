import { DOCUMENT, NgTemplateOutlet, isPlatformBrowser } from '@angular/common';
import { Component, DestroyRef, ElementRef, Injector, PLATFORM_ID, afterNextRender, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';

import { INSTAGRAM_PROFILE_URL, INSTAGRAM_USERNAME } from '../../../../core/constants/instagram';
import { InstagramService } from '../../../../core/services/instagram.service';
import { InstagramReel } from '../../../../shared/models/instagram.model';
import { InstagramThumb, captionPreview, instagramThumb, trapTabKey } from './instagram-media';

/**
 * Reels recientes en un carrusel de tarjetas 9:16. El inicio lo carga con
 * `@defer (on viewport)`: nada se pide ni se descarga hasta que la sección se
 * acerca a la pantalla. Sin reels (o si el API falla) no se muestra.
 */
@Component({
  selector: 'app-instagram-reels',
  imports: [NgTemplateOutlet],
  templateUrl: './instagram-reels.component.html',
  styleUrl: './instagram-reels.component.scss',
  host: {
    '[class.is-empty]': 'reels().length === 0',
    '(document:keydown)': 'onDocumentKeydown($event)'
  }
})
export class InstagramReelsComponent {
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private opener: HTMLElement | null = null;
  private previousOverflow = '';
  private scrollLocked = false;

  readonly username = INSTAGRAM_USERNAME;
  readonly profileUrl = INSTAGRAM_PROFILE_URL;

  readonly reels = signal<InstagramReel[]>([]);
  readonly playing = signal<InstagramReel | null>(null);

  private readonly dialog = viewChild<ElementRef<HTMLElement>>('dialog');
  private readonly closeButton = viewChild<ElementRef<HTMLButtonElement>>('closeButton');

  constructor() {
    inject(DestroyRef).onDestroy(() => this.unlockScroll());

    if (!isPlatformBrowser(inject(PLATFORM_ID))) {
      return;
    }

    inject(InstagramService)
      .getFeed()
      .pipe(takeUntilDestroyed())
      .subscribe(feed => this.reels.set(feed.reels));
  }

  thumb(reel: InstagramReel): InstagramThumb {
    return instagramThumb(reel, true);
  }

  caption(reel: InstagramReel): string {
    return captionPreview(reel.caption);
  }

  /** Solo los reels con video se abren aquí; los demás son enlaces a Instagram. */
  play(reel: InstagramReel, event: Event): void {
    if (!reel.mediaUrl) {
      return;
    }

    this.opener = event.currentTarget as HTMLElement | null;
    this.lockScroll();
    this.playing.set(reel);

    afterNextRender(() => this.closeButton()?.nativeElement.focus(), { injector: this.injector });
  }

  close(): void {
    if (!this.playing()) {
      return;
    }

    this.playing.set(null);
    this.unlockScroll();
    this.opener?.focus();
    this.opener = null;
  }

  /** Clic en el fondo oscuro (no en el video) cierra el modal. */
  onBackdropClick(event: MouseEvent): void {
    if (event.target === event.currentTarget) {
      this.close();
    }
  }

  onDocumentKeydown(event: KeyboardEvent): void {
    if (!this.playing()) {
      return;
    }

    if (event.key === 'Escape') {
      event.preventDefault();
      this.close();
    } else {
      trapTabKey(event, this.dialog()?.nativeElement);
    }
  }

  private lockScroll(): void {
    if (this.scrollLocked) {
      return;
    }

    this.previousOverflow = this.document.body.style.overflow;
    this.document.body.style.overflow = 'hidden';
    this.scrollLocked = true;
  }

  private unlockScroll(): void {
    if (this.scrollLocked) {
      this.document.body.style.overflow = this.previousOverflow;
      this.scrollLocked = false;
    }
  }
}
