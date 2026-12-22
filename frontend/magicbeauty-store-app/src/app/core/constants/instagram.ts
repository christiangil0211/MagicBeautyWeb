/**
 * Instagram de la tienda y promoción "Síguenos y llévate 5 % OFF". Único lugar
 * donde se definen la cuenta, la palabra clave y el porcentaje: la tarjeta del
 * inicio, las historias, los reels y el botón flotante los leen de aquí.
 *
 * La promoción no valida cupones en la tienda: el código lo envía la respuesta
 * automática de Instagram (Meta Business Suite) al recibir la palabra clave.
 */
export const INSTAGRAM_USERNAME = 'magicbeautycosmeticscali';

export const INSTAGRAM_PROFILE_URL = `https://www.instagram.com/${INSTAGRAM_USERNAME}/`;

/** Abre directamente el chat de Instagram con la tienda. */
export const INSTAGRAM_DM_URL = `https://ig.me/m/${INSTAGRAM_USERNAME}`;

export const INSTAGRAM_PROMO = {
  /** Lo que la clienta escribe por mensaje directo. */
  keyword: 'QUIERO5',
  /** Descuento en la primera compra, en %. */
  discountPercent: 5
} as const;
