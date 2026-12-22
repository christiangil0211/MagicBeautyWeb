import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { ConfirmationService } from 'primeng/api';
import { of, throwError } from 'rxjs';

import { HomeBannerService } from '../../../core/services/home-banner.service';
import { HomeBanner } from '../../../shared/models/home-banner.model';
import { HOME_SLIDES } from '../../public/portal/home-slides';
import { AdminHomeBannersComponent, INTERNAL_PATH, bannerStatus } from './admin-home-banners.component';
import { bannerImageProblem, bannerMobileImageProblem } from './banner-image';
import { buildBannerPrompt } from './banner-prompt';

const banner = (id: number, changes: Partial<HomeBanner> = {}): HomeBanner => ({
  id,
  name: `banner ${id}`,
  title: `Título ${id}`,
  altText: `Alt ${id}`,
  imageUrl: `https://blob/home-banners/${id}/a.webp`,
  imageWidth: 2172,
  imageHeight: 724,
  imageUrl768: null,
  imageUrl1280: null,
  mobileImageUrl: null,
  mobileImageWidth: 0,
  mobileImageHeight: 0,
  link: null,
  hotspots: [],
  mobileCtas: [],
  noteHighlight: null,
  noteText: null,
  startsOn: null,
  endsOn: null,
  sortOrder: id,
  isActive: true,
  isVisibleToday: true,
  createdAt: '',
  updatedAt: '',
  ...changes
});

describe('bannerStatus', () => {
  const today = '2026-12-10';

  it('explains why a banner is or is not on the store today', () => {
    expect(bannerStatus(banner(1, { imageUrl: null }), today).label).toBe('Sin imagen');
    expect(bannerStatus(banner(1, { isActive: false }), today).label).toBe('Inactivo');
    expect(bannerStatus(banner(1, { startsOn: '2026-12-15' }), today).label).toBe('Desde el 15/12');
    expect(bannerStatus(banner(1, { endsOn: '2026-12-09' }), today).label).toBe('Vencido');
    expect(bannerStatus(banner(1, { endsOn: '2026-12-24' }), today).label).toBe('Visible hasta el 24/12');
    expect(bannerStatus(banner(1), today)).toEqual({ label: 'Visible', severity: 'success' });
  });
});

describe('INTERNAL_PATH', () => {
  it.each(['/', '/catalogo', '/catalogo?categoria=labiales', '/calendarios-de-adviento#cotizar'])('accepts %s', path => {
    expect(INTERNAL_PATH.test(path)).toBe(true);
  });

  it.each(['https://otro.com', '//otro.com', 'catalogo', 'javascript:alert(1)', '/a b'])('rejects %s', path => {
    expect(INTERNAL_PATH.test(path)).toBe(false);
  });
});

describe('bannerImageProblem', () => {
  const jpg = { type: 'image/jpeg', size: 400_000 };

  it('accepts 3:1 images like the API', () => {
    expect(bannerImageProblem(jpg, 2172, 724)).toBeNull();
    expect(bannerImageProblem(jpg, 2000, 671)).toBeNull();
  });

  it('explains what is wrong', () => {
    expect(bannerImageProblem({ type: 'image/gif', size: 1 }, 2172, 724)).toContain('JPG, PNG o WebP');
    expect(bannerImageProblem({ type: 'image/png', size: 4 * 1024 * 1024 }, 2172, 724)).toContain('3 MB');
    expect(bannerImageProblem(jpg, 1920, 1080)).toContain('3 veces más ancha');
    expect(bannerImageProblem(jpg, 1200, 400)).toContain('entre 1600 y 4400');
  });
});

