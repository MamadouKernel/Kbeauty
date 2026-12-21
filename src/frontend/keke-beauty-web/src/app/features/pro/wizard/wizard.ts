import { httpResource } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import {
  FormsModule,
  NonNullableFormBuilder,
  ReactiveFormsModule,
  Validators,
} from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { LucideCrosshair } from '@lucide/angular';
import { InputText } from 'primeng/inputtext';
import { Select } from 'primeng/select';
import { Step, StepList, Stepper } from 'primeng/stepper';
import type { components } from '../../../core/api/api.generated';
import { problemMessage } from '../../../core/auth/auth.models';
import { AuthService } from '../../../core/auth/auth.service';
import { CatalogService } from '../../../core/catalog/catalog.service';
import { AddressSearchService, GeoPlace } from '../../../core/geo/address-search.service';
import { GeolocationFailure, GeolocationService } from '../../../core/geo/geolocation.service';
import {
  EstablishmentInput,
  KycView,
  OpeningHourInput,
  PartnerEstablishmentDetail,
  PartnerService,
  STATUS_LABELS,
} from '../../../core/partner/partner.service';
import { LocationPicker, PickedPosition } from '../../../shared/location-picker/location-picker';
import { GalleryManager } from '../gallery/gallery-manager';
import { HoursEditor } from './hours-editor';
import { IdentityForm } from './identity-form';

type GeoItem = components['schemas']['GeoItemDto'];
type CountryItem = components['schemas']['CountryDto'];

const MAX_CATEGORIES = 3;
/** Plateau, Abidjan: where the pin starts until the owner moves it or uses their position. */
const START: PickedPosition = { lat: 5.3235, lng: -4.0197 };
const MISSING_STEP: Readonly<Record<string, number>> = {
  category: 1,
  hours: 3,
  photo: 4,
  identity: 5,
  identity_documents: 5,
};

const STEPS = [
  { id: 1, label: 'Informations' },
  { id: 2, label: 'Localisation' },
  { id: 3, label: 'Horaires' },
  { id: 4, label: 'Photos' },
  { id: 5, label: 'Identité' },
  { id: 6, label: 'Récapitulatif' },
] as const;

/** Onboarding wizard (PRD ONB-01). Steps 1 and 2 create the draft; every later step saves on its own, so the owner can resume. */
@Component({
  selector: 'app-wizard',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    FormsModule,
    ReactiveFormsModule,
    RouterLink,
    InputText,
    Select,
    Stepper,
    StepList,
    Step,
    LucideCrosshair,
    LocationPicker,
    HoursEditor,
    GalleryManager,
    IdentityForm,
  ],
  styleUrl: './wizard.scss',
  templateUrl: './wizard.html',
})
export class Wizard {
  /** Bound from the `:id` route parameter: a UUID, or `nouveau` for a brand-new establishment. */
  readonly id = input<string>('nouveau');

  private readonly partner = inject(PartnerService);
  private readonly router = inject(Router);
  private readonly geolocation = inject(GeolocationService);
  private readonly addresses = inject(AddressSearchService);
  private readonly auth = inject(AuthService);
  private readonly categories = inject(CatalogService).categories;

  protected readonly steps = STEPS;
  protected readonly maxCategories = MAX_CATEGORIES;
  protected readonly step = signal(1);
  protected readonly detail = signal<PartnerEstablishmentDetail | null>(null);
  protected readonly kyc = signal<KycView | null>(null);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly loadError = signal('');
  protected readonly submitted = signal(false);
  protected readonly showErrors = signal(false);
  protected readonly locating = signal(false);
  protected readonly locationError = signal('');
  protected readonly searching = signal(false);
  protected readonly suggestions = signal<readonly GeoPlace[]>([]);
  protected readonly searchMessage = signal('');

  protected readonly selectedCategories = signal<readonly string[]>([]);
  protected readonly regionId = signal('');
  protected readonly cityId = signal('');
  protected readonly communeId = signal('');
  protected readonly position = signal<PickedPosition>(START);

  protected readonly basics = inject(NonNullableFormBuilder).group({
    name: ['', [Validators.required, Validators.minLength(2), Validators.maxLength(150)]],
    description: ['', [Validators.required, Validators.minLength(10), Validators.maxLength(4000)]],
    phone: ['', [Validators.required, Validators.pattern(/^\+?[0-9][0-9 .-]{6,18}[0-9]$/)]],
    email: ['', [Validators.email, Validators.maxLength(254)]],
    address: ['', [Validators.required, Validators.minLength(3), Validators.maxLength(250)]],
  });

