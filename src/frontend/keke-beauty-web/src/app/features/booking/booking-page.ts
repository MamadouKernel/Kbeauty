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
  viewChild,
} from '@angular/core';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { LucideCalendarCheck, LucideCircleCheck } from '@lucide/angular';
import { InputText } from 'primeng/inputtext';
import { HttpErrorResponse } from '@angular/common/http';
import { problemMessage } from '../../core/auth/auth.models';
import {
  Appointment,
  BookableService,
  BookingService,
  formatInZone,
  isoDay,
} from '../../core/booking/booking.service';
import { coveredBy, toggleChoice } from '../../core/booking/packages';
import { formatDuration, formatMoney } from '../../core/format/format';
import { GrowthService } from '../../core/growth/growth.service';
import { RealtimeConnection, RealtimeService } from '../../core/realtime/realtime.service';
import { AvailabilityCalendar } from './availability-calendar';
import { AppliedCredits, BookingCredits } from './booking-credits';

const GRID_DAYS = 42;

function startOfMonth(date: Date): Date {
  return new Date(date.getFullYear(), date.getMonth(), 1);
}

/** First displayed day of the calendar grid: the Monday on or before the 1st of the month. */
function gridStart(month: Date): Date {
  const offset = (month.getDay() + 6) % 7;
  return new Date(month.getFullYear(), month.getMonth(), 1 - offset);
}

/** The booking was refused because of the loyalty reward or the gift card, not of the slot. */
function isCreditRefusal(error: unknown): boolean {
  const code = error instanceof HttpErrorResponse ? String(error.error?.code ?? '') : '';
  return code.startsWith('loyalty.') || code.startsWith('gift_card.');
}

/**
 * `/etablissements/:slug/reserver` — services, professional, day and time, then confirmation (PRD RDV-01 to RDV-03).
 * The calendar updates live: a slot taken by someone else turns red without reloading (SignalR).
 */
@Component({
  selector: 'app-booking-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    ReactiveFormsModule,
    RouterLink,
    InputText,
    AvailabilityCalendar,
    BookingCredits,
    LucideCalendarCheck,
    LucideCircleCheck,
  ],
  styleUrl: './booking-page.scss',
  templateUrl: './booking-page.html',
})
export class BookingPage {
  /** Bound from the `:slug` route parameter. */
  readonly slug = input.required<string>();
  /** A service chosen on the fiche (`?prestation=<id>`): it is already ticked when the page opens. */
  readonly prestation = input<string>();
  /** Services from a previous appointment (`?reprendre=<nom1>|<nom2>`). */
  readonly reprendre = input<string>();
  /** Collaborator from a previous appointment (`?intervenant=<nom>`). */
  readonly intervenant = input<string>();

  private readonly booking = inject(BookingService);
  private readonly realtime = inject(RealtimeService);

  protected readonly info = resource({
    params: () => this.slug(),
    loader: ({ params }) => this.booking.info(params),
  });

  protected readonly selectedServiceIds = signal<readonly string[]>([]);
  protected readonly resourceId = signal<string | null>(null);
  protected readonly monthStart = signal(startOfMonth(new Date()));
  protected readonly selectedDay = signal<string | null>(null);
  protected readonly selectedStart = signal<string | null>(null);
  /** The day the client asked to be told about, to confirm it in place. */
  protected readonly waitlisted = signal<string | null>(null);
  private readonly growth = inject(GrowthService);
  /** The reward and the gift card in use, with the price the server worked out. */
  protected readonly credits = signal<AppliedCredits | null>(null);
  /** Never send the booking while the price with the reward or the card is still unknown. */
  protected readonly pricing = computed(() => this.credits()?.quote === null);
  /** The server asks for a deposit to hold the slot: the button then leads to the payment. */
  protected readonly depositRequired = computed(
    () => this.credits()?.quote?.payment?.kind === 'Deposit',
  );
  private readonly creditsPicker = viewChild(BookingCredits);
  protected readonly confirmation = signal<Appointment | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly live = signal(false);
  protected readonly minMonth = startOfMonth(new Date());

  protected readonly form = inject(NonNullableFormBuilder).group({
    phone: ['', [Validators.required, Validators.pattern(/^\+?[0-9][0-9 .-]{6,18}[0-9]$/)]],
    note: [''],
  });

  protected readonly chosenServices = computed(() => {
    const ids = this.selectedServiceIds();
    return this.info.hasValue() ? this.info.value().services.filter((s) => ids.includes(s.id)) : [];
  });
  protected readonly totalMinutes = computed(() =>
    this.chosenServices().reduce((sum, s) => sum + s.durationMinutes, 0),
  );
  protected readonly totalPrice = computed(() =>
    this.chosenServices().reduce((sum, s) => sum + s.price, 0),
  );