describe('bannerMobileImageProblem', () => {
  it('accepts square images like the API', () => {
    expect(bannerMobileImageProblem('image/webp', 200_000, 1080, 1080)).toBeNull();
    expect(bannerMobileImageProblem('image/jpeg', 200_000, 720, 718)).toBeNull();
  });

  it('explains what is wrong', () => {
    expect(bannerMobileImageProblem('image/gif', 1, 1080, 1080)).toContain('JPG, PNG o WebP');
    expect(bannerMobileImageProblem('image/jpeg', 200_000, 2172, 724)).toContain('cuadrada');
    expect(bannerMobileImageProblem('image/jpeg', 200_000, 500, 500)).toContain('entre 720 y 2160');
    expect(bannerMobileImageProblem('image/png', 3 * 1024 * 1024, 1080, 1080)).toContain('2 MB');
  });
});

describe('buildBannerPrompt', () => {
  const base = {
    mode: 'full' as const,
    theme: 'Navidad',
    headline: 'Regala belleza',
    subtitle: 'Kits listos',
    buttons: ['Ver regalos', 'Cotiza el tuyo'],
    products: 'labiales',
    style: 'christmas',
    extra: ''
  };

  it('includes the carousel conditions and the exact texts', () => {
    const prompt = buildBannerPrompt(base);

    expect(prompt).toContain('2172 × 724 píxeles');
    expect(prompt).toContain('proporción 3:1');
    expect(prompt).toContain('franja inferior central');
    expect(prompt).toContain('#EC1C79');
    expect(prompt).toContain('Titular: "Regala belleza"');
    expect(prompt).toContain('"Ver regalos" y "Cotiza el tuyo"');
    expect(prompt).toContain('navideño');
  });

  it('asks for no text at all in background mode', () => {
    const prompt = buildBannerPrompt({ ...base, mode: 'background' });

    expect(prompt).toContain('NO incluyas ningún texto');
    expect(prompt).not.toContain('Titular:');
    expect(prompt).not.toContain('Ver regalos');
  });

  it('only asks for the wide image without the phone version', () => {
    const prompt = buildBannerPrompt(base);

    expect(prompt).not.toContain('1080 × 1080');
    expect(prompt).not.toContain('IMAGEN 2');
  });

  it('asks for both images of the same banner in one prompt, with the texts written once', () => {
    const prompt = buildBannerPrompt({ ...base, includeMobile: true });

    expect(prompt).toContain('Crea DOS imágenes del mismo banner');
    expect(prompt).toContain('IMAGEN 1: HORIZONTAL');
    expect(prompt).toContain('2172 × 724 píxeles');
    expect(prompt).toContain('IMAGEN 2: CUADRADA');
    expect(prompt).toContain('1080 × 1080 píxeles');
    expect(prompt).toContain('al menos 110 px');
    expect(prompt).toContain('"Ver regalos" centrado en la mitad izquierda y "Cotiza el tuyo" centrado en la mitad derecha');
    expect(prompt).not.toContain('Solo un botón');
    expect(buildBannerPrompt({ ...base, buttons: ['Ver regalos'], includeMobile: true })).toContain('Solo un botón: "Ver regalos"');
    expect(prompt.match(/Titular:/g)?.length).toBe(1);
  });

  it('keeps both images free of text in background mode', () => {
    const prompt = buildBannerPrompt({ ...base, mode: 'background', includeMobile: true });

    expect(prompt).toContain('NO incluyas ningún texto, letra, número, botón ni logo en ninguna de las dos imágenes');
    expect(prompt).toContain('mitad superior como espacio limpio');
    expect(prompt).not.toContain('Titular:');
    expect(prompt).not.toContain('Solo un botón');
  });

  it('skips empty optional parts', () => {
    const prompt = buildBannerPrompt({ ...base, subtitle: ' ', buttons: ['', ''], extra: '' });

    expect(prompt).not.toContain('Texto secundario');
    expect(prompt).not.toContain('Botón');
    expect(prompt).not.toContain('INDICACIONES ADICIONALES');
  });
});

