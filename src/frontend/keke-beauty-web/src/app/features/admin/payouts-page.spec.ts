import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { ManualPayoutPreview, ManualPayoutRun } from '../../core/admin/admin-api.service';
import { AuthService } from '../../core/auth/auth.service';
import { PayoutsPage } from './payouts-page';

const HELD_RUN: ManualPayoutRun = {
  paid: [],
  total: 0,
  held: [
    {
      establishmentId: 'e1',
      establishmentName: 'Salon Awa',
      amount: 3000,
      rule: 'retention_window',
      reason: 'Rendez-vous terminé il y a moins de 48 h : versement après le délai de sécurité.',
    },
  ],
};

const PREVIEW: ManualPayoutPreview = {
  lines: [
    {
      establishmentId: 'e2',
      establishmentName: 'Salon Mariam',
      amount: 12000,
      overridden: ['retention_window'],
    },
  ],
  held: [
    {
      establishmentId: 'e3',
      establishmentName: 'Salon Fatou',
      amount: 2500,
      rule: 'open_dispute',
      reason: 'Litige ouvert sur le rendez-vous : jamais versé tant qu’il n’est pas clos.',
    },
  ],
  total: 12000,
};

describe('PayoutsPage', () => {
  let http: HttpTestingController;

  function create(roles: readonly string[]) {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AuthService, useValue: { user: signal({ roles }) } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(PayoutsPage);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    return { fixture, root };
  }

  /** Answers the three lists the page loads on start, so that the tests only see their own requests. */
  async function loadLists(fixture: { detectChanges: () => void }) {
    for (const url of [
      '/api/v1/admin/payouts',
      '/api/v1/admin/refunds',
      '/api/v1/admin/collaborator-payouts',
    ]) {
      (await vi.waitFor(() => http.expectOne(url))).flush([]);
    }
    await vi.waitFor(() => fixture.detectChanges());
  }

  function button(root: HTMLElement, label: string): HTMLButtonElement {
    const found = [...root.querySelectorAll<HTMLButtonElement>('button')].find(
      (b) => b.textContent?.trim() === label,
    );
    if (!found) {
      throw new Error(`Bouton introuvable : ${label}`);
    }
    return found;
  }

  beforeEach(() => {
    vi.spyOn(window, 'confirm').mockReturnValue(true);
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('shows the SuperAdmin the force option', async () => {
    const { fixture, root } = create(['SuperAdmin']);
    await loadLists(fixture);

    expect(button(root, 'Forcer le versement')).toBeTruthy();
  });

  it('hides the force option from an Admin and from the other roles', async () => {
    const { fixture, root } = create(['Admin']);
    await loadLists(fixture);

    expect(
      [...root.querySelectorAll('button')].some((b) => b.textContent?.includes('Forcer')),
    ).toBe(false);
    expect(button(root, 'Lancer les reversements dus')).toBeTruthy();
  });

  it('lists the held items of a normal run with the reason for each', async () => {
    const { fixture, root } = create(['Admin']);
    await loadLists(fixture);

    button(root, 'Lancer les reversements dus').click();
    (await vi.waitFor(() => http.expectOne('/api/v1/admin/payouts/run'))).flush(HELD_RUN);
    await vi.waitFor(() => {
      fixture.detectChanges();
      const text = root.textContent ?? '';
      expect(text).toContain('Aucun reversement effectué.');
      expect(text).toContain('Salon Awa');
      expect(text).toContain('délai de sécurité');
    });
  });

  it('asks for a reason, shows the exact amount and the rule overridden, then sends force with the reason', async () => {
    const { fixture, root } = create(['SuperAdmin']);
    await loadLists(fixture);

    button(root, 'Forcer le versement').click();
    fixture.detectChanges();
    const textarea = root.querySelector<HTMLTextAreaElement>('textarea[name="reason"]');
    expect(textarea).not.toBeNull();
    textarea!.value = 'Client en attente';
    textarea!.dispatchEvent(new Event('input'));
    root.querySelector('form')!.dispatchEvent(new Event('submit'));

    const preview = await vi.waitFor(() =>
      http.expectOne((r) => r.url === '/api/v1/admin/payouts/run/preview'),
    );
    expect(preview.request.params.get('force')).toBe('true');
    expect(preview.request.params.get('reason')).toBe('Client en attente');
    preview.flush(PREVIEW);

    await vi.waitFor(() => {
      fixture.detectChanges();
      const text = root.textContent ?? '';
      expect(text).toContain('Montant exact');
      expect(text).toContain('Salon Mariam');
      expect(text).toContain('délai de sécurité après le rendez-vous');
      expect(text).toContain('Salon Fatou');
    });

    button(root, 'Confirmer le versement forcé').click();
    const run = await vi.waitFor(() => http.expectOne('/api/v1/admin/payouts/run'));
    expect(run.request.body).toEqual({ force: true, reason: 'Client en attente' });
    run.flush({ paid: [], held: [], total: 0 });
  });
});
