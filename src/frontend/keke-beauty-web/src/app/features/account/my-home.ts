import { ChangeDetectionStrategy, Component, computed, inject, resource } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import {
  APPOINTMENT_STATUS,
  Appointment,
  BookingService,
  formatInZone,
  rebookQueryParams,
} from '../../core/booking/booking.service';
import { formatMoney } from '../../core/format/format';
import { GrowthService } from '../../core/growth/growth.service';

/** Establishments are in Côte d'Ivoire; appointments carry instants, shown on the local wall clock. */
const ZONE = 'Africa/Abidjan';
const ACTIVE = new Set(['Pending', 'Confirmed', 'RescheduleProposed']);

/**
 * `/mon-espace` — the page a signed-in client lands on: what needs an answer, the next visit, the salon to book again,
 * the loyalty total and where to discover more. Blocks with nothing to show are left out.
 */
@Component({
  selector: 'app-my-home',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  styles: `
    .page {
      display: grid;
      gap: 2rem;
      max-width: 60rem;
      padding-block: clamp(1.5rem, 4vw, 3rem);
    }
    h1 em {
      font-family: var(--font-accent);
      font-style: italic;
      font-weight: 500;
      color: var(--kb-plum-500);
    }
    .hero {
      display: grid;
      gap: 0.5rem;
    }
    .block {
      display: grid;
      gap: 1rem;
    }
    .block > h2 {
      display: flex;
      align-items: center;
      gap: 0.6rem;
    }
    .block > h2::before {
      content: '';
      flex: none;
      width: 0.3rem;
      height: 1.25rem;
      border-radius: var(--radius-pill);
      background: var(--kb-plum-gradient);
    }
    .next {
      display: grid;
      gap: 0.5rem;
      padding: 1.35rem 1.5rem;
      border-radius: var(--radius-lg);
      background: linear-gradient(135deg, var(--kb-plum-600), var(--kb-plum-800));
      color: #fff;
      box-shadow: var(--shadow-luxe);
    }
    .next h3 {
      margin: 0;
      font-family: var(--font-accent);
      font-size: clamp(1.4rem, 3vw, 1.8rem);
      font-weight: 500;
    }
    .next .when {
      margin: 0;
      font-weight: 600;
      text-transform: capitalize;
    }
    .next .meta {
      margin: 0;
      color: rgb(255 255 255 / 85%);
    }
    .next .btn-light {
      justify-self: start;
      margin-top: 0.4rem;
      background: #fff;
      color: var(--kb-primary-700);
    }
    .action {
      display: grid;
      gap: 0.5rem;
      padding: 1rem 1.15rem;
      border: 1px solid var(--kb-warning);
      border-left-width: 4px;
      border-radius: var(--radius-lg);
      background: color-mix(in srgb, var(--kb-warning) 8%, var(--kb-card));
    }
    .action p {
      margin: 0;
    }
    .meta {
      margin: 0;
      color: var(--kb-ink-muted);
      font-size: var(--fs-sm);
    }
    .row {
      display: flex;
      flex-wrap: wrap;
      justify-content: space-between;
      align-items: center;
      gap: 0.5rem;
    }
    .tiles,
    .discover {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(14rem, 1fr));
      gap: 0.75rem;
    }
    .tile {
      display: grid;
      gap: 0.4rem;
      padding: 1rem 1.15rem;
      border: 1px solid var(--kb-border);
      border-radius: var(--radius-lg);
      background: var(--kb-card);
      box-shadow: var(--shadow-soft);
      color: inherit;
      text-decoration: none;
      transition:
        transform 180ms ease,
        box-shadow 180ms ease;
    }
    .tile:hover {
      transform: translateY(-2px);
      box-shadow: var(--shadow-lift);
    }
    .tile strong {
      font-family: var(--font-accent);
      font-size: clamp(1.5rem, 3vw, 1.9rem);
      font-weight: 600;
      color: var(--kb-primary-700);
    }
    .tile span {
      font-size: var(--fs-sm);
      color: var(--kb-ink-muted);
    }
    .rebook {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: 1rem;
      padding: 1.1rem 1.35rem;
      border: 1px solid var(--kb-primary-200);
      border-radius: var(--radius-lg);
      background: linear-gradient(135deg, var(--kb-primary-50), var(--kb-card));
      box-shadow: var(--shadow-soft);
    }
    .rebook__info {
      display: grid;
      gap: 0.2rem;
    }
    .rebook__eyebrow {
      margin: 0;
      font-size: var(--fs-xs);
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.06em;
      color: var(--kb-primary-700);
    }
    .empty {
      display: grid;
      justify-items: start;
      gap: 0.6rem;
      padding: clamp(1.25rem, 3vw, 1.75rem);
      border: 1px dashed var(--kb-plum-400);
      border-radius: var(--radius-lg);
      background: linear-gradient(135deg, var(--kb-primary-50), var(--kb-card));
    }
    .empty h3 {
      margin: 0;
      font-family: var(--font-accent);
      font-size: clamp(1.25rem, 2.5vw, 1.5rem);
      font-weight: 500;
    }
    .empty p {
      margin: 0;
      color: var(--kb-ink-muted);
    }
  `,
  template: `
    <div class="container page">
      <header class="hero">
        <p class="eyebrow">Mon espace</p>
        <h1>
          Bonjour <em>{{ firstName() }}</em>
        </h1>
        <p class="hint">{{ intro() }}</p>
      </header>

      @if (appointments.hasValue()) {
        @for (a of needsAnswer(); track a.id) {
          <aside class="action" aria-label="Action requise">
            <div class="row">
              <strong>{{ a.establishmentName }}</strong>
              <span class="badge" data-tone="wait">{{ label(a.status) }}</span>
            </div>
            <p>
              @if (a.status === 'RescheduleProposed' && a.proposedStartsAt) {
                L'établissement vous propose : <strong>{{ when(a.proposedStartsAt) }}</strong
                >.
              } @else {
                Un paiement attend votre validation pour ce rendez-vous.
              }
            </p>
            <div>
              <a class="btn btn-primary btn-sm" routerLink="/compte/rendez-vous">Répondre</a>
            </div>
          </aside>
        }

        <section class="block" aria-labelledby="next-title">
          <h2 id="next-title">Prochain rendez-vous</h2>
          @if (next(); as a) {
            <article class="next">
              <p class="when">{{ when(a.startsAt) }}</p>
              <h3>{{ a.establishmentName }}</h3>
              <p class="meta">{{ money(a.totalPrice, a.currencyCode) }}</p>
              <div>
                <a class="btn btn-light btn-sm" routerLink="/compte/rendez-vous">Voir le détail</a>
              </div>
            </article>
          } @else {
            <div class="empty">
              <h3>Rien de prévu pour l'instant</h3>
              <p>Trouvez un salon, un spa ou une onglerie et réservez en quelques clics.</p>
              <a class="btn btn-primary btn-sm" routerLink="/etablissements"
                >Trouver un établissement</a
              >
            </div>
          }
        </section>

        @if (lastSalon(); as fav) {
          <aside class="rebook" aria-label="Réserver à nouveau en 1 clic">
            <div class="rebook__info">
              <p class="rebook__eyebrow">Réservation express en 1 clic</p>
              <strong>Reprendre chez {{ fav.establishmentName }}</strong>
            </div>
            <a
              class="btn btn-primary btn-sm"
              [routerLink]="['/etablissements', fav.establishmentSlug, 'reserver']"
              [queryParams]="rebookParams(fav)"
            >
              Réserver à nouveau
            </a>
          </aside>
        }

        @if (loyaltyCount() > 0) {
          <section class="block" aria-labelledby="loyalty-title">
            <h2 id="loyalty-title">Ma fidélité</h2>
            <div class="tiles">
              <a class="tile" routerLink="/compte/fidelite">
                <strong>{{ totalPoints() }}</strong>
                <span>points cumulés chez {{ loyaltyCount() }} salon(s)</span>
              </a>
              <a class="tile" routerLink="/compte/fidelite">
                <strong>{{ rewardsReady() }}</strong>
                <span>récompense(s) prête(s) à utiliser</span>
              </a>
            </div>
          </section>
        }

        <section class="block" aria-labelledby="discover-title">
          <h2 id="discover-title">Découvrir</h2>
          <div class="discover">
            <a class="tile" routerLink="/etablissements">
              <strong>Établissements</strong>
              <span>Salons, spas et ongleries d'Abidjan</span>
            </a>
            <a class="tile" routerLink="/" fragment="categories">
              <strong>Catégories</strong>
              <span>Coiffure, massage, onglerie et plus</span>
            </a>
          </div>
        </section>
      } @else if (appointments.error()) {
        <p class="form-error" role="alert">
          Impossible de charger votre espace. Réessayez.
          <button type="button" class="btn btn-ghost btn-sm" (click)="appointments.reload()">
            Réessayer
          </button>
        </p>
      } @else {
        <p role="status">Chargement…</p>
      }
    </div>
  `,
})
export class MyHome {
  private readonly auth = inject(AuthService);
  private readonly booking = inject(BookingService);
  private readonly growth = inject(GrowthService);

