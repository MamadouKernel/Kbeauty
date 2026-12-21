import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  resource,
  signal,
  untracked,
} from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { RouterLink } from '@angular/router';
import { LucideBellRing } from '@lucide/angular';
import { problemMessage } from '../../../core/auth/auth.models';
import { APPOINTMENT_STATUS, formatInZone } from '../../../core/booking/booking.service';
import { linesText } from '../../../core/booking/packages';
import { formatMoney } from '../../../core/format/format';
import { MOBILE_MONEY_LABELS } from '../../../core/format/payment-methods';
import { AgendaService, PartnerAppointment } from '../../../core/partner/agenda.service';
import { PartnerService } from '../../../core/partner/partner.service';
import { RealtimeConnection, RealtimeService } from '../../../core/realtime/realtime.service';
import { ReasonForm } from '../../admin/shared/reason-form';
import { ResourcesPanel } from './resources-panel';
import { SettingsPanel } from './settings-panel';
import { StatsPanel } from './stats-panel';
import { TimeOffPanel } from './time-off-panel';

/** Establishments are in Côte d'Ivoire (UTC+0, no daylight saving): their wall clock equals UTC. */
const ZONE = 'Africa/Abidjan';

type Tab = 'requests' | 'agenda' | 'resources' | 'timeoff' | 'settings' | 'stats';
type Span = 'day' | 'week' | 'month';

const TABS: readonly { readonly id: Tab; readonly label: string }[] = [
  { id: 'requests', label: 'Demandes' },
  { id: 'agenda', label: 'Agenda' },
  { id: 'resources', label: 'Ressources' },
  { id: 'timeoff', label: 'Indisponibilités' },
  { id: 'settings', label: 'Paramètres' },
  { id: 'stats', label: 'Statistiques' },
];

const SPANS: readonly { readonly id: Span; readonly label: string }[] = [
  { id: 'day', label: 'Jour' },
  { id: 'week', label: 'Semaine' },
  { id: 'month', label: 'Mois' },
];

const LIVE_STATUSES = new Set([
  'Pending',
  'Confirmed',
  'RescheduleProposed',
  'Completed',
  'NoShow',
]);

/** `datetime-local` value of an establishment in UTC+0 to an instant. */
export function toInstant(localValue: string): string {
  return `${localValue}:00.000Z`;
}

function startOfDay(date: Date): Date {
  return new Date(Date.UTC(date.getFullYear(), date.getMonth(), date.getDate()));
}

/**
 * `/pro/etablissements/:id/agenda` — incoming requests, day/week/month agenda, resources, closures, settings and
 * statistics (PRD AGD-01 to AGD-08). New requests and cancellations arrive live (SignalR) with a visual and sound alert.
 */
/** Mirrors AgendaService.NoShowAfterEnd on the API. */
const LATE_NO_SHOW_MS = 24 * 60 * 60 * 1000;

@Component({
  selector: 'app-agenda-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    ResourcesPanel,
    TimeOffPanel,
    SettingsPanel,
    StatsPanel,
    LucideBellRing,
    NgTemplateOutlet,
    ReasonForm,
  ],
  styleUrl: './agenda-page.scss',
  templateUrl: './agenda-page.html',
})
export class AgendaPage {
  /** Bound from the `:id` route parameter. */
  readonly id = input.required<string>();

  private readonly agenda = inject(AgendaService);
  private readonly partner = inject(PartnerService);
  private readonly realtime = inject(RealtimeService);

  protected readonly tabs = TABS;
  protected readonly spans = SPANS;
  protected readonly tab = signal<Tab>('requests');
  protected readonly span = signal<Span>('week');
  protected readonly anchor = signal(startOfDay(new Date()));
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly alert = signal('');
  protected readonly live = signal(false);
  protected readonly proposing = signal<string | null>(null);
  /** The appointment being refused or cancelled, with the reason form open in its card. */
  protected readonly decision = signal<{
    readonly id: string;
    readonly action: 'reject' | 'cancel';
  } | null>(null);
  protected readonly payingId = signal<string | null>(null);
  protected readonly payMethod = signal('Cash');
  protected readonly payReference = signal('');
  private readonly accepted = resource({
    params: () => this.id(),
    loader: ({ params }) => this.agenda.acceptedPayments(params),
  });
  /** The ways this establishment accepts to be paid, for the "marquer payé" form. */
  protected readonly payMethods = computed(() => {
    const value = this.accepted.value();
    return [
      ...(value?.cash === false ? [] : [{ id: 'Cash', label: 'Espèces' }]),
      ...(value?.mobileMoney ?? []).map((m) => ({
        id: m.operator,
        label: MOBILE_MONEY_LABELS[m.operator] ?? m.operator,
      })),
    ];
  });
  protected readonly proposalValue = signal('');
  protected readonly proposalComment = signal('');

