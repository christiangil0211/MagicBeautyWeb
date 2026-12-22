/** Mismas reglas que el API (BannerImageRules), para avisar antes de subir. */
export const BANNER_IMAGE_ACCEPT = 'image/jpeg,image/png,image/webp';
export const BANNER_IMAGE_TYPES = ['image/jpeg', 'image/png', 'image/webp'];
export const BANNER_IMAGE_MAX_BYTES = 3 * 1024 * 1024;
export const BANNER_MIN_WIDTH = 1600;
export const BANNER_MAX_WIDTH = 4400;
export const BANNER_RATIO = 3;
export const BANNER_RATIO_TOLERANCE = 0.02;
export const BANNER_COPY_WIDTHS = [768, 1280] as const;

/** Mensaje de error si la imagen no sirve; null si sirve. */
export function bannerImageProblem(file: Pick<File, 'type' | 'size'>, width: number, height: number): string | null {
  if (!BANNER_IMAGE_TYPES.includes(file.type)) return 'Usa una imagen JPG, PNG o WebP.';
  if (file.size === 0 || file.size > BANNER_IMAGE_MAX_BYTES) return 'La imagen debe pesar como máximo 3 MB. Expórtala en JPG o WebP con calidad 80 %.';
  if (width < BANNER_MIN_WIDTH || width > BANNER_MAX_WIDTH) {
    return `La imagen mide ${width} × ${height} px. Debe tener entre ${BANNER_MIN_WIDTH} y ${BANNER_MAX_WIDTH} px de ancho (ideal 2172 × 724).`;
  }
  if (Math.abs(width / height - BANNER_RATIO) / BANNER_RATIO > BANNER_RATIO_TOLERANCE) {
    return `La imagen mide ${width} × ${height} px y debe ser 3 veces más ancha que alta (ideal 2172 × 724).`;
  }
  return null;
}

export interface PreparedBannerImage {
  width: number;
  height: number;
  /** Copias WebP livianas; faltan si el navegador no sabe generar WebP. */
  image768?: Blob;
  image1280?: Blob;
}

/**
 * Lee las medidas y genera en el navegador las copias de 768 y 1280 px (WebP al
 * 82 %): el celular descarga ~40 KB en vez de la imagen completa.
 */
export async function prepareBannerImage(file: File): Promise<PreparedBannerImage> {
  const bitmap = await createImageBitmap(file);

  try {
    const prepared: PreparedBannerImage = { width: bitmap.width, height: bitmap.height };

    for (const width of BANNER_COPY_WIDTHS) {
      if (width >= bitmap.width) continue;

      const canvas = document.createElement('canvas');
      canvas.width = width;
      canvas.height = Math.round((width * bitmap.height) / bitmap.width);
      const context = canvas.getContext('2d');
      if (!context) return prepared;

      context.imageSmoothingQuality = 'high';
      context.drawImage(bitmap, 0, 0, canvas.width, canvas.height);

      const blob = await new Promise<Blob | null>(resolve => canvas.toBlob(resolve, 'image/webp', 0.82));
      // Safari antiguo devuelve PNG: sin copias, la tienda usa la original.
      if (!blob || blob.type !== 'image/webp') return { width: bitmap.width, height: bitmap.height };

      if (width === 768) prepared.image768 = blob;
      else prepared.image1280 = blob;
    }

    return prepared;
  } finally {
    bitmap.close();
  }
}

/** Imagen para celular: cuadrada, ideal 1080 × 1080 px (mismas reglas que el API). */
export const BANNER_MOBILE_MAX_BYTES = 2 * 1024 * 1024;
export const BANNER_MOBILE_SIZE = 1080;
export const BANNER_MOBILE_MIN_WIDTH = 720;
export const BANNER_MOBILE_MAX_WIDTH = 2160;

/** Mensaje de error si la imagen para celular no sirve (tras prepararla); null si sirve. */
export function bannerMobileImageProblem(type: string, size: number, width: number, height: number): string | null {
  if (!BANNER_IMAGE_TYPES.includes(type)) return 'Usa una imagen JPG, PNG o WebP.';
  if (Math.abs(width / height - 1) > BANNER_RATIO_TOLERANCE) {
    return `La imagen mide ${width} × ${height} px y debe ser cuadrada (ideal ${BANNER_MOBILE_SIZE} × ${BANNER_MOBILE_SIZE}).`;
  }
  if (width < BANNER_MOBILE_MIN_WIDTH || width > BANNER_MOBILE_MAX_WIDTH) {
    return `La imagen mide ${width} × ${height} px. Debe tener entre ${BANNER_MOBILE_MIN_WIDTH} y ${BANNER_MOBILE_MAX_WIDTH} px de ancho (ideal ${BANNER_MOBILE_SIZE} × ${BANNER_MOBILE_SIZE}).`;
  }
  if (size === 0 || size > BANNER_MOBILE_MAX_BYTES) return 'La imagen para celular debe pesar como máximo 2 MB. Expórtala en JPG o WebP con calidad 80 %.';
  return null;
}

export interface PreparedMobileImage {
  /** Lo que se sube: la copia WebP de 1080 px o, si no se pudo hacer o pesa más, el original. */
  file: Blob;
  width: number;
  height: number;
}

/**
 * Deja la imagen para celular en 1080 px de ancho como máximo, en WebP al 85 %
 * (un celular no necesita más). Si el navegador no sabe generar WebP o la copia
 * pesa más, se usa el archivo original.
 */
export async function prepareMobileImage(file: File): Promise<PreparedMobileImage> {
  const bitmap = await createImageBitmap(file);

  try {
    const original: PreparedMobileImage = { file, width: bitmap.width, height: bitmap.height };
    const width = Math.min(bitmap.width, BANNER_MOBILE_SIZE);
    const height = Math.round((width * bitmap.height) / bitmap.width);

    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const context = canvas.getContext('2d');
    if (!context) return original;

    context.imageSmoothingQuality = 'high';
    context.drawImage(bitmap, 0, 0, width, height);

    const blob = await new Promise<Blob | null>(resolve => canvas.toBlob(resolve, 'image/webp', 0.85));
    if (!blob || blob.type !== 'image/webp' || blob.size >= file.size) return original;

    return { file: blob, width, height };
  } finally {
    bitmap.close();
  }
}