  /** Professionals able to perform every chosen service (none listed = all services). */
  protected readonly candidates = computed(() => {
    const ids = this.selectedServiceIds();
    return this.info.hasValue()
      ? this.info
          .value()
          .resources.filter(
            (r) => r.serviceIds.length === 0 || ids.every((id) => r.serviceIds.includes(id)),
          )
      : [];
  });

  protected readonly maxMonth = computed(() => {
    const horizon = this.info.hasValue() ? this.info.value().maxHorizonDays : 60;
    const last = new Date();
    last.setDate(last.getDate() + horizon);
    return startOfMonth(last);
  });

  protected readonly availability = resource({
    params: () => {
      const info = this.info.hasValue() ? this.info.value() : null;
      const services = this.selectedServiceIds();
      if (!info || services.length === 0) {
        return undefined;
      }

      const start = gridStart(this.monthStart());
      const end = new Date(start.getFullYear(), start.getMonth(), start.getDate() + GRID_DAYS - 1);
      return {
        id: info.establishmentId,
        services,
        resourceId: this.resourceId(),
        from: isoDay(start),
        to: isoDay(end),
      };
    },
    loader: ({ params }) =>
      this.booking.availability(
        params.id,
        params.from,
        params.to,
        params.services,
        params.resourceId,
      ),
  });

  protected readonly calendarDays = computed(() =>
    this.availability.hasValue() ? this.availability.value().days : [],
  );
  protected readonly daySlots = computed(
    () => this.calendarDays().find((d) => d.date === this.selectedDay())?.slots ?? [],
  );
  /** Open that day, but every slot is taken. */
  protected readonly dayFull = computed(
    () => this.daySlots().length > 0 && !this.daySlots().some((s) => s.available),
  );
  protected readonly dayTitle = computed(() => {
    const day = this.selectedDay();
    return day
      ? new Intl.DateTimeFormat('fr-FR', { weekday: 'long', day: 'numeric', month: 'long' }).format(
          new Date(`${day}T12:00:00`),
        )
      : '';
  });
  protected readonly phoneInvalid = computed(() => {
    const control = this.form.controls.phone;
    return control.invalid && (control.touched || control.dirty);
  });

  private connection: RealtimeConnection | null = null;
  private joined: string | null = null;

  constructor() {
    effect(() => {
      const wanted = this.prestation();
      const rebookNames = this.reprendre();
      const wantedResource = this.intervenant();
      const info = this.info.hasValue() ? this.info.value() : null;
      const services = info?.services ?? [];
      untracked(() => {
        if (this.selectedServiceIds().length === 0 && services.length > 0) {
          if (wanted && services.some((s) => s.id === wanted)) {
            this.selectedServiceIds.set([wanted]);
          } else if (rebookNames) {
            const names = new Set(
              rebookNames
                .split('|')
                .map((n) => n.trim().toLowerCase())
                .filter(Boolean),
            );
            const matched = services
              .filter((s) => names.has(s.name.trim().toLowerCase()))
              .map((s) => s.id);
            if (matched.length > 0) {
              this.selectedServiceIds.set(matched);
            }
          }
        }
        if (wantedResource && !this.resourceId() && info) {
          const found = this.candidates().find(
            (r) => r.name.trim().toLowerCase() === wantedResource.trim().toLowerCase(),
          );
          if (found) {
            this.resourceId.set(found.id);
          }
        }
      });
    });

    // A slot that someone else just took must not stay selected; on express rebook, pre-select the first available day.
    effect(() => {
      const days = this.calendarDays();
      const isRebook = Boolean(this.reprendre());
      untracked(() => {
        if (isRebook && !this.selectedDay() && days.length > 0) {
          const firstOpen = days.find((d) => d.slots.some((s) => s.available));
          if (firstOpen) {
            this.selectedDay.set(firstOpen.date);
          }
        }
        const start = this.selectedStart();
        if (
          start &&
          days.length > 0 &&
          !days.some((d) => d.slots.some((s) => s.startsAt === start && s.available))
        ) {
          this.selectedStart.set(null);
          this.notice.set(
            "Ce créneau vient d'être réservé par quelqu'un d'autre. Choisissez un autre horaire.",
          );
        }
      });
    });

    effect(() => {
      const id = this.info.hasValue() ? this.info.value().establishmentId : null;
      untracked(() => void this.watch(id));
    });

    inject(DestroyRef).onDestroy(() => void this.connection?.stop());
  }

