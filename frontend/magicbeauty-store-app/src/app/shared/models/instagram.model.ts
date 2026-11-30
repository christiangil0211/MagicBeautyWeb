/** Respuesta de GET /api/social/instagram. Listas vacías si Meta no respondió. */
export interface InstagramFeed {
  username: string;
  profileUrl: string;
  /** De la más antigua a la más nueva (solo las últimas 24 h). */
  stories: InstagramStory[];
  /** Del más nuevo al más antiguo. */
  reels: InstagramReel[];
}

/**
 * `mediaUrl` es un enlace temporal de Meta y puede ser nulo (contenido con
 * derechos de autor); `thumbnailUrl` suele faltar en las historias de video.
 */
export interface InstagramStory {
  id: string;
  mediaType: 'IMAGE' | 'VIDEO' | string;
  mediaUrl: string | null;
  thumbnailUrl: string | null;
  permalink: string;
  timestamp: string;
}

export interface InstagramReel {
  id: string;
  mediaUrl: string | null;
  thumbnailUrl: string | null;
  permalink: string;
  caption: string | null;
  timestamp: string | null;
}