  protected readonly detail = resource({
    params: () => this.id(),
    loader: ({ params }) => this.partner.get(params),
  });

  private readonly range = computed(() => {
    const anchor = this.anchor();
    const day = anchor.getUTCDay();
    const mondayOffset = (day + 6) % 7;
    switch (this.span()) {
      case 'day':
        return { from: anchor, to: anchor };
      case 'week': {
        const from = new Date(anchor.getTime() - mondayOffset * 86_400_000);
        return { from, to: new Date(from.getTime() + 6 * 86_400_000) };
      }
      default:
        return {
          from: new Date(Date.UTC(anchor.getUTCFullYear(), anchor.getUTCMonth(), 1)),
          to: new Date(Date.UTC(anchor.getUTCFullYear(), anchor.getUTCMonth() + 1, 0)),
        };
    }
  });

  protected readonly pendingList = resource({
    params: () => this.id(),
    loader: ({ params }) => this.agenda.appointments(params, { status: 'Pending' }),
  });

  protected readonly periodList = resource({
    params: () => ({ id: this.id(), range: this.range() }),
    loader: ({ params }) =>
      this.agenda.appointments(params.id, {
        from: params.range.from.toISOString(),
        to: new Date(params.range.to.getTime() + 86_400_000 - 1).toISOString(),
      }),
  });

  protected readonly pending = computed(() =>
    this.pendingList.hasValue() ? this.pendingList.value() : [],
  );

  protected readonly grouped = computed(() => {
    const items = (this.periodList.hasValue() ? this.periodList.value() : []).filter((a) =>
      LIVE_STATUSES.has(a.status),
    );
    const days = new Map<string, PartnerAppointment[]>();
    for (const a of items) {
      const key = a.startsAt.slice(0, 10);
      days.set(key, [...(days.get(key) ?? []), a]);
    }

    return [...days.entries()]
      .sort(([a], [b]) => a.localeCompare(b))
      .map(([day, list]) => ({
        day,
        title: new Intl.DateTimeFormat('fr-FR', {
          weekday: 'long',
          day: 'numeric',
          month: 'long',
          timeZone: 'UTC',
        }).format(new Date(`${day}T12:00:00Z`)),
        items: list.sort((x, y) => x.startsAt.localeCompare(y.startsAt)),
      }));
  });

  protected readonly rangeLabel = computed(() => {
    const { from, to } = this.range();
    const format = new Intl.DateTimeFormat('fr-FR', {
      day: 'numeric',
      month: 'long',
      year: 'numeric',
      timeZone: 'UTC',
    });
    if (this.span() === 'month') {
      return new Intl.DateTimeFormat('fr-FR', {
        month: 'long',
        year: 'numeric',
        timeZone: 'UTC',
      }).format(from);
    }

    return this.span() === 'day'
      ? format.format(from)
      : `${format.format(from)} → ${format.format(to)}`;
  });

  private connection: RealtimeConnection | null = null;
  private watched: string | null = null;

  constructor() {
    effect(() => {
      const id = this.id();
      untracked(() => void this.watch(id));
    });
    inject(DestroyRef).onDestroy(() => void this.connection?.stop());
  }

  protected shift(direction: -1 | 1): void {
    const anchor = this.anchor();
    const step =
      this.span() === 'day'
        ? new Date(anchor.getTime() + direction * 86_400_000)
        : this.span() === 'week'
          ? new Date(anchor.getTime() + direction * 7 * 86_400_000)
          : new Date(Date.UTC(anchor.getUTCFullYear(), anchor.getUTCMonth() + direction, 1));
    this.anchor.set(step);
  }

  protected today(): void {
    this.anchor.set(startOfDay(new Date()));
  }

  protected label(status: string): string {
    return APPOINTMENT_STATUS[status]?.label ?? status;
  }

  protected tone(status: string): string {
    return APPOINTMENT_STATUS[status]?.tone ?? 'done';
  }

  protected when(instant: string): string {
    return formatInZone(instant, ZONE, {
      weekday: 'short',
      day: 'numeric',
      month: 'long',
      hour: '2-digit',
      minute: '2-digit',
    });
  }

  protected summary(a: PartnerAppointment): string {
    const card =
      a.giftCardAmount > 0
        ? ` · carte cadeau ${formatMoney(a.giftCardAmount, a.currencyCode)}, reste ${formatMoney(a.amountDue, a.currencyCode)}`
        : '';
    return `${linesText(a.lines)} · ${formatMoney(a.totalPrice, a.currencyCode)}${card}`;
  }

  protected hasStarted(a: PartnerAppointment): boolean {
    return new Date(a.startsAt).getTime() <= Date.now();
  }

