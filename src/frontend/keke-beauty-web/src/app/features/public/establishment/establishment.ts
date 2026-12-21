import type { PublicLoyalty } from '../../../core/growth/growth.service';
import { HttpErrorResponse, httpResource } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  signal,
  untracked,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { Meta, Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import {
  LucideArrowLeft,
  LucideBadgeCheck,
  LucideCalendarCheck,
  LucideClock,
  LucideMapPin,
  LucideNavigation,
  LucideShare2,
  LucidePhone,
} from '@lucide/angular';
import { Dialog } from 'primeng/dialog';
import { map } from 'rxjs';
import { DirectionsLinkService } from '../../../core/directions/directions.service';
import {
  EstablishmentDetails,
  EstablishmentEvent,
  EstablishmentService,
} from '../../../core/establishments/establishment.service';
import { WEEK_ORDER, dayName, formatDuration, formatMoney } from '../../../core/format/format';
import { MOBILE_MONEY_LABELS } from '../../../core/format/payment-methods';
import { FavoriteButton } from '../../../shared/favorite-button/favorite-button';
import { MapView, type MapPoint } from '../../../shared/map-view/map-view';
import { MediaCarousel } from '../../../shared/media-carousel/media-carousel';
import { StarRating } from '../../../shared/star-rating/star-rating';
import { ReviewsSection } from './reviews-section';

const OG_TAGS = ['og:title', 'og:description', 'og:image', 'og:type'] as const;

type Tab = 'prestations' | 'realisations' | 'avis' | 'apropos';

const TABS: readonly { readonly id: Tab; readonly label: string }[] = [
  { id: 'prestations', label: 'Prestations et tarifs' },
  { id: 'realisations', label: 'Réalisations' },
  { id: 'avis', label: 'Avis' },
  { id: 'apropos', label: 'À propos' },
];

const WEEKDAY_INDEX: Record<string, number> = {
  Sun: 0,
  Mon: 1,
  Tue: 2,
  Wed: 3,
  Thu: 4,
  Fri: 5,
  Sat: 6,
};

/** "HH:mm" as minutes since midnight. */
function minutes(time: string): number {
  const [hours, mins] = time.split(':').map(Number);
  return hours * 60 + mins;
}

/**
 * Public establishment page (PRD EST-01 to EST-06): cover, quick actions, then the services first (price, duration and a
 * "Réserver" button on each line), the gallery, the clients' reviews and the practical information in tabs.
 */
@Component({
  selector: 'app-establishment',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    Dialog,
    FavoriteButton,
    MediaCarousel,
    MapView,
    ReviewsSection,
    StarRating,
    LucideArrowLeft,
    LucideBadgeCheck,
    LucideShare2,
    LucideCalendarCheck,
    LucideClock,
    LucideMapPin,
    LucideNavigation,
    LucidePhone,
  ],
  styleUrl: './establishment.scss',
  templateUrl: './establishment.html',
})
export class Establishment {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly establishments = inject(EstablishmentService);
  private readonly directions = inject(DirectionsLinkService);
  private readonly title = inject(Title);
  private readonly meta = inject(Meta);

  private readonly slug = toSignal(this.route.paramMap.pipe(map((p) => p.get('slug') ?? '')), {
    initialValue: this.route.snapshot.paramMap.get('slug') ?? '',
  });

  protected readonly tabs = TABS;
  /** The tab can be opened from a link (`?onglet=avis`), e.g. from the rating on a card. */
  protected readonly tab = signal<Tab>(
    TABS.find((t) => t.id === this.route.snapshot.queryParamMap.get('onglet'))?.id ?? 'prestations',
  );

  protected readonly details = httpResource<EstablishmentDetails>(() =>
    this.slug() ? `/api/v1/establishments/${encodeURIComponent(this.slug())}` : undefined,
  );

