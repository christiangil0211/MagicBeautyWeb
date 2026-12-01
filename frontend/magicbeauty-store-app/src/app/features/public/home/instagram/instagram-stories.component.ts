import { DOCUMENT, isPlatformBrowser } from '@angular/common';
import {
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  PLATFORM_ID,
  afterNextRender,
  computed,
  inject,
  signal,
  viewChild
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';

import { INSTAGRAM_PROFILE_URL, INSTAGRAM_USERNAME } from '../../../../core/constants/instagram';
import { InstagramService } from '../../../../core/services/instagram.service';
import { InstagramStory } from '../../../../shared/models/instagram.model';
import { HomePageLoader } from '../home-page-loader';
import { InstagramThumb, instagramThumb, instagramTimeAgo, trapTabKey } from './instagram-media';

/** Duración de una historia de imagen (o sin medio disponible), como en Instagram. */
export const STORY_IMAGE_MS = 5_000;

/** Arrastre hacia abajo que cierra el visor en el celular. */
const SWIPE_CLOSE_PX = 80;

const PROGRESS_TICK_MS = 50;

/** loading: casillas de carga (reservan el alto) · ready: historias · empty: la sección no existe. */
type StoriesState = 'loading' | 'ready' | 'empty';

/**
 * Historias de Instagram de las últimas 24 h. En el servidor y mientras carga se
 * dibujan círculos de carga con el mismo alto que la fila real; si no hay
 * historias (o el API falla), la sección desaparece por completo.
 */
@Component({
  selector: 'app-instagram-stories',
  templateUrl: './instagram-stories.component.html',
  styleUrl: './instagram-stories.component.scss',
  host: {
    '[class.is-empty]': "state() === 'empty'",
    '(document:keydown)': 'onDocumentKeydown($event)',
    '(window:resize)': 'updateScrollState()'
  }
})
export class InstagramStoriesComponent {
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);

  private timer?: ReturnType<typeof setInterval>;
  private timerStartedAt = 0;
  private opener: HTMLElement | null = null;
  private previousOverflow = '';
  private scrollLocked = false;
  private swipeStartY: number | null = null;
  private swipeClosed = false;

  readonly username = INSTAGRAM_USERNAME;
  readonly profileUrl = INSTAGRAM_PROFILE_URL;
  readonly skeletons = Array.from({ length: 6 }, (_, index) => index);

  readonly state = signal<StoriesState>('loading');
  readonly stories = signal<InstagramStory[]>([]);
  readonly activeIndex = signal<number | null>(null);
  readonly active = computed(() => {
    const index = this.activeIndex();
    return index === null ? null : (this.stories()[index] ?? null);
  });

  /** Avance de la historia actual, de 0 a 1. */
  readonly progress = signal(0);
  readonly muted = signal(true);
  /** El medio de la historia actual no cargó (URL vencida o bloqueada): se muestra el respaldo. */
  readonly mediaFailed = signal(false);

  /** Flechas de la fila: solo cuando hay historias fuera de la vista (hasta 15 en un día). */
  readonly canScrollPrev = signal(false);
  readonly canScrollNext = signal(false);

  private readonly rail = viewChild<ElementRef<HTMLElement>>('rail');
  private readonly dialog = viewChild<ElementRef<HTMLElement>>('dialog');
  private readonly closeButton = viewChild<ElementRef<HTMLButtonElement>>('closeButton');
  private readonly video = viewChild<ElementRef<HTMLVideoElement>>('storyVideo');

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.stopTimer();
      this.unlockScroll();
    });

    if (!isPlatformBrowser(inject(PLATFORM_ID))) {
      return;
    }

    // El loader del inicio espera a saber si hay historias (el servicio nunca falla).
    let feedDone!: () => void;
    inject(HomePageLoader).track(new Promise<void>(resolve => (feedDone = resolve)));

    inject(InstagramService)
      .getFeed()
      .pipe(takeUntilDestroyed())
      .subscribe(feed => {
        this.stories.set(feed.stories);
        this.state.set(feed.stories.length > 0 ? 'ready' : 'empty');
        afterNextRender(() => this.updateScrollState(), { injector: this.injector });
        feedDone();
      });
  }

  /** Desplaza la fila casi una vista completa (deja ver una historia de la vista anterior). */
  scrollRail(direction: -1 | 1): void {
    const rail = this.rail()?.nativeElement;

    rail?.scrollBy({ left: direction * Math.max(rail.clientWidth * 0.8, 120), behavior: 'smooth' });
  }

  updateScrollState(): void {
    const rail = this.rail()?.nativeElement;

    if (!rail) {
      this.canScrollPrev.set(false);
      this.canScrollNext.set(false);
      return;
    }

    this.canScrollPrev.set(rail.scrollLeft > 4);
    this.canScrollNext.set(rail.scrollLeft + rail.clientWidth < rail.scrollWidth - 4);
  }

  thumb(story: InstagramStory): InstagramThumb {
    return instagramThumb(story, this.isVideo(story));
  }

  timeAgo(story: InstagramStory): string {
    return instagramTimeAgo(story.timestamp);
  }

  isVideo(story: InstagramStory): boolean {
    return story.mediaType === 'VIDEO';
  }

  /** Se reproduce el video si hay URL y no falló; si no, cuenta 5 s como una imagen. */
  playsVideo(story: InstagramStory): boolean {
    return this.isVideo(story) && !!story.mediaUrl && !this.mediaFailed();
  }

  showsImage(story: InstagramStory): boolean {
    return !this.isVideo(story) && !!story.mediaUrl && !this.mediaFailed();
  }

  /** Relleno de cada barra: vistas llenas, la actual según su avance y las siguientes vacías. */
  fill(index: number): number {
    const active = this.activeIndex() ?? 0;
    return index < active ? 1 : index > active ? 0 : this.progress();
  }

  open(index: number, event?: Event): void {
    this.opener = (event?.currentTarget as HTMLElement | null) ?? null;
    this.lockScroll();
    this.show(index);

    afterNextRender(() => this.closeButton()?.nativeElement.focus(), { injector: this.injector });
  }

  close(): void {
    if (this.activeIndex() === null) {
      return;
    }

    this.stopTimer();
    this.activeIndex.set(null);
    this.unlockScroll();
    this.opener?.focus();
    this.opener = null;
  }

  next(): void {
    const index = this.activeIndex();

    if (index === null) {
      return;
    }

    if (index < this.stories().length - 1) {
      this.show(index + 1);
    } else {
      this.close();
    }
  }

  previous(): void {
    const index = this.activeIndex();

    if (index !== null) {
      this.show(Math.max(0, index - 1));
    }
  }

  toggleMuted(): void {
    this.muted.update(muted => !muted);

    const video = this.video()?.nativeElement;
    if (video) {
      video.muted = this.muted();
    }
  }

  onVideoProgress(video: HTMLVideoElement): void {
    if (video.duration > 0 && Number.isFinite(video.duration)) {
      this.progress.set(Math.min(1, video.currentTime / video.duration));
    }
  }

  /** El medio no cargó (la URL de Meta venció o está bloqueada): miniatura y enlace a Instagram. */
  onMediaError(): void {
    if (this.mediaFailed()) {
      return;
    }

    this.mediaFailed.set(true);
    this.startTimer();
  }

  onDocumentKeydown(event: KeyboardEvent): void {
    if (this.activeIndex() === null) {
      return;
    }

    switch (event.key) {
      case 'Escape':
        event.preventDefault();
        this.close();
        break;
      case 'ArrowRight':
        this.next();
        break;
      case 'ArrowLeft':
        this.previous();
        break;
      default:
        trapTabKey(event, this.dialog()?.nativeElement);
    }
  }

  onPointerDown(event: PointerEvent): void {
    this.swipeStartY = event.clientY;
    this.swipeClosed = false;
  }

  onPointerUp(event: PointerEvent): void {
    if (this.swipeStartY !== null && event.clientY - this.swipeStartY > SWIPE_CLOSE_PX) {
      this.swipeClosed = true;
      this.close();
    }

    this.swipeStartY = null;
  }

  /** Tocar a la izquierda o a la derecha, salvo que el gesto haya sido un arrastre para cerrar. */
  onTapZone(direction: 'previous' | 'next'): void {
    if (this.swipeClosed) {
      return;
    }

    if (direction === 'next') {
      this.next();
    } else {
      this.previous();
    }
  }

  private show(index: number): void {
    this.stopTimer();
    this.mediaFailed.set(false);
    this.progress.set(0);
    this.activeIndex.set(index);

    const story = this.stories()[index];

    // Los videos avanzan con su propio progreso (timeupdate / ended).
    if (story && !this.playsVideo(story)) {
      this.startTimer();
    }
  }

  private startTimer(): void {
    this.stopTimer();
    this.progress.set(0);
    this.timerStartedAt = Date.now();
    this.timer = setInterval(() => {
      const progress = (Date.now() - this.timerStartedAt) / STORY_IMAGE_MS;

      if (progress >= 1) {
        this.next();
      } else {
        this.progress.set(progress);
      }
    }, PROGRESS_TICK_MS);
  }

  private stopTimer(): void {
    clearInterval(this.timer);
    this.timer = undefined;
  }

  /** Solo deshace el bloqueo que puso el visor (no el de otro panel abierto). */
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