  protected readonly establishmentId = computed(() =>
    this.id() && this.id() !== 'nouveau' ? this.id() : null,
  );
  protected readonly editable = computed(() => this.detail()?.isEditable ?? true);
  protected readonly categoryList = computed(() =>
    this.categories.hasValue() ? this.categories.value() : [],
  );
  protected readonly accountName = computed(() => {
    const user = this.auth.user();
    return user ? `${user.firstName} ${user.lastName}`.trim() : '';
  });
  protected readonly statusLabel = computed(() => STATUS_LABELS[this.detail()?.status ?? ''] ?? '');
  protected readonly hoursInput = computed<readonly OpeningHourInput[]>(() =>
    (this.detail()?.openingHours ?? []).map((h) => ({
      dayOfWeek: h.dayOfWeek,
      opensAt: h.opensAt,
      closesAt: h.closesAt,
    })),
  );
  protected readonly kycLabel = computed(() => {
    const kyc = this.kyc();
    if (!kyc) {
      return 'Non renseignée';
    }

    const complete = kyc.hasFront && kyc.hasBack;
    switch (kyc.status) {
      case 'Approved':
        return 'Validée';
      case 'PendingReview':
        return 'En cours de vérification';
      default:
        return complete ? 'Complète, prête à être soumise' : 'Incomplète : recto et verso requis';
    }
  });

  private readonly countries = httpResource<CountryItem[]>(() => '/api/v1/geo/countries');
  private readonly countryId = computed(() =>
    this.countries.hasValue() ? this.countries.value()[0]?.id : undefined,
  );
  protected readonly regions = httpResource<GeoItem[]>(() =>
    this.countryId() ? `/api/v1/geo/countries/${this.countryId()}/regions` : undefined,
  );
  protected readonly cities = httpResource<GeoItem[]>(() =>
    this.regionId() ? `/api/v1/geo/regions/${this.regionId()}/cities` : undefined,
  );
  protected readonly communes = httpResource<GeoItem[]>(() =>
    this.cityId() ? `/api/v1/geo/cities/${this.cityId()}/communes` : undefined,
  );

  private loadedFor: string | null = null;

  constructor() {
    effect(() => {
      const id = this.establishmentId();
      untracked(() => void this.load(id));
    });
  }

  protected invalid(name: keyof typeof this.basics.controls): boolean {
    const control = this.basics.controls[name];
    return control.invalid && (control.touched || control.dirty || this.showErrors());
  }

  protected toggleCategory(id: string): void {
    this.selectedCategories.update((current) =>
      current.includes(id) ? current.filter((c) => c !== id) : [...current, id],
    );
  }

  protected selectRegion(id: string | null): void {
    this.regionId.set(id ?? '');
    this.cityId.set('');
    this.communeId.set('');
  }

  protected selectCity(id: string | null): void {
    this.cityId.set(id ?? '');
    this.communeId.set('');
  }

  protected goTo(step: number): void {
    if (step > 2 && !this.detail()) {
      return;
    }

    this.error.set('');
    this.step.set(step);
  }

  protected stepFor(code: string): number {
    return MISSING_STEP[code] ?? 6;
  }

  /** Step 1 only validates locally: nothing is saved before the location is known. */
  protected next(from: number): void {
    this.showErrors.set(true);
    const { name, description, phone, email } = this.basics.controls;
    const valid =
      [name, description, phone, email].every((c) => c.valid) &&
      this.selectedCategories().length > 0;
    if (!valid) {
      [name, description, phone, email].forEach((c) => c.markAsTouched());
      return;
    }

    this.showErrors.set(false);
    this.goTo(from + 1);
  }