  /** The loyalty card of the place, once its page is known to exist; none (404) simply hides the line. */
  protected readonly loyalty = httpResource<PublicLoyalty>(() =>
    this.details.hasValue()
      ? `/api/v1/establishments/${encodeURIComponent(this.slug())}/loyalty`
      : undefined,
  );

  protected readonly notFound = computed(() => {
    const error = this.details.error();
    return error instanceof HttpErrorResponse && error.status === 404;
  });

  /** The first photo is the cover; the whole gallery is under "Réalisations". */
  protected readonly cover = computed(() => {
    const media = this.details.hasValue() ? this.details.value().media : [];
    const photo = media.find((m) => m.kind !== 'Video');
    return photo?.url ?? media[0]?.posterUrl ?? null;
  });

  /** The point shown on this page's map, with what its popup displays. */
  protected mapPoint(d: EstablishmentDetails): MapPoint {
    return {
      ...d,
      serviceCount: d.serviceGroups.reduce((total, group) => total + group.services.length, 0),
    };
  }

  protected readonly hasFromPrices = computed(
    () =>
      this.details
        .value()
        ?.serviceGroups.some((group) =>
          group.services.some((service) => service.priceType === 'From'),
        ) ?? false,
  );
  protected readonly directionsOpen = signal(false);
  protected readonly shared = signal(false);
  protected readonly today = new Date().getDay();

  protected readonly telHref = computed(
    () => `tel:${this.details.hasValue() ? this.details.value().phone.replace(/[^+\d]/g, '') : ''}`,
  );
  protected readonly phoneDisplay = computed(() => {
    const phone = this.details.hasValue() ? this.details.value().phone : '';
    return phone.replace(/^(\+225)(\d{2})(\d{2})(\d{2})(\d{2})(\d{2})$/, '$1 $2 $3 $4 $5 $6');
  });

  /** The Yango link with the shop as destination, or null when the option is switched off. */
  protected readonly yangoUrl = computed(
    () => this.directionsOptions().find((option) => option.id === 'yango')?.url ?? null,
  );

  protected readonly directionsOptions = computed(() =>
    this.details.hasValue()
      ? this.directions.options(this.details.value().latitude, this.details.value().longitude)
      : [],
  );

  protected readonly hours = computed(() => {
    const ranges = this.details.hasValue() ? this.details.value().openingHours : [];
    return WEEK_ORDER.map((day) => ({
      day,
      label: dayName(day),
      ranges: ranges.filter((h) => h.dayOfWeek === day).map((h) => `${h.opensAt} – ${h.closesAt}`),
    }));
  });

  /** "Ouvert · ferme à 18:00", "Fermé · ouvre à 09:00" or "Fermé aujourd'hui", read on the establishment's own clock. */
  protected readonly openStatus = computed(() => {
    if (!this.details.hasValue()) {
      return null;
    }

    const d = this.details.value();
    if (d.openingHours.length === 0) {
      return null;
    }

    const parts = new Intl.DateTimeFormat('en-GB', {
      timeZone: d.timezone,
      weekday: 'short',
      hour: '2-digit',
      minute: '2-digit',
      hourCycle: 'h23',
    }).formatToParts(new Date());
    const value = (type: string) => parts.find((p) => p.type === type)?.value ?? '0';
    const day = WEEKDAY_INDEX[value('weekday')] ?? 0;
    const now = Number(value('hour')) * 60 + Number(value('minute'));
    const today = d.openingHours
      .filter((h) => h.dayOfWeek === day)
      .sort((a, b) => minutes(a.opensAt) - minutes(b.opensAt));

    const current = today.find((h) => minutes(h.opensAt) <= now && now < minutes(h.closesAt));
    if (current) {
      return { open: true, text: `Ouvert · ferme à ${current.closesAt}` };
    }

    const next = today.find((h) => minutes(h.opensAt) > now);
    return next
      ? { open: false, text: `Fermé · ouvre à ${next.opensAt}` }
      : { open: false, text: "Fermé aujourd'hui" };
  });

