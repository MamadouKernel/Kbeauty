import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { niceMax, tickIndexes } from './scale';
import { AdminTrendsSection } from './trends-section';

const point = (start: string, bookings: number) => ({
  start,
  bookings,
  completedVolume: bookings * 10000,
  newUsers: 0,
  subscriptionRevenue: 0,
});

describe('scale', () => {
  it.each([
    [0, 2],
    [3, 4],
    [10, 10],
    [11, 20],
    [47, 60],
    [125000, 200000],
  ])('rounds the top of the axis of %d to %d', (max, top) => {
    expect(niceMax(max)).toBe(top);
  });

  it('always labels the current period', () => {
    expect(tickIndexes(12, 4)).toEqual([3, 7, 11]);
    expect(tickIndexes(30, 4)).toEqual([9, 19, 29]);
  });
});

describe('AdminTrendsSection', () => {
  let http: HttpTestingController;
  let fixture: ComponentFixture<AdminTrendsSection>;
  const host = () => fixture.nativeElement as HTMLElement;
  const answer = async (period: string, points: ReturnType<typeof point>[]) => {
    const request = await vi.waitFor(() => {
      fixture.detectChanges();
      return http.expectOne(`/api/v1/admin/dashboard/trends?period=${period}`);
    });
    request.flush({ period, currencyCode: 'XOF', points });
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(host().querySelectorAll('tbody tr')).toHaveLength(points.length);
    });
  };

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(AdminTrendsSection);
    await answer('months', [
      point('2026-10-01', 4),
      point('2026-11-01', 8),
      point('2026-12-01', 2),
    ]);
  });

  it('draws one curve per measure and reads it with the arrow keys', () => {
    const charts = host().querySelectorAll('app-trend-chart');
    expect(charts).toHaveLength(4);
    expect(charts[0].querySelector('.total')!.textContent).toBe('14');
    expect(charts[0].querySelector('.line')!.getAttribute('d')).toBe('M0,50L50,0L100,75');

    const plot = charts[0].querySelector<HTMLElement>('[role=slider]')!;
    expect(plot.getAttribute('aria-valuetext')).toBe('décembre 2026 (en cours) : 2');
    plot.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowLeft' }));
    fixture.detectChanges();
    expect(plot.getAttribute('aria-valuetext')).toBe('novembre 2026 : 8');
  });

  it('keeps the curves in place while another period loads', async () => {
    const days = Array.from(host().querySelectorAll('button')).find((b) =>
      b.textContent?.includes('30 jours'),
    )!;
    days.click();
    fixture.detectChanges();
    expect(host().querySelectorAll('app-trend-chart')).toHaveLength(4);

    await answer('days', [point('2026-12-15', 1), point('2026-12-16', 0)]);
    expect(host().querySelector('tbody th')!.textContent).toBe('16 décembre');
  });
});
