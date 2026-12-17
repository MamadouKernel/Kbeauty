import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  linkedSignal,
  resource,
  signal,
} from '@angular/core';
import {
  AdminApiService,
  type AdminTrends,
  type TrendPoint,
} from '../../../core/admin/admin-api.service';
import { formatMoney } from '../../../core/format/format';
import { TrendChart, TrendValue } from './trend-chart';

type Period = 'days' | 'months';

const PERIODS: readonly { id: Period; label: string }[] = [
  { id: 'days', label: '30 jours' },
  { id: 'months', label: '12 mois' },
];

const count = (value: number) => value.toLocaleString('fr-FR');
const money = (value: number) => formatMoney(value, 'XOF');

const MEASURES: readonly {
  name: string;
  read: (point: TrendPoint) => number;
  format: (value: number) => string;
}[] = [
  { name: 'Réservations reçues', read: (p) => p.bookings, format: count },
  { name: 'Volume des rendez-vous honorés', read: (p) => p.completedVolume, format: money },
  { name: 'Nouveaux comptes', read: (p) => p.newUsers, format: count },
  { name: 'Abonnements encaissés', read: (p) => p.subscriptionRevenue, format: money },
];

/** The curves of the admin dashboard: four measures over the last 30 days or 12 months, and the same figures in a table. */
@Component({
  selector: 'app-admin-trends',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TrendChart],
  styles: `
    :host {
      display: block;
      min-width: 0;
    }
    section {
      display: grid;
      grid-template-columns: minmax(0, 1fr); /* the table slides inside its frame */
      gap: 1rem;
    }
    .head {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: 0.75rem;
    }
    .periods {
      display: flex;
      gap: 0.5rem;
    }
    .charts {
      display: grid;
      gap: 1rem;
      grid-template-columns: repeat(auto-fit, minmax(min(100%, 28rem), 1fr));
      transition: opacity 160ms ease;
    }
    .loading {
      opacity: 0.5;
    }
    summary {
      width: fit-content;
      min-height: 2.75rem;
      align-content: center;
      font-weight: 600;
      color: var(--kb-primary-700);
      cursor: pointer;
    }
  `,
  template: `
    <section aria-labelledby="trends-title">
      <div class="head">
        <h2 id="trends-title">Évolution</h2>
        <div class="periods" role="group" aria-label="Période">
          @for (p of periods; track p.id) {
            <button
              type="button"
              class="btn btn-sm"
              [class.btn-primary]="period() === p.id"
              [class.btn-ghost]="period() !== p.id"
              [attr.aria-pressed]="period() === p.id"
              (click)="period.set(p.id)"
            >
              {{ p.label }}
            </button>
          }
        </div>
      </div>

      @if (trends.error()) {
        <p class="form-error" role="alert">Impossible de charger l’évolution.</p>
      } @else if (shown()) {
        <div class="charts" [class.loading]="trends.isLoading()">
          @for (c of charts(); track c.name) {
            <app-trend-chart [name]="c.name" [values]="c.values" [format]="c.format" />
          }
        </div>
        <details>
          <summary>Voir les chiffres</summary>
          <div class="table-scroll">
            <table class="admin-table">
              <caption class="visually-hidden">
                Évolution de la plateforme
              </caption>
              <thead>
                <tr>
                  <th scope="col">Période</th>
                  @for (c of charts(); track c.name) {
                    <th scope="col">{{ c.name }}</th>
                  }
                </tr>
              </thead>
              <tbody>
                @for (row of rows(); track row.label) {
                  <tr>
                    <th scope="row">{{ row.label }}</th>
                    @for (cell of row.cells; track $index) {
                      <td>{{ cell }}</td>
                    }
                  </tr>
                }
              </tbody>
            </table>
          </div>
        </details>
      } @else {
        <p role="status">Chargement…</p>
      }
    </section>
  `,
})
export class AdminTrendsSection {
  private readonly api = inject(AdminApiService);

  protected readonly periods = PERIODS;
  protected readonly period = signal<Period>('months');
  protected readonly trends = resource({
    params: () => this.period(),
    loader: ({ params }) => this.api.trends(params),
  });
  /** The previous curves stay in place while the next ones load. */
  protected readonly shown = linkedSignal<AdminTrends | undefined, AdminTrends | undefined>({
    source: () => (this.trends.hasValue() ? this.trends.value() : undefined),
    computation: (next, previous) => next ?? previous?.value,
  });

  protected readonly charts = computed(() => {
    const trends = this.shown();
    const label = labels(trends?.period === 'days');
    return MEASURES.map((m) => ({
      name: m.name,
      format: m.format,
      values: (trends?.points ?? []).map((p): TrendValue => ({ ...label(p), value: m.read(p) })),
    }));
  });

  /** Newest first: what one looks for is on top. */
  protected readonly rows = computed(() => {
    const charts = this.charts();
    return charts[0].values
      .map((v, i) => ({ label: v.label, cells: charts.map((c) => c.format(c.values[i].value)) }))
      .reverse();
  });
}

/** "14 décembre" / "14 déc." by day, "décembre 2026" / "déc. 26" by month. */
function labels(daily: boolean): (point: TrendPoint) => { label: string; tick: string } {
  const format = (options: Intl.DateTimeFormatOptions) =>
    new Intl.DateTimeFormat('fr-FR', { ...options, timeZone: 'UTC' });
  const long = format(
    daily ? { day: 'numeric', month: 'long' } : { month: 'long', year: 'numeric' },
  );
  const short = format(
    daily ? { day: 'numeric', month: 'short' } : { month: 'short', year: '2-digit' },
  );
  return (point) => {
    const day = new Date(`${point.start}T00:00:00Z`);
    return { label: long.format(day), tick: short.format(day) };
  };
}
