import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { AppSettings, PayoutSettings } from '../../../core/admin/admin-api.service';
import { AuthService } from '../../../core/auth/auth.service';
import { GeneralTab } from './general-tab';

const GENERAL: AppSettings = {
  graceDays: 7,
  sessionIdleMinutes: 60,
  kycRetentionDays: 365,
  reminderFirstHours: 24,
  reminderSecondHours: 2,
  smsEnabled: false,
  whatsAppEnabled: false,
  pushEnabled: false,
  emailEnabled: true,
  appointmentPaymentsEnabled: false,
  platformFeePercent: 0,
  reengagementDays: 30,
};

const PAYOUTS: PayoutSettings = {
  runHour: 9,
  minimumAmount: 5000,
  retentionHours: 48,
  operationsEmail: 'ops@example.com',
  enabled: true,
  approvalThreshold: 500000,
  collaboratorApprovalThreshold: 500000,
};

describe('GeneralTab payout block', () => {
  let http: HttpTestingController;

  function create(roles: readonly string[]) {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        {
          provide: AuthService,
          useValue: { user: signal({ roles }) },
        },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(GeneralTab);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    return { fixture, root };
  }

  async function loadGeneral(fixture: { detectChanges: () => void }) {
    (await vi.waitFor(() => http.expectOne('/api/v1/admin/settings'))).flush(GENERAL);
    await vi.waitFor(() => fixture.detectChanges());
  }

  afterEach(() => vi.unstubAllGlobals());

  it('is hidden from an Admin, who never requests the payout parameters', async () => {
    const { fixture, root } = create(['Admin']);
    await loadGeneral(fixture);

    expect(root.querySelector('#payouts-title')).toBeNull();
    http.expectNone('/api/v1/admin/settings/payouts');
  });

  it('is shown to the SuperAdmin with the five values loaded', async () => {
    const { fixture, root } = create(['SuperAdmin']);
    await loadGeneral(fixture);

    (await vi.waitFor(() => http.expectOne('/api/v1/admin/settings/payouts'))).flush(PAYOUTS);
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(root.querySelector('#payouts-title')?.textContent).toContain(
        'Versements automatiques',
      );
      expect(root.querySelector<HTMLInputElement>('input[name="payoutRunHour"]')?.value).toBe('9');
      expect(root.querySelector<HTMLInputElement>('input[name="payoutMinimum"]')?.value).toBe(
        '5000',
      );
      expect(root.querySelector<HTMLInputElement>('input[name="payoutRetention"]')?.value).toBe(
        '48',
      );
      expect(root.querySelector<HTMLInputElement>('input[name="payoutEmail"]')?.value).toBe(
        'ops@example.com',
      );
      expect(root.querySelector<HTMLInputElement>('input[name="payoutReason"]')).not.toBeNull();
    });
  });
});