  /** A visit completed at its end time can still be recorded as an absence for a day (the API checks the rest). */
  protected canLateNoShow(a: PartnerAppointment): boolean {
    return a.status === 'Completed' && Date.now() - new Date(a.endsAt).getTime() <= LATE_NO_SHOW_MS;
  }

  protected confirmRequest(a: PartnerAppointment): Promise<void> {
    return this.run(() => this.agenda.confirm(a.id));
  }

  protected reject(a: PartnerAppointment): void {
    this.decision.set({ id: a.id, action: 'reject' });
  }

  protected cancel(a: PartnerAppointment): void {
    this.decision.set({ id: a.id, action: 'cancel' });
  }

  /** Sends the refusal or cancellation with the reason typed in the card; the form stays open on failure. */
  protected async decide(a: PartnerAppointment, reason: string): Promise<void> {
    const action = this.decision()?.action;
    await this.run(() =>
      action === 'reject' ? this.agenda.reject(a.id, reason) : this.agenda.cancel(a.id, reason),
    );
    if (!this.error()) {
      this.decision.set(null);
    }
  }

  protected noShow(a: PartnerAppointment): Promise<void> {
    return this.run(() => this.agenda.noShow(a.id));
  }

  protected methodLabel(method: string): string {
    return method === 'Cash' ? 'espèces' : (MOBILE_MONEY_LABELS[method] ?? method);
  }

  protected startPayment(a: PartnerAppointment): void {
    this.payingId.set(a.id);
    this.payMethod.set(this.payMethods()[0]?.id ?? 'Cash');
    this.payReference.set('');
  }

  protected async markPaid(a: PartnerAppointment): Promise<void> {
    await this.run(() =>
      this.agenda.markPaid(
        a.id,
        this.payMethod(),
        this.payMethod() === 'Cash' ? null : this.payReference(),
      ),
    );
    if (!this.error()) {
      this.payingId.set(null);
    }
  }

  protected markUnpaid(a: PartnerAppointment): Promise<void> {
    return this.run(() => this.agenda.markUnpaid(a.id));
  }

  protected startProposal(a: PartnerAppointment): void {
    this.proposing.set(a.id);
    this.proposalValue.set(a.startsAt.slice(0, 16));
    this.proposalComment.set('');
  }

  protected async sendProposal(a: PartnerAppointment): Promise<void> {
    await this.run(() =>
      this.agenda.proposeReschedule(a.id, toInstant(this.proposalValue()), this.proposalComment()),
    );
    if (!this.error()) {
      this.proposing.set(null);
    }
  }

  protected refreshLists(): void {
    this.pendingList.reload();
    this.periodList.reload();
  }

  private async run(action: () => Promise<unknown>): Promise<void> {
    this.busy.set(true);
    this.error.set('');
    try {
      await action();
    } catch (error) {
      this.error.set(problemMessage(error));
    } finally {
      this.busy.set(false);
      this.refreshLists();
    }
  }

  private async watch(id: string): Promise<void> {
    if (id === this.watched) {
      return;
    }

    this.watched = id;
    await this.connection?.stop();
    this.connection = null;
    const connection = await this.realtime.connect('/hubs/pro', {
      authenticated: true,
      handlers: {
        AppointmentRequested: () => this.announce('Nouvelle demande de rendez-vous !'),
        AppointmentCancelled: () => this.announce('Un rendez-vous a été annulé.'),
        AppointmentUpdated: () => this.refreshLists(),
        Reconnected: () => this.refreshLists(),
      },
      join: { method: 'Join', args: [id] },
    });
    if (this.watched === id) {
      this.connection = connection;
      this.live.set(connection.connected());
    } else {
      await connection.stop();
    }
  }

  private announce(message: string): void {
    this.refreshLists();
    this.alert.set(message);
    beep();
    setTimeout(() => this.alert.set(''), 8000);
  }
}

/** A short two-tone chime; silently skipped where audio is not allowed (autoplay policies, tests). */
function beep(): void {
  try {
    const context = new AudioContext();
    const oscillator = context.createOscillator();
    const gain = context.createGain();
    oscillator.connect(gain);
    gain.connect(context.destination);
    oscillator.type = 'sine';
    oscillator.frequency.setValueAtTime(880, context.currentTime);
    oscillator.frequency.setValueAtTime(1175, context.currentTime + 0.12);
    gain.gain.setValueAtTime(0.0001, context.currentTime);
    gain.gain.exponentialRampToValueAtTime(0.15, context.currentTime + 0.02);
    gain.gain.exponentialRampToValueAtTime(0.0001, context.currentTime + 0.4);
    oscillator.start();
    oscillator.stop(context.currentTime + 0.42);
    oscillator.onended = () => void context.close();
  } catch {
    // No audio available.
  }
}