function setup(banners: HomeBanner[] = [banner(1), banner(2, { isActive: false, isVisibleToday: false }), banner(3)]) {
  const service = {
    getAll: vi.fn().mockReturnValue(of(banners)),
    create: vi.fn(),
    update: vi.fn(),
    delete: vi.fn(),
    uploadImage: vi.fn(),
    uploadMobileImage: vi.fn(),
    deleteMobileImage: vi.fn(),
    reorder: vi.fn(),
    getVisible: vi.fn().mockReturnValue(of([]))
  };
  TestBed.configureTestingModule({
    imports: [AdminHomeBannersComponent],
    providers: [provideRouter([]), { provide: HomeBannerService, useValue: service }]
  });
  const fixture = TestBed.createComponent(AdminHomeBannersComponent);
  fixture.detectChanges();
  return { fixture, component: fixture.componentInstance, service, root: fixture.nativeElement as HTMLElement };
}

it('lists the banners in carousel order with their status', () => {
  const { root } = setup();
  const rows = Array.from(root.querySelectorAll('.banner-row'));

  expect(rows.map(row => row.querySelector('strong')?.textContent?.trim())).toEqual(['1. banner 1', '2. banner 2', '3. banner 3']);
  expect(rows[1].textContent).toContain('Inactivo');
  expect(rows[1].classList).toContain('banner-row--hidden');
});

it('previews only what the store shows today, or the fallback banners', () => {
  expect(setup().component.previewSlides().map(slide => slide.id)).toEqual(['banner-1', 'banner-3']);

  TestBed.resetTestingModule();
  expect(setup([]).component.previewSlides()).toBe(HOME_SLIDES);
});

it('puts the unsaved changes of the selected banner in the preview', () => {
  const { component } = setup();

  component.select(component.banners()[1]);
  component.form.controls.title.setValue('Nuevo título');

  const slides = component.previewSlides();
  expect(slides.map(slide => slide.id)).toEqual(['banner-1', 'banner-2', 'banner-3']);
  expect(slides[1].title).toBe('Nuevo título');
  expect(component.draftHiddenToday()).toBe(true);
});

it('asks for the zones when the banner links by zones', () => {
  const { component } = setup();

  component.select(component.banners()[0]);
  component.form.controls.linkMode.setValue('zones');
  expect(component.formProblem()).toContain('Dibuja al menos una zona');

  component.addHotspot();
  expect(component.formProblem()).toContain('Completa la zona 1');

  component.hotspots.at(0).patchValue({ label: 'Ver catálogo', link: '/catalogo' });
  expect(component.formProblem()).toBeNull();
});

it('shows the square image in the phone preview and removes it on save', () => {
  const withMobile = banner(1, { mobileImageUrl: 'https://blob/home-banners/1/m-mobile.webp', mobileImageWidth: 1080, mobileImageHeight: 1080 });
  const { component, service } = setup([withMobile, banner(3)]);

  component.select(component.banners()[0]);
  expect(component.draftSlide()?.mobileImage?.url).toBe('https://blob/home-banners/1/m-mobile.webp');

  component.dropMobileImage();
  expect(component.editorMobileImage()).toBeNull();
  expect(component.draftSlide()?.mobileImage).toBeUndefined();

  service.update.mockReturnValueOnce(of(withMobile));
  service.deleteMobileImage.mockReturnValueOnce(of(banner(1)));
  component.save();

  expect(service.deleteMobileImage).toHaveBeenCalledWith(1);
  expect(service.uploadMobileImage).not.toHaveBeenCalled();
});

it('warns when other banners have a phone image and this one does not', () => {
  const withMobile = banner(1, { mobileImageUrl: 'https://blob/home-banners/1/m-mobile.webp', mobileImageWidth: 1080, mobileImageHeight: 1080 });
  const { component } = setup([withMobile, banner(3)]);

  component.select(component.banners()[1]);
  expect(component.mobileImageMissing()).toBe(true);

  component.select(component.banners()[0]);
  expect(component.mobileImageMissing()).toBe(false);
});

