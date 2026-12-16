import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  output,
  resource,
  signal,
  untracked,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { problemMessage } from '../../core/auth/auth.models';
import { BookingQuote, BookingService } from '../../core/booking/booking.service';
import { formatMoney } from '../../core/format/format';
import { GrowthService } from '../../core/growth/growth.service';

/** What the client wants to use; `quote` is null while the server is working out the price. */
export interface AppliedCredits {
  readonly useLoyaltyReward: boolean;
  readonly giftCardCode: string | null;
  readonly quote: BookingQuote | null;
}

/**
 * The loyalty reward and the gift card a client can use on the booking she is making. The price always comes from the server:
 * this only collects the choice. A refused choice is undone, with the reason.
 */
@Component({
  selector: 'app-booking-credits',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule],
  styles: `
    :host,
    fieldset {
      display: grid;
      gap: 0.6rem;
    }
    fieldset {
      min-width: 0;
      margin: 0;
      padding: 0;
      border: 0;
    }
    legend {
      margin-bottom: 0.5rem;
      font-weight: 700;
    }
    .option {
      display: flex;
      align-items: center;
      gap: 0.75rem;
      min-height: 2.75rem;
      cursor: pointer;
    }
    .option input {
      flex: none;
      width: 1.25rem;
      height: 1.25rem;
      accent-color: var(--kb-primary-600);
    }
    small {
      display: block;
      color: var(--kb-ink-muted);
    }
    .code {
      display: flex;
      flex-wrap: wrap;
      align-items: end;
      gap: 0.5rem;
    }
    .code label {
      display: grid;
      gap: 0.25rem;
      font-size: var(--fs-sm);
      font-weight: 600;
    }
    .code input {
      min-height: 2.75rem;
      padding: 0.5rem 0.75rem;
      border: 1.5px solid var(--kb-border);
      border-radius: var(--radius-md);
      background: var(--kb-card);
      color: var(--kb-ink);
      font: inherit;
    }
    dl {
      display: grid;
      grid-template-columns: 1fr auto;
      gap: 0.25rem 1rem;
      margin: 0;
      padding: 0.75rem 1rem;
      border-radius: var(--radius-md);
      background: var(--kb-primary-50);
    }
    dd {
      margin: 0;
      text-align: right;
    }
    .due {
      font-weight: 700;
    }
  `,
  template: `
    <fieldset>
      <legend>Récompense et carte cadeau</legend>
      @if (reward(); as r) {
        <label class="option">
          <input type="checkbox" [checked]="useReward()" (change)="toggleReward()" />
          <span>
            Utiliser ma récompense fidélité ({{ money(r.rewardAmount!) }} de remise)
            <small>{{ r.rewardThreshold }} points sur vos {{ r.points }}</small>
          </span>
        </label>
      }
      @for (card of cards(); track card.id) {
        <label class="option">
          <input
            type="checkbox"
            [checked]="cardCode() === card.code"
            (change)="chooseCard(cardCode() === card.code ? null : card.code)"
          />
          <span>
            Utiliser ma carte cadeau {{ card.code }}
            <small>Solde : {{ money(card.balance) }}</small>
          </span>
        </label>
      }
      @if (typedApplied()) {
        <p>
          Carte {{ cardCode() }} utilisée.
          <button type="button" class="btn btn-ghost btn-sm" (click)="chooseCard(null)">
            Retirer
          </button>
        </p>
      } @else {
        <div class="code">
          <label>
            Code d’une carte cadeau de ce salon
            <input
              name="giftCode"
              autocomplete="off"
              maxlength="14"
              placeholder="KB-XXXX-XXXX"
              [(ngModel)]="typed"
              (keydown.enter)="$event.preventDefault(); applyTyped()"
            />
          </label>
          <button
            type="button"
            class="btn btn-light btn-sm"
            [disabled]="typed().trim().length < 8 || pending()"
            (click)="applyTyped()"
          >
            Appliquer
          </button>
        </div>
      }
    </fieldset>

    @if (error()) {
      <p class="form-error" role="alert">{{ error() }}</p>
    }
    <div aria-live="polite">
      @if (pending()) {
        <p class="hint">Calcul du prix…</p>
      }
      @if (quote(); as q) {
        <dl>
          <dt>Prix des prestations</dt>
          <dd>{{ money(q.total) }}</dd>
          @if (q.loyaltyDiscount > 0) {
            <dt>Récompense fidélité</dt>
            <dd>−{{ money(q.loyaltyDiscount) }}</dd>
          }
          @if (q.giftCardAmount > 0) {
            <dt>Payé par carte cadeau</dt>
            <dd>−{{ money(q.giftCardAmount) }}</dd>
          }
          <dt class="due">Reste à payer</dt>
          <dd class="due">{{ money(q.amountDue) }}</dd>
        </dl>
        <p class="hint">
          Si le rendez-vous est annulé, refusé ou expire, vos points et le montant de la carte vous
          sont rendus.
        </p>
      }
    </div>
  `,
})
export class BookingCredits {
  readonly establishmentId = input.required<string>();
  readonly serviceIds = input.required<readonly string[]>();
  readonly changed = output<AppliedCredits | null>();