  protected async saveBasics(): Promise<void> {
    this.showErrors.set(true);
    this.basics.markAllAsTouched();
    if (this.basics.invalid || !this.communeId() || this.selectedCategories().length === 0) {
      return;
    }

    const value = this.basics.getRawValue();
    const input: EstablishmentInput = {
      name: value.name.trim(),
      description: value.description.trim(),
      customerServicePhone: value.phone.trim(),
      email: value.email.trim() || null,
      categoryIds: [...this.selectedCategories()],
      communeId: this.communeId(),
      addressLine: value.address.trim(),
      latitude: this.position().lat,
      longitude: this.position().lng,
    };

    this.busy.set(true);
    this.error.set('');
    try {
      const existing = this.establishmentId();
      if (existing) {
        await this.partner.update(existing, input);
        await this.refresh();
        this.goTo(3);
      } else {
        const created = await this.partner.create(input);
        this.showErrors.set(false);
        await this.router.navigate(['/pro/etablissements', created], { replaceUrl: true });
      }
    } catch (error) {
      this.error.set(problemMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  protected async saveHours(hours: OpeningHourInput[]): Promise<void> {
    const id = this.detail()?.id;
    if (!id) {
      return;
    }

    this.error.set('');
    try {
      await this.partner.setOpeningHours(id, hours);
      await this.refresh();
      this.goTo(4);
    } catch (error) {
      this.error.set(problemMessage(error));
    }
  }

  protected onKyc(view: KycView): void {
    this.kyc.set(view);
    void this.refresh();
  }

  protected async submit(): Promise<void> {
    const id = this.detail()?.id;
    if (!id) {
      return;
    }

    this.busy.set(true);
    this.error.set('');
    try {
      await this.partner.submit(id);
      this.submitted.set(true);
      await this.refresh();
    } catch (error) {
      this.error.set(problemMessage(error));
    } finally {
      this.busy.set(false);
    }
  }

  /** Looks the typed address up on OpenStreetMap (through our API); the owner picks one result, which also moves the pin. */
  protected async searchAddress(): Promise<void> {
    const query = this.basics.controls.address.value.trim();
    this.suggestions.set([]);
    this.searchMessage.set('');
    if (query.length < 3) {
      this.searchMessage.set("Saisissez d'abord quelques lettres de l'adresse.");
      return;
    }

    this.searching.set(true);
    try {
      const places = await this.addresses.search(query);
      this.suggestions.set(places);
      if (places.length === 0) {
        this.searchMessage.set('Aucune adresse trouvée : placez le repère sur la carte.');
      }
    } catch (error) {
      this.searchMessage.set(problemMessage(error));
    } finally {
      this.searching.set(false);
    }
  }

  protected usePlace(place: GeoPlace): void {
    this.basics.controls.address.setValue(place.label.slice(0, 250));
    this.position.set({ lat: place.latitude, lng: place.longitude });
    this.suggestions.set([]);
    this.searchMessage.set('');
  }

  /** The reverse of the search: the address written from where the pin stands. */
  protected async addressFromPin(): Promise<void> {
    this.suggestions.set([]);
    this.searchMessage.set('');
    this.searching.set(true);
    try {
      const place = await this.addresses.reverse(this.position().lat, this.position().lng);
      if (place) {
        this.basics.controls.address.setValue(place.label.slice(0, 250));
      } else {
        this.searchMessage.set('Aucune adresse connue à cet endroit : saisissez-la à la main.');
      }
    } catch (error) {
      this.searchMessage.set(problemMessage(error));
    } finally {
      this.searching.set(false);
    }
  }

  protected async useMyPosition(): Promise<void> {
    this.locating.set(true);
    this.locationError.set('');
    try {
      const here = await this.geolocation.locate();
      this.position.set({ lat: here.lat, lng: here.lng });
    } catch (error) {
      this.locationError.set(
        error instanceof GeolocationFailure ? error.userMessage : 'Position indisponible.',
      );
    } finally {
      this.locating.set(false);
    }
  }

  /** Reloads the server state without touching the form the owner may be editing. */
  protected async refresh(): Promise<void> {
    const id = this.detail()?.id ?? this.establishmentId();
    if (!id) {
      return;
    }

    try {
      this.detail.set(await this.partner.get(id));
      this.kyc.set(await this.partner.getKyc());
    } catch (error) {
      this.loadError.set(problemMessage(error, "Impossible de charger l'établissement."));
    }
  }

  private async load(id: string | null): Promise<void> {
    if (id === this.loadedFor) {
      return;
    }

    this.loadedFor = id;
    this.loadError.set('');
    if (!id) {
      this.detail.set(null);
      this.step.set(1);
      return;
    }

    try {
      const [detail, kyc] = await Promise.all([this.partner.get(id), this.partner.getKyc()]);
      this.detail.set(detail);
      this.kyc.set(kyc);
      this.fillForm(detail);
      this.step.set(this.firstStep(detail));
    } catch (error) {
      this.loadError.set(problemMessage(error, "Impossible de charger l'établissement."));
    }
  }

  private fillForm(detail: PartnerEstablishmentDetail): void {
    this.basics.setValue({
      name: detail.name,
      description: detail.description,
      phone: detail.customerServicePhone,
      email: detail.email ?? '',
      address: detail.addressLine,
    });
    this.selectedCategories.set(detail.categoryIds);
    this.regionId.set(detail.regionId);
    this.cityId.set(detail.cityId);
    this.communeId.set(detail.communeId);
    this.position.set({ lat: detail.latitude, lng: detail.longitude });
  }

  /** Resume where the owner left off: the first missing item, or the summary once complete or submitted. */
  private firstStep(detail: PartnerEstablishmentDetail): number {
    if (detail.status !== 'Draft' || detail.missing.length === 0) {
      return 6;
    }

    return Math.min(...detail.missing.map((m) => this.stepFor(m.code)));
  }
}
