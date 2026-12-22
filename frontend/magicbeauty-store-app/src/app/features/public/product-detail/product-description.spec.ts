import { DESCRIPTION_CLAMP_CHARS, toDescriptionView } from './product-description';

describe('toDescriptionView', () => {
  it.each([
    ['Shampoo para el cabello. Contenido 450ml', 'Shampoo para el cabello.', '450 ml'],
    ['Crema hidratante. Contenido: 100 g.', 'Crema hidratante.', '100 g'],
    ['Contiene 500 ML. Ideal para uso diario.', 'Ideal para uso diario.', '500 ml'],
    ['Tónico facial, contenido: 120 gr, sin alcohol', 'Tónico facial, sin alcohol', '120 gr'],
    ['Aceite capilar. Contenido neto: 1,5 oz', 'Aceite capilar.', '1,5 oz'],
    ['Pestañas postizas. Contiene 10 und', 'Pestañas postizas.', '10 und']
  ])('separa el contenido de "%s"', (raw, text, content) => {
    expect(toDescriptionView(raw)).toEqual({ text, content, long: false });
  });

  it('deja el texto como está cuando no menciona el contenido', () => {
    expect(toDescriptionView('Labial mate  de larga\n duración.')).toEqual({
      text: 'Labial mate de larga duración.',
      content: null,
      long: false
    });
  });

  it('no confunde un número suelto con el contenido', () => {
    expect(toDescriptionView('Paleta con 12 sombras.')?.content).toBeNull();
  });

  it.each([null, undefined, '', '   \n  '])('no muestra el bloque sin descripción (%j)', raw => {
    expect(toDescriptionView(raw)).toBeNull();
  });

  it('muestra solo el contenido si es lo único que dice la descripción', () => {
    expect(toDescriptionView('Contenido: 450 ml')).toEqual({ text: '', content: '450 ml', long: false });
  });

  it('marca como largo un texto que pasa del límite', () => {
    const long = 'a'.repeat(DESCRIPTION_CLAMP_CHARS + 1);
    const short = 'a'.repeat(DESCRIPTION_CLAMP_CHARS);

    expect(toDescriptionView(long)?.long).toBe(true);
    expect(toDescriptionView(short)?.long).toBe(false);
  });

  it('mide el largo sin contar el contenido que se quitó', () => {
    const text = 'a'.repeat(DESCRIPTION_CLAMP_CHARS - 5) + '.';

    expect(toDescriptionView(text + ' Contenido: 450 ml')?.long).toBe(false);
  });
});