  constructor() {
    effect(() => {
      if (!this.details.hasValue()) {
        return;
      }

      const details = this.details.value();
      untracked(() => {
        this.applyShareTags(details);
        this.establishments.recordEvent(details.id, 'view');
      });
    });

    inject(DestroyRef).onDestroy(() =>
      OG_TAGS.forEach((tag) => this.meta.removeTag(`property='${tag}'`)),
    );
  }

  protected select(tab: Tab): void {
    this.tab.set(tab);
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { onglet: tab === 'prestations' ? null : tab },
      queryParamsHandling: 'merge',
      replaceUrl: true,
    });
  }

  /** Arrow keys, Home and End move between the tabs, as on any tab list. */
  protected tabKey(event: KeyboardEvent): void {
    const steps: Record<string, number> = { ArrowRight: 1, ArrowLeft: -1 };
    const index = TABS.findIndex((t) => t.id === this.tab());
    let target = -1;
    if (event.key === 'Home') {
      target = 0;
    } else if (event.key === 'End') {
      target = TABS.length - 1;
    } else if (steps[event.key] !== undefined) {
      target = (index + steps[event.key] + TABS.length) % TABS.length;
    }

    if (target < 0) {
      return;
    }

    event.preventDefault();
    this.select(TABS[target].id);
    queueMicrotask(() => document.getElementById(`tab-${TABS[target].id}`)?.focus());
  }

  protected track(type: EstablishmentEvent): void {
    if (this.details.hasValue()) {
      this.establishments.recordEvent(this.details.value().id, type);
    }
  }

  /** Native share sheet where available (phones), otherwise the link is copied (PRD EST-06). */
  protected async share(name: string): Promise<void> {
    const data = { title: name, text: `${name} sur Keke Beauty`, url: window.location.href };
    try {
      if (navigator.share) {
        await navigator.share(data);
        return;
      }

      await navigator.clipboard.writeText(data.url);
      this.shared.set(true);
      setTimeout(() => this.shared.set(false), 3000);
    } catch {
      // Cancelling the share sheet or a denied clipboard is not an error worth showing.
    }
  }

  protected openDirections(): void {
    this.directionsOpen.set(true);
  }

  protected operatorLabel(id: string): string {
    return MOBILE_MONEY_LABELS[id] ?? id;
  }

  protected duration(minutes: number): string {
    return formatDuration(minutes);
  }

  /** Beyond this many characters a description is cut to two lines, with "Voir plus". */
  protected readonly DESCRIPTION_PREVIEW = 120;
  protected readonly expanded = signal<ReadonlySet<string>>(new Set());

  protected toggle(id: string): void {
    this.expanded.update((open) => {
      const next = new Set(open);
      if (!next.delete(id)) {
        next.add(id);
      }
      return next;
    });
  }

  protected day(iso: string): string {
    return new Date(iso).toLocaleDateString('fr-FR', { day: 'numeric', month: 'long' });
  }

  protected price(amount: number, type: string, currency: string): string {
    return `${type === 'From' ? 'À partir de ' : ''}${formatMoney(amount, currency)}`;
  }

  /**
   * Open Graph tags set in the browser. Social crawlers do not run JavaScript, so reliable link previews need
   * prerendering (planned with the hardening lot).
   */
  private applyShareTags(details: EstablishmentDetails): void {
    const description =
      details.description.length > 160
        ? `${details.description.slice(0, 157)}…`
        : details.description;
    this.title.setTitle(`${details.name} — Keke Beauty`);
    this.meta.updateTag({ name: 'description', content: description });
    this.meta.updateTag({ property: 'og:title', content: details.name });
    this.meta.updateTag({ property: 'og:description', content: description });
    this.meta.updateTag({ property: 'og:type', content: 'business.business' });
    const cover = details.media[0]?.url;
    if (cover) {
      this.meta.updateTag({
        property: 'og:image',
        content: new URL(cover, document.baseURI).toString(),
      });
    }
  }
}
