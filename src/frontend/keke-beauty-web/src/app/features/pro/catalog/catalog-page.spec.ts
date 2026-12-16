import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { PartnerServiceItem } from '../../../core/partner/partner.service';
import { CatalogPage } from './catalog-page';

const BASE = '/api/v1/pro/establishments/e1';

function service(id: string, name: string, price: number, minutes: number): PartnerServiceItem {
  return {
    id,
    groupId: null,
    categoryId: 'c1',
    name,
    description: null,
    price,
    priceType: 'Fixed',
    currencyCode: 'XOF',
    durationMinutes: minutes,
    isBookable: true,
    isVisible: true,
    promoPercent: 0,
    effectivePrice: price,
  };
}

const PACK: PartnerServiceItem = {
  ...service('p1', 'Forfait existant', 9000, 70),
  package: {
    parts: [
      { id: 's1', name: 'Coupe' },
      { id: 's2', name: 'Manucure' },
    ],
    separatePrice: 15000,
  },
};

describe('CatalogPage packages', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<CatalogPage>;
  const page = () => fixture.nativeElement as HTMLElement;
  const picker = () => page().querySelector('app-package-picker')!;
  const submit = () => page().querySelector<HTMLButtonElement>('button.btn-primary[type=submit]')!;
  const type = (id: string, value: string) => {
    const field = page().querySelector<HTMLInputElement>(id)!;
    field.value = value;
    field.dispatchEvent(new Event('input'));
  };
  const tick = (name: string) => {
    const label = Array.from(picker().querySelectorAll('label')).find((l) =>
      l.textContent?.includes(name),
    )!;
    label.querySelector('input')!.click();
    fixture.detectChanges();
  };

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(CatalogPage);
    fixture.componentRef.setInput('id', 'e1');
    fixture.detectChanges();
    http.match('/api/v1/categories').forEach((r) => r.flush([{ id: 'c1', name: 'Coiffure' }]));
    (await vi.waitFor(() => http.expectOne(BASE))).flush({
      id: 'e1',
      name: 'Salon Awa',
      isEditable: true,
      groups: [],
      categoryIds: ['c1'],
      maxServices: null,
      services: [service('s1', 'Coupe', 10000, 60), service('s2', 'Manucure', 5000, 30), PACK],
    });
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(picker()).not.toBeNull();
    });
  });

  it('builds a package: duration added up, saving shown, content sent', async () => {
    expect(picker().textContent).not.toContain('Forfait existant');

    tick('Coupe');
    expect(picker().textContent).toContain('Ajoutez au moins une autre prestation.');
    expect(submit().disabled).toBe(true);

    tick('Manucure');
    expect(page().querySelector<HTMLInputElement>('#svc-duration')!.value).toBe('90');
    type('#svc-name', 'Forfait Beauté');
    type('#svc-price', '12000');
    fixture.detectChanges();
    expect(picker().textContent).toMatch(/économisent 3\s000/);

    submit().click();
    const request = await vi.waitFor(() => http.expectOne(`${BASE}/services`));
    expect(request.request.body).toMatchObject({
      name: 'Forfait Beauté',
      price: 12000,
      priceType: 'Fixed',
      durationMinutes: 90,
      componentIds: ['s1', 's2'],
    });
  });

  it('opens an existing package with its content and its own duration', () => {
    page().querySelector<HTMLButtonElement>('[aria-label="Modifier Forfait existant"]')!.click();
    fixture.detectChanges();

    expect(page().textContent).toContain('Modifier le forfait');
    expect(picker().querySelectorAll('input:checked')).toHaveLength(2);
    expect(page().querySelector<HTMLInputElement>('#svc-duration')!.value).toBe('70');
  });
});
