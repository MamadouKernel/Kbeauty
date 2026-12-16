import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { AdminReview } from '../../core/admin/admin-api.service';
import { ReviewsPage } from './reviews-page';

const REVIEW: AdminReview = {
  id: 'r1',
  establishmentId: 'e1',
  establishmentName: 'Salon Awa',
  establishmentSlug: 'salon-awa',
  rating: 1,
  comment: 'Propos à modérer',
  authorName: 'Aya T.',
  createdAt: '2026-12-01T10:00:00Z',
  replyText: null,
  status: 'Published',
  hiddenReason: null,
  photos: [],
};

describe('ReviewsPage', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<ReviewsPage>;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
  });

  const text = () => (fixture.nativeElement as HTMLElement).textContent ?? '';
  const button = (label: string) =>
    Array.from((fixture.nativeElement as HTMLElement).querySelectorAll('button')).find((b) =>
      b.textContent?.includes(label),
    )!;
  const shows = (expected: string) =>
    vi.waitFor(() => {
      fixture.detectChanges();
      expect(text()).toContain(expected);
    });
  async function answer(review: AdminReview): Promise<void> {
    const request = await vi.waitFor(() => {
      fixture.detectChanges();
      return http.expectOne((r) => r.url === '/api/v1/admin/reviews');
    });
    request.flush({ items: [review], total: 1, page: 1, pageSize: 20 });
  }

  it('hides a review with a reason, then puts it back online', async () => {
    fixture = TestBed.createComponent(ReviewsPage);
    await answer(REVIEW);
    await shows('Propos à modérer');

    button('Masquer…').click();
    fixture.detectChanges();
    button('Masquer l’avis').click();
    await shows("Indiquez un motif d'au moins 3 caractères.");
    http.expectNone('/api/v1/admin/reviews/r1/hide');

    const reason = (fixture.nativeElement as HTMLElement).querySelector('textarea')!;
    reason.value = 'Injures';
    reason.dispatchEvent(new Event('input'));
    button('Masquer l’avis').click();
    const hide = await vi.waitFor(() => http.expectOne('/api/v1/admin/reviews/r1/hide'));
    expect(hide.request.body).toEqual({ reason: 'Injures' });
    hide.flush(null);
    await answer({ ...REVIEW, status: 'Hidden', hiddenReason: 'Injures' });
    await shows('Avis masqué.');
    await shows('Motif : Injures');

    button('Remettre en ligne').click();
    (await vi.waitFor(() => http.expectOne('/api/v1/admin/reviews/r1/restore'))).flush(null);
    await answer(REVIEW);
    await shows('Avis remis en ligne.');
  });
});
