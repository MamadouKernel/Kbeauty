import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { AuthService } from '../../core/auth/auth.service';
import type { Appointment } from '../../core/booking/booking.service';
import { MyHome } from './my-home';

const base: Appointment = {
  id: 'a1',
  establishmentId: 'e1',
  establishmentName: 'Salon Un',
  establishmentSlug: 'salon-un',
  resourceName: 'Principal',
  startsAt: '2030-10-14T10:00:00Z',
  endsAt: '2030-10-14T11:00:00Z',
  status: 'Confirmed',
  totalPrice: 10000,
  currencyCode: 'XOF',
  clientNote: null,
  rejectionReason: null,
  proposedStartsAt: null,
  proposedEndsAt: null,
  expiresAt: null,
  canCancel: true,
  lines: [{ name: 'Coupe longue', price: 10000, durationMinutes: 60 }],
  createdAt: '2030-10-11T10:00:00Z',
  tipAmount: 0,
  canTip: false,
  lateCancelFee: 0,
  canReschedule: false,
  canSignalLate: false,
  loyaltyDiscount: 0,
  giftCardAmount: 0,
  amountDue: 10000,
};

describe('MyHome', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: signal({ firstName: 'Awa' }) } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  async function open(appointments: Appointment[]) {
    const fixture = TestBed.createComponent(MyHome);
    fixture.detectChanges();
    (await vi.waitFor(() => http.expectOne('/api/v1/me/appointments'))).flush(appointments);
    (await vi.waitFor(() => http.expectOne('/api/v1/me/loyalty'))).flush([]);
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect((fixture.nativeElement as HTMLElement).textContent).not.toContain('Chargement');
    });
    return fixture.nativeElement as HTMLElement;
  }

  it('greets the client by first name and shows the next visit', async () => {
    const page = await open([base]);

    expect(page.textContent).toContain('Awa');
    expect(page.textContent).toContain('Prochain rendez-vous');
    expect(page.textContent).toContain('Salon Un');
  });

  it('puts a proposed new slot first, as an action to answer', async () => {
    const page = await open([
      {
        ...base,
        status: 'RescheduleProposed',
        proposedStartsAt: '2030-10-20T09:00:00Z',
      },
    ]);

    expect(page.querySelector('[aria-label="Action requise"]')).not.toBeNull();
    expect(page.textContent).toContain("L'établissement vous propose");
  });

  it('offers to discover salons when nothing is planned', async () => {
    const page = await open([]);

    expect(page.querySelector('[aria-label="Action requise"]')).toBeNull();
    expect(page.textContent).toContain("Rien de prévu pour l'instant");
    expect(page.textContent).toContain('Trouver un établissement');
  });
});