  protected downloadIcs(a: Appointment): void {
    this.booking.downloadIcs(a);
  }

  protected toggleService(id: string): void {
    const services = this.info.hasValue() ? this.info.value().services : [];
    this.selectedServiceIds.update((ids) => toggleChoice(services, ids, id));
    if (this.resourceId() && !this.candidates().some((r) => r.id === this.resourceId())) {
      this.resourceId.set(null);
    }

    this.resetSlot();
  }

  protected covering(service: BookableService): string | null {
    return coveredBy(service, this.chosenServices());
  }

  protected partNames(parts: readonly { name: string }[]): string {
    return parts.map((p) => p.name).join(' + ');
  }

  protected chooseResource(id: string | null): void {
    this.resourceId.set(id);
    this.resetSlot();
  }

  protected selectDay(iso: string): void {
    this.selectedDay.set(iso);
    this.selectedStart.set(null);
    this.notice.set('');
  }

  protected async joinWaitlist(): Promise<void> {
    const day = this.selectedDay();
    if (!day || !this.info.hasValue()) {
      return;
    }

    this.busy.set(true);
    this.notice.set('');
    try {
      await this.growth.joinWaitlist(
        this.info.value().establishmentId,
        day,
        this.selectedServiceIds()[0] ?? null,
      );
      this.waitlisted.set(day);
    } catch (error) {
      this.notice.set(problemMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected changeMonth(delta: -1 | 1): void {
    const current = this.monthStart();
    this.monthStart.set(new Date(current.getFullYear(), current.getMonth() + delta, 1));
    this.selectedDay.set(null);
    this.selectedStart.set(null);
  }

  protected async confirm(): Promise<void> {
    this.form.markAllAsTouched();
    const info = this.info.hasValue() ? this.info.value() : null;
    const start = this.selectedStart();
    if (this.form.invalid || !info || !start || this.pricing()) {
      return;
    }

    this.busy.set(true);
    this.error.set('');
    try {
      const value = this.form.getRawValue();
      const booked = await this.booking.book({
        establishmentId: info.establishmentId,
        serviceIds: [...this.selectedServiceIds()],
        resourceId: this.resourceId(),
        startsAt: start,
        phone: value.phone.trim(),
        note: value.note.trim() || null,
        useLoyaltyReward: this.credits()?.useLoyaltyReward ?? false,
        giftCardCode: this.credits()?.giftCardCode ?? null,
      });
      this.confirmation.set(booked);
      // The slot is held for a while: take the client straight to the payment page.
      if (booked.payment?.status === 'Awaiting' && booked.payment.paymentUrl) {
        window.location.assign(booked.payment.paymentUrl);
      }
    } catch (error) {
      this.error.set(problemMessage(error));
      if (isCreditRefusal(error)) {
        // The card or the points went elsewhere meanwhile: the slot is still free, only the price changes.
        this.creditsPicker()?.reset();
      } else if (error instanceof HttpErrorResponse && error.status === 409) {
        this.selectedStart.set(null);
        this.availability.reload();
      }
    } finally {
      this.busy.set(false);
    }
  }

  protected duration(minutes: number): string {
    return formatDuration(minutes);
  }

  protected money(amount: number, currency: string): string {
    return formatMoney(amount, currency);
  }

  protected servicePrice(amount: number, type: string, currency: string): string {
    return `${type === 'From' ? 'À partir de ' : ''}${formatMoney(amount, currency)}`;
  }

  protected whenText(instant: string): string {
    const zone = this.info.hasValue() ? this.info.value().timezone : 'UTC';
    return formatInZone(instant, zone, {
      weekday: 'long',
      day: 'numeric',
      month: 'long',
      hour: '2-digit',
      minute: '2-digit',
    });
  }

  private resetSlot(): void {
    this.selectedStart.set(null);
    this.notice.set('');
  }

  private async watch(establishmentId: string | null): Promise<void> {
    if (establishmentId === this.joined) {
      return;
    }

    this.joined = establishmentId;
    await this.connection?.stop();
    this.connection = null;
    this.live.set(false);
    if (!establishmentId) {
      return;
    }

    const connection = await this.realtime.connect('/hubs/availability', {
      handlers: {
        SlotsChanged: () => this.availability.reload(),
        Reconnected: () => this.availability.reload(),
      },
      join: { method: 'Join', args: [establishmentId] },
    });
    if (this.joined === establishmentId) {
      this.connection = connection;
      this.live.set(connection.connected());
    } else {
      await connection.stop();
    }
  }
}