  private readonly booking = inject(BookingService);
  private readonly growth = inject(GrowthService);
  private readonly loyalty = resource({ loader: () => this.growth.myLoyalty() });
  private readonly giftCards = resource({ loader: () => this.growth.myGiftCards() });

  protected readonly useReward = signal(false);
  protected readonly cardCode = signal<string | null>(null);
  protected readonly typed = signal('');
  protected readonly quote = signal<BookingQuote | null>(null);
  protected readonly pending = signal(false);
  protected readonly error = signal('');
  /** Only the latest request counts: the choice may change while the server answers. */
  private request = 0;

  protected readonly reward = computed(() => {
    const all = this.loyalty.hasValue() ? this.loyalty.value() : [];
    const card = all.find((c) => c.establishmentId === this.establishmentId());
    return card?.programActive && card.rewardsAvailable > 0 && card.rewardAmount ? card : null;
  });
  protected readonly cards = computed(() =>
    (this.giftCards.hasValue() ? this.giftCards.value() : []).filter(
      (c) => c.establishmentId === this.establishmentId() && c.status === 'Active' && c.balance > 0,
    ),
  );
  protected readonly typedApplied = computed(() => {
    const code = this.cardCode();
    return code !== null && !this.cards().some((c) => c.code === code);
  });

  constructor() {
    // Other services, other price: ask again when something is in use.
    effect(() => {
      this.serviceIds();
      untracked(() => void this.refresh());
    });
  }

  /** Forgets the choice, e.g. when the booking answered that the card or the points were used meanwhile. */
  reset(): void {
    this.loyalty.reload();
    this.giftCards.reload();
    this.clear();
  }

  protected toggleReward(): void {
    this.useReward.update((used) => !used);
    void this.refresh();
  }

  protected chooseCard(code: string | null): void {
    this.cardCode.set(code);
    void this.refresh();
  }

  protected applyTyped(): void {
    const code = this.typed().trim();
    if (code.length >= 8) {
      this.typed.set('');
      this.chooseCard(code.toUpperCase());
    }
  }

  protected money(amount: number): string {
    return formatMoney(amount);
  }

  private clear(): void {
    this.request++;
    this.useReward.set(false);
    this.cardCode.set(null);
    this.quote.set(null);
    this.pending.set(false);
    this.changed.emit(null);
  }

  private async refresh(): Promise<void> {
    const useLoyaltyReward = this.useReward();
    const giftCardCode = this.cardCode();
    this.error.set('');
    if (!useLoyaltyReward && !giftCardCode) {
      this.clear();
      return;
    }

    const current = ++this.request;
    this.quote.set(null);
    this.pending.set(true);
    this.changed.emit({ useLoyaltyReward, giftCardCode, quote: null });
    try {
      const quote = await this.booking.quote({
        establishmentId: this.establishmentId(),
        serviceIds: [...this.serviceIds()],
        useLoyaltyReward,
        giftCardCode,
      });
      if (current === this.request) {
        this.quote.set(quote);
        this.pending.set(false);
        this.changed.emit({ useLoyaltyReward, giftCardCode, quote });
      }
    } catch (error) {
      if (current === this.request) {
        this.clear();
        this.error.set(problemMessage(error));
      }
    }
  }
}
