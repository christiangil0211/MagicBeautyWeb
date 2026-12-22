/** Descripción lista para la ficha: el texto y el contenido (450 ml, 100 g…) por separado. */
export interface ProductDescriptionView {
  /** Texto sin la mención del contenido y con los espacios normalizados. */
  text: string;
  /** Contenido normalizado, p. ej. "450 ml"; null si el texto no lo menciona. */
  content: string | null;
  /** El texto pasa del límite y se muestra recortado con "Leer más". */
  long: boolean;
}

/** A partir de cuántos caracteres la descripción se recorta con "Leer más". */
export const DESCRIPTION_CLAMP_CHARS = 260;

/**
 * "Contenido 450ml", "Contenido: 100 g", "Contiene 500 ML", "Contenido neto: 1,5 l".
 * Las unidades largas van primero para que "gr" no quede como "g" + "r".
 */
const CONTENT_PATTERN =
  /\b(?:contenido(?:\s+neto)?|contiene)\s*:?\s*(\d+(?:[.,]\d+)?)\s*(unidades|und|ml|gr|oz|g|l)\b\.?/i;

/**
 * Separa el contenido del texto de la descripción. Devuelve null si no hay
 * descripción, para que la ficha no muestre el bloque.
 */
export function toDescriptionView(raw: string | null | undefined): ProductDescriptionView | null {
  const normalized = normalizeSpaces(raw ?? '');

  if (!normalized) {
    return null;
  }

  const match = CONTENT_PATTERN.exec(normalized);
  const content = match ? match[1] + ' ' + match[2].toLowerCase() : null;
  const text = match
    ? normalizeSpaces(normalized.slice(0, match.index) + ' ' + normalized.slice(match.index + match[0].length))
        // Lo que quede colgando al quitar el contenido: "… raíz. ." o "… raíz ,".
        .replace(/\s+([.,;:])/g, '$1')
        .replace(/([.,;:])(?:\s*[.,;:])+/g, '$1')
        .replace(/^[\s.,;:-]+/, '')
    : normalized;

  if (!text && !content) {
    return null;
  }

  return { text, content, long: text.length > DESCRIPTION_CLAMP_CHARS };
}

function normalizeSpaces(value: string): string {
  return value.replace(/\s+/g, ' ').trim();
}
