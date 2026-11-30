import { InstagramReel, InstagramStory } from '../../../../shared/models/instagram.model';

/** Qué dibujar como miniatura: una imagen, el primer cuadro de un video o nada. */
export type InstagramThumb =
  | { kind: 'image'; src: string }
  | { kind: 'video'; src: string }
  | { kind: 'none' };

/**
 * Miniatura de una historia o un reel. Meta no siempre envía `thumbnailUrl` en
 * las historias de video: entonces se usa el primer cuadro del video (con
 * preload="metadata", sin descargarlo entero).
 */
export function instagramThumb(item: InstagramStory | InstagramReel, isVideo: boolean): InstagramThumb {
  if (item.thumbnailUrl) {
    return { kind: 'image', src: item.thumbnailUrl };
  }

  if (item.mediaUrl) {
    // #t=0.1: Safari en iOS no pinta el cuadro 0 si no se le pide un instante.
    return isVideo ? { kind: 'video', src: `${item.mediaUrl}#t=0.1` } : { kind: 'image', src: item.mediaUrl };
  }

  return { kind: 'none' };
}

/** "hace 5 min", "hace 3 h" o "hace 2 d" a partir de la fecha ISO de Meta. */
export function instagramTimeAgo(timestamp: string | null, now: number = Date.now()): string {
  const time = timestamp ? Date.parse(timestamp) : NaN;

  if (Number.isNaN(time)) {
    return '';
  }

  const minutes = Math.max(0, Math.floor((now - time) / 60_000));

  if (minutes < 60) {
    return minutes <= 1 ? 'hace 1 min' : `hace ${minutes} min`;
  }

  const hours = Math.floor(minutes / 60);

  return hours < 24 ? `hace ${hours} h` : `hace ${Math.floor(hours / 24)} d`;
}

/** Primera línea del caption, recortada para la tarjeta del reel. */
export function captionPreview(caption: string | null, maxLength = 80): string {
  const firstLine = (caption ?? '').split(/\r?\n/).find(line => line.trim().length > 0)?.trim() ?? '';

  return firstLine.length > maxLength ? `${firstLine.slice(0, maxLength - 1).trimEnd()}…` : firstLine;
}

/** Elementos del diálogo que reciben el foco con Tab (para mantenerlo dentro). */
export function trapTabKey(event: KeyboardEvent, container: HTMLElement | undefined): void {
  if (event.key !== 'Tab' || !container) {
    return;
  }

  const focusable = Array.from(
    container.querySelectorAll<HTMLElement>('a[href], button:not([disabled]), video[controls], [tabindex]:not([tabindex="-1"])')
  );

  if (focusable.length === 0) {
    return;
  }

  const first = focusable[0];
  const last = focusable[focusable.length - 1];
  const active = container.ownerDocument.activeElement;

  if (event.shiftKey && (active === first || !container.contains(active))) {
    event.preventDefault();
    last.focus();
  } else if (!event.shiftKey && (active === last || !container.contains(active))) {
    event.preventDefault();
    first.focus();
  }
}