  protected readonly firstName = computed(() => this.auth.user()?.firstName ?? '');

  protected readonly appointments = resource({ loader: () => this.booking.mine() });
  protected readonly loyalty = resource({ loader: () => this.growth.myLoyalty() });

  private readonly list = computed<Appointment[]>(() =>
    this.appointments.hasValue() ? this.appointments.value() : [],
  );

  /** Appointments still to come, the nearest first. */
  private readonly upcoming = computed(() =>
    this.list()
      .filter((a) => ACTIVE.has(a.status))
      .sort((a, b) => a.startsAt.localeCompare(b.startsAt)),
  );

  protected readonly next = computed(() => this.upcoming()[0] ?? null);

  /** Things waiting for an answer from the client: a proposed new slot, or a payment to validate. */
  protected readonly needsAnswer = computed(() =>
    this.list().filter(
      (a) => a.status === 'RescheduleProposed' || a.payment?.status === 'Awaiting',
    ),
  );

  /** The last visit that ended, offered for a one-click rebooking. */
  protected readonly lastSalon = computed(() => {
    const past = this.list().filter((a) => !ACTIVE.has(a.status));
    return past.find((a) => a.status === 'Completed') ?? past[0] ?? null;
  });

  protected readonly loyaltyCount = computed(() =>
    this.loyalty.hasValue() ? this.loyalty.value().length : 0,
  );
  protected readonly totalPoints = computed(() =>
    this.loyalty.hasValue() ? this.loyalty.value().reduce((sum, card) => sum + card.points, 0) : 0,
  );
  protected readonly rewardsReady = computed(() =>
    this.loyalty.hasValue()
      ? this.loyalty.value().reduce((sum, card) => sum + card.rewardsAvailable, 0)
      : 0,
  );

  /** One sentence that tells the client what matters today. */
  protected readonly intro = computed(() => {
    if (!this.appointments.hasValue()) {
      return 'Voici votre espace.';
    }
    if (this.needsAnswer().length > 0) {
      return 'Une action vous attend ci-dessous.';
    }
    if (this.next()) {
      return 'Voici votre prochain rendez-vous et vos raccourcis.';
    }
    return 'Aucun rendez-vous à venir pour le moment.';
  });

  protected rebookParams(a: Appointment): Record<string, string> {
    return rebookQueryParams(a);
  }

  protected label(status: string): string {
    return APPOINTMENT_STATUS[status]?.label ?? status;
  }

  protected when(instant: string): string {
    return formatInZone(instant, ZONE, {
      weekday: 'long',
      day: 'numeric',
      month: 'long',
      hour: '2-digit',
      minute: '2-digit',
    });
  }

  protected money(amount: number, currency: string): string {
    return formatMoney(amount, currency);
  }
}
