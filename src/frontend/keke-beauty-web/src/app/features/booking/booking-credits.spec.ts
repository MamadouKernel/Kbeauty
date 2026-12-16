import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AppliedCredits, BookingCredits } from './booking-credits';

const QUOTE = {
  total: 10000,
  loyaltyDiscount: 3000,
  giftCardAmount: 0,
  amountDue: 7000,
  currencyCode: 'XOF',
};

describe('BookingCredits', () => {
  async function render(rewardAmount: number | null) {
    TestBed.configureTestingModule({
      imports: [BookingCredits],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(BookingCredits);
    const changes: (AppliedCredits | null)[] = [];
    fixture.componentInstance.changed.subscribe((c) => changes.push(c));
    fixture.componentRef.setInput('establishmentId', 'salon');
    fixture.componentRef.setInput('serviceIds', ['a']);
    fixture.detectChanges();
    const card = {
      establishmentId: 'salon',
      programActive: true,
      points: 120,
      rewardThreshold: 100,
      rewardsAvailable: 1,
      rewardAmount,
    };
    (await vi.waitFor(() => http.expectOne('/api/v1/me/loyalty'))).flush([card]);
    (await vi.waitFor(() => http.expectOne('/api/v1/me/gift-cards'))).flush([]);
    const element = fixture.nativeElement as HTMLElement;
    const settle = (check: () => void) =>
      vi.waitFor(() => {
        fixture.detectChanges();
        check();
      });
    return { http, element, changes, settle };
  }

  it('asks the server for the price before handing the reward to the booking', async () => {
    const { http, element, changes, settle } = await render(3000);
    await settle(() => expect(element.querySelector('input[type=checkbox]')).not.toBeNull());

    element.querySelector<HTMLInputElement>('input[type=checkbox]')!.click();
    expect(changes.at(-1)).toEqual({ useLoyaltyReward: true, giftCardCode: null, quote: null });

    const request = http.expectOne('/api/v1/appointments/quote');
    expect(request.request.body.useLoyaltyReward).toBe(true);
    request.flush(QUOTE);
    await settle(() => expect(element.textContent).toContain('Reste à payer'));
    expect(changes.at(-1)?.quote?.amountDue).toBe(7000);
  });

  it('undoes a refused gift card and says why', async () => {
    const { http, element, changes, settle } = await render(null);
    // A reward without a value in francs is only granted at the counter.
    await settle(() => expect(element.querySelector('input[type=checkbox]')).toBeNull());

    const code = element.querySelector<HTMLInputElement>('input[name=giftCode]')!;
    code.value = 'kb-2222-2222';
    code.dispatchEvent(new Event('input'));
    await settle(() => expect(element.querySelector('button')!.disabled).toBe(false));
    element.querySelector('button')!.click();
    http
      .expectOne('/api/v1/appointments/quote')
      .flush(
        { title: 'Carte cadeau introuvable.', code: 'gift_card.not_found' },
        { status: 404, statusText: 'Not Found' },
      );
    await settle(() =>
      expect(element.querySelector('[role=alert]')?.textContent).toContain('introuvable'),
    );
    expect(changes.at(-1)).toBeNull();
  });
});