it('saves the new order and restores it if the API fails', () => {
  const { component, service } = setup();
  const reordered = [banner(3), banner(1), banner(2, { isActive: false, isVisibleToday: false })];
  service.reorder.mockReturnValueOnce(of(reordered));

  component.move(2, 0);
  expect(service.reorder).toHaveBeenCalledWith([3, 1, 2]);
  expect(component.banners().map(item => item.id)).toEqual([3, 1, 2]);

  service.reorder.mockReturnValueOnce(throwError(() => new Error('down')));
  component.move(0, 1);
  expect(component.banners().map(item => item.id)).toEqual([3, 1, 2]);
});

it('includes the phone version by default and asks before removing it', () => {
  const { component, fixture } = setup();
  const confirmation = fixture.debugElement.injector.get(ConfirmationService);
  const confirm = vi.spyOn(confirmation, 'confirm');

  component.openPrompt();
  expect(component.promptForm.controls.includeMobile.value).toBe(true);
  expect(component.prompt()).toContain('IMAGEN 2: CUADRADA');

  // Al desmarcar, sigue incluida hasta que se confirme.
  component.promptForm.controls.includeMobile.setValue(false);
  component.onIncludeMobileChange(false);
  expect(component.promptForm.controls.includeMobile.value).toBe(true);
  expect(confirm.mock.calls[0][0].message).toBe('Se quitará del prompt la parte de la versión para celular. ¿Desea continuar?');

  confirm.mock.calls[0][0].accept?.();
  expect(component.promptForm.controls.includeMobile.value).toBe(false);
  expect(component.prompt()).not.toContain('IMAGEN 2');

  // Desde la sección de celular vuelve a incluirla.
  component.openPrompt(true);
  expect(component.promptForm.controls.includeMobile.value).toBe(true);
});

it('prefills the AI prompt with the banner texts', () => {
  const { component } = setup();

  component.select(component.banners()[0]);
  component.form.controls.linkMode.setValue('zones');
  component.addHotspot();
  component.hotspots.at(0).patchValue({ label: 'Ver regalos', link: '/catalogo' });
  component.openPrompt();

  expect(component.promptOpen()).toBe(true);
  expect(component.prompt()).toContain('Titular: "Título 1"');
  expect(component.prompt()).toContain('"Ver regalos"');
});

it('allows two phone links, left half first, and sends both', () => {
  const { component, root, fixture } = setup();

  component.select(component.banners()[0]);
  component.addMobileCta();
  component.addMobileCta();
  component.addMobileCta();
  expect(component.mobileCtas.length).toBe(2);
  expect(component.mobileCtaName(0)).toBe('Enlace de la mitad izquierda');
  expect(component.mobileCtaName(1)).toBe('Enlace de la mitad derecha');

  component.mobileCtas.at(0).patchValue({ label: 'Ver catálogo digital', link: '/catalogo' });
  component.mobileCtas.at(1).patchValue({ label: 'Ver catálogo tradicional', link: '/catalogos' });
  fixture.detectChanges();
  expect(root.textContent).toContain('el primero es la mitad izquierda y el segundo la mitad derecha');
  expect(component.draftSlide()?.mobileCtas?.map(cta => cta.link)).toEqual(['/catalogo', '/catalogos']);
});

it('copies both drawn buttons to the phone links', () => {
  const { component } = setup();

  component.select(component.banners()[0]);
  component.form.controls.linkMode.setValue('zones');
  component.addHotspot();
  component.addHotspot();
  component.hotspots.at(0).patchValue({ label: 'Ver catálogo digital', link: '/catalogo' });
  component.hotspots.at(1).patchValue({ label: 'Ver catálogo tradicional', link: '/catalogos' });
  component.copyLinksToMobile();

  expect(component.mobileCtas.getRawValue().map(cta => cta.link)).toEqual(['/catalogo', '/catalogos']);
});
