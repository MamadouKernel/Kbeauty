import { httpResource } from '@angular/common/http';
import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, input, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { problemMessage } from '../../core/auth/auth.models';
import type { EstablishmentDetails } from '../../core/establishments/establishment.service';
import { GROUP_EVENTS, GrowthService, type GroupBooking } from '../../core/growth/growth.service';

/** Earliest date offered: the establishment needs at least a day to answer. */
function tomorrowLocal(): string {
  const d = new Date(Date.now() + 36 * 3600 * 1000);
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T10:00`;
}

/**
 * `/etablissements/:slug/groupe` — ask an establishment to welcome a group (a wedding, a birthday). It answers with a
 * quote or declines; the client follows the request in "Fidélité et demandes".
 */
@Component({
  selector: 'app-group-booking-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, ReactiveFormsModule, RouterLink],
  styles: `
    .page {
      display: grid;
      gap: clamp(1.5rem, 3vw, 2.25rem);
      padding-block: clamp(1.5rem, 4vw, 3rem) clamp(3rem, 6vw, 5rem);
    }
    .hero {
      display: grid;
      gap: 0.6rem;
      max-width: 44rem;
    }
    .hero h1 {
      margin: 0;
      font-size: clamp(2rem, 4.5vw, 3rem);
      line-height: 1.05;
    }
    .hero h1 em {
      display: block;
      font-family: var(--font-accent);
      font-weight: 500;
      color: var(--kb-primary-500);
    }
    .lead {
      margin: 0;
      max-width: 38rem;
      color: var(--kb-ink-muted);
      font-size: 1.05rem;
      line-height: 1.6;
    }
    .layout {
      display: grid;
      gap: 1.5rem;
      align-items: start;
      @media (min-width: 960px) {
        grid-template-columns: minmax(0, 1fr) 21rem;
        gap: 2rem;
      }
    }

    /* The form: three numbered steps in one card. */
    form,
    .done {
      display: grid;
      gap: 1.75rem;
      padding: clamp(1.25rem, 3vw, 2rem);
      border: 1px solid var(--kb-border);
      border-radius: var(--radius-xl);
      background: var(--kb-card);
      box-shadow: var(--shadow-lift);
    }
    fieldset {
      display: grid;
      gap: 1rem;
      margin: 0;
      padding: 0;
      border: 0;
      min-width: 0;
    }
    legend + * {
      clear: both;
    }
    fieldset + fieldset {
      padding-top: 1.75rem;
      border-top: 1px solid var(--kb-border);
    }
    /* Floated so it sits inside the section, not across the separating rule. */
    legend {
      float: left;
      width: 100%;
      display: flex;
      align-items: center;
      gap: 0.65rem;
      margin-bottom: 0.25rem;
      padding: 0;
      font-size: 1.1rem;
      font-weight: 700;
    }
    .step {
      display: inline-grid;
      place-items: center;
      width: 1.9rem;
      height: 1.9rem;
      border-radius: 50%;
      background: var(--kb-primary-100);
      color: var(--kb-primary-700);
      font-size: 0.9rem;
      font-weight: 700;
    }
    .two {
      display: grid;
      gap: 1rem;
      grid-template-columns: repeat(auto-fit, minmax(min(100%, 13rem), 1fr));
    }
    label,
    .label {
      display: grid;
      gap: 0.4rem;
      font-weight: 600;
    }
    input,
    textarea {
      min-height: 3rem;
      padding: 0.65rem 0.9rem;
      border: 1.5px solid var(--kb-field-border, var(--kb-border));
      border-radius: var(--radius-md);
      background: var(--kb-surface, var(--kb-card));
      color: var(--kb-ink);
      font: inherit;
      font-weight: 400;
      transition:
        border-color 0.15s ease,
        box-shadow 0.15s ease;
    }
    input:focus-visible,
    textarea:focus-visible {
      outline: none;
      border-color: var(--kb-primary-500);
      box-shadow: 0 0 0 4px color-mix(in srgb, var(--kb-primary-500) 18%, transparent);
    }
    input {
      height: 3rem;
    }
    textarea {
      min-height: 6rem;
      resize: vertical;
      line-height: 1.5;
    }
    .help {
      color: var(--kb-ink-muted);
      font-size: var(--fs-sm);
      font-weight: 400;
    }
    .invalid {
      color: var(--kb-danger);
      font-size: var(--fs-sm);
      font-weight: 500;
    }

    /* Event types: radio buttons drawn as chips. */
    .chips {
      display: flex;
      flex-wrap: wrap;
      gap: 0.5rem;
    }
    .chip-choice {
      position: relative;
      display: block;
    }
    .chip-choice input {
      position: absolute;
      inset: 0;
      min-height: 0;
      opacity: 0;
      cursor: pointer;
    }
    .chip-choice span {
      display: inline-flex;
      align-items: center;
      min-height: 2.6rem;
      padding: 0.45rem 1.1rem;
      border: 1.5px solid var(--kb-border);
      border-radius: 999px;
      background: var(--kb-surface, var(--kb-card));
      font-weight: 600;
      transition:
        background 0.15s ease,
        border-color 0.15s ease,
        color 0.15s ease;
    }
    .chip-choice input:checked + span {
      border-color: var(--kb-primary-500);
      background: var(--kb-primary-50);
      color: var(--kb-primary-700);
    }
    .chip-choice input:focus-visible + span {
      box-shadow: 0 0 0 4px color-mix(in srgb, var(--kb-primary-500) 22%, transparent);
    }

    /* Group size: a stepper around the number. */
    .stepper {
      display: flex;
      align-items: center;
      gap: 0.5rem;
    }
    .stepper input {
      width: 5rem;
      text-align: center;
      font-weight: 700;
      -moz-appearance: textfield;
    }
    .stepper button {
      display: inline-grid;
      place-items: center;
      width: 3rem;
      height: 3rem;
      border: 1.5px solid var(--kb-border);
      border-radius: var(--radius-md);
      background: var(--kb-surface, var(--kb-card));
      color: var(--kb-ink);
      font-size: 1.25rem;
      cursor: pointer;
    }
    .stepper button:disabled {
      opacity: 0.45;
      cursor: not-allowed;
    }

    /* Shortcuts: the salon's own services, one tap adds the name. */
    .suggest {
      display: flex;
      flex-wrap: wrap;
      gap: 0.4rem;
    }
    .suggest button {
      padding: 0.3rem 0.75rem;
      border: 1px dashed var(--kb-primary-300, var(--kb-border));
      border-radius: 999px;
      background: transparent;
      color: var(--kb-primary-700);
      font: inherit;
      font-size: var(--fs-sm);
      cursor: pointer;
    }
    .suggest button:hover {
      background: var(--kb-primary-50);
    }

    .submit {
      display: grid;
      gap: 0.6rem;
    }
    .submit .btn {
      width: 100%;
      min-height: 3.25rem;
      font-size: 1.05rem;
    }
    .reassure {
      margin: 0;
      text-align: center;
      color: var(--kb-ink-muted);
      font-size: var(--fs-sm);
    }

    /* The side card: who receives the request and what happens next. */
    aside {
      display: grid;
      gap: 1rem;
      @media (min-width: 960px) {
        position: sticky;
        top: 6.5rem;
      }
    }
    .salon,
    .how {
      overflow: hidden;
      border: 1px solid var(--kb-border);
      border-radius: var(--radius-xl);
      background: var(--kb-card);
      box-shadow: var(--shadow-soft);
    }
    .salon img {
      display: block;
      width: 100%;
      aspect-ratio: 16 / 9;
      object-fit: cover;
    }
    .salon .body {
      display: grid;
      gap: 0.2rem;
      padding: 1rem 1.25rem 1.25rem;
    }
    .salon strong {
      font-size: 1.1rem;
    }
    .salon small {
      color: var(--kb-ink-muted);
    }
    .how {
      padding: 1.25rem;
    }
    .how h2 {
      margin: 0 0 1rem;
      font-size: 1rem;
    }
    .how ol {
      display: grid;
      gap: 1rem;
      margin: 0;
      padding: 0;
      list-style: none;
      counter-reset: how;
    }
    .how li {
      display: grid;
      grid-template-columns: 1.9rem 1fr;
      gap: 0.75rem;
      counter-increment: how;
    }
    .how li::before {
      content: counter(how);
      display: grid;
      place-items: center;
      width: 1.9rem;
      height: 1.9rem;
      border-radius: 50%;
      background: var(--kb-gold-soft, var(--kb-primary-50));
      color: var(--kb-ink);
      font-weight: 700;
      font-size: 0.85rem;
    }
    .how li strong {
      display: block;
    }
    .how li span {
      color: var(--kb-ink-muted);
      font-size: var(--fs-sm);
      line-height: 1.5;
    }

    /* After sending. */
    .done {
      justify-items: start;
      gap: 1rem;
    }
    .done .check {
      display: grid;
      place-items: center;
      width: 3.5rem;
      height: 3.5rem;
      border-radius: 50%;
      background: color-mix(in srgb, var(--kb-success) 16%, transparent);
      color: var(--kb-success);
      font-size: 1.6rem;
      font-weight: 700;
    }
    .done h2 {
      margin: 0;
    }
    .recap {
      display: grid;
      gap: 0.4rem;
      width: 100%;
      margin: 0;
      padding: 1rem 1.25rem;
      border-radius: var(--radius-lg);
      background: var(--kb-primary-50);
    }
    .recap div {
      display: flex;
      justify-content: space-between;
      gap: 1rem;
    }
    .recap dt {
      color: var(--kb-ink-muted);
    }
    .recap dd {
      margin: 0;
      font-weight: 600;
      text-align: right;
    }
    .actions {
      display: flex;
      flex-wrap: wrap;
      gap: 0.75rem;
    }
  `,
  template: `
    <div class="container page">
      <a class="link" [routerLink]="['/etablissements', slug()]">← Retour à l’établissement</a>
      <header class="hero">
        <p class="eyebrow">Réservation de groupe</p>
        <h1>
          @if (details.hasValue()) {
            Un événement chez <em>{{ details.value().name }}</em>
          } @else {
            Réservation de groupe
          }
        </h1>
        <p class="lead">
          Mariage, anniversaire, sortie entre amies : décrivez votre projet, l’établissement vous
          répond avec un devis et vous rappelle pour organiser la journée.
        </p>
      </header>

      <div class="layout">
        @if (sent(); as request) {
          <section class="done" role="status" aria-labelledby="done-title">
            <span class="check" aria-hidden="true">✓</span>
            <h2 id="done-title">Votre demande est envoyée</h2>
            <p class="lead">
              Demande envoyée pour {{ request.groupSize }} personnes. Vous serez prévenu(e) dès que
              l’établissement répond avec son devis.
            </p>
            <dl class="recap">
              <div>
                <dt>Événement</dt>
                <dd>{{ eventLabel(request.eventType) }}</dd>
              </div>
              <div>
                <dt>Date souhaitée</dt>
                <dd>{{ request.desiredStartsAt | date: "EEEE d MMMM 'à' HH'h'mm" }}</dd>
              </div>
              <div>
                <dt>Nombre de personnes</dt>
                <dd>{{ request.groupSize }}</dd>
              </div>
            </dl>
            <div class="actions">
              <a class="btn btn-primary" routerLink="/compte/fidelite">Suivre mes demandes</a>
              <a class="btn btn-ghost" [routerLink]="['/etablissements', slug()]">
                Retour à l’établissement
              </a>
            </div>
          </section>
        } @else {
          <form [formGroup]="form" (ngSubmit)="submit()" novalidate>
            <fieldset>
              <legend><span class="step" aria-hidden="true">1</span> Votre événement</legend>
              <div class="label" id="event-label">Type d’événement</div>
              <div class="chips" role="radiogroup" aria-labelledby="event-label">
                @for (e of events; track e.id) {
                  <label class="chip-choice">
                    <input type="radio" formControlName="eventType" [value]="e.id" />
                    <span>{{ e.label }}</span>
                  </label>
                }
              </div>
              <div class="label">
                <span id="size-label">Nombre de personnes</span>
                <div class="stepper">
                  <button
                    type="button"
                    aria-label="Une personne de moins"
                    [disabled]="size() <= MIN_SIZE"
                    (click)="changeSize(-1)"
                  >
                    −
                  </button>
                  <input
                    type="number"
                    [min]="MIN_SIZE"
                    [max]="MAX_SIZE"
                    formControlName="groupSize"
                    aria-labelledby="size-label"
                  />
                  <button
                    type="button"
                    aria-label="Une personne de plus"
                    [disabled]="size() >= MAX_SIZE"
                    (click)="changeSize(1)"
                  >
                    +
                  </button>
                </div>
                <span class="help"
                  >De {{ MIN_SIZE }} à {{ MAX_SIZE }} personnes, vous comprise.</span
                >
              </div>
            </fieldset>

            <fieldset>
              <legend><span class="step" aria-hidden="true">2</span> Date et contact</legend>
              <div class="two">
                <label>
                  Date et heure souhaitées
                  <input type="datetime-local" [min]="minDate" formControlName="desiredStartsAt" />
                </label>
                <label>
                  Téléphone
                  <input
                    type="tel"
                    autocomplete="tel"
                    formControlName="phone"
                    placeholder="07 00 00 00 00"
                    [attr.aria-invalid]="showPhoneError() || null"
                    aria-describedby="phone-help"
                    (blur)="phoneTouched.set(true)"
                  />
                  @if (showPhoneError()) {
                    <span class="invalid" id="phone-help"
                      >Entrez un numéro valide, par exemple 07 00 00 00 00.</span
                    >
                  } @else {
                    <span class="help" id="phone-help"
                      >L’établissement vous rappelle à ce numéro.</span
                    >
                  }
                </label>
              </div>
            </fieldset>

            <fieldset>
              <legend><span class="step" aria-hidden="true">3</span> Vos envies</legend>
              <label>
                Prestations souhaitées
                <textarea
                  maxlength="500"
                  formControlName="services"
                  placeholder="Ex. : coiffure et maquillage de la mariée, tresses pour 6 demoiselles d’honneur"
                ></textarea>
              </label>
              @if (suggestions().length > 0) {
                <div class="suggest" aria-label="Ajouter une prestation de l’établissement">
                  @for (name of suggestions(); track name) {
                    <button type="button" (click)="addService(name)">+ {{ name }}</button>
                  }
                </div>
              }
              <label>
                Message (facultatif)
                <textarea
                  maxlength="1000"
                  formControlName="message"
                  placeholder="Thème, horaires, lieu, budget… tout ce qui aide à préparer votre devis."
                ></textarea>
              </label>
            </fieldset>

            @if (error()) {
              <p class="form-error" role="alert">{{ error() }}</p>
            }
            <div class="submit">
              <button
                class="btn btn-primary"
                type="submit"
                [disabled]="busy() || form.invalid || !details.hasValue()"
              >
                {{ busy() ? 'Envoi…' : 'Envoyer la demande' }}
              </button>
              <p class="reassure">Gratuit et sans engagement : rien à payer maintenant.</p>
            </div>
          </form>
        }

        <aside>
          @if (details.hasValue()) {
            <div class="salon">
              @if (cover(); as url) {
                <img [src]="url" alt="" loading="lazy" />
              }
              <div class="body">
                <strong>{{ details.value().name }}</strong>
                <small>{{ details.value().communeName }}, {{ details.value().cityName }}</small>
              </div>
            </div>
          }
          <section class="how" aria-labelledby="how-title">
            <h2 id="how-title">Comment ça se passe</h2>
            <ol>
              <li>
                <div>
                  <strong>Vous décrivez votre projet</strong>
                  <span>Date, nombre de personnes et prestations souhaitées.</span>
                </div>
              </li>
              <li>
                <div>
                  <strong>L’établissement vous répond</strong>
                  <span>Avec un devis, ou en vous proposant d’en parler.</span>
                </div>
              </li>
              <li>
                <div>
                  <strong>Vous organisez ensemble</strong>
                  <span>Il vous rappelle pour fixer les détails de la journée.</span>
                </div>
              </li>
            </ol>
          </section>
        </aside>
      </div>
    </div>
  `,
})
export class GroupBookingPage {
  /** Bound from the `:slug` route parameter. */
  readonly slug = input.required<string>();

  private readonly growth = inject(GrowthService);

  protected readonly details = httpResource<EstablishmentDetails>(
    () => `/api/v1/establishments/${encodeURIComponent(this.slug())}`,
  );
  protected readonly events = Object.entries(GROUP_EVENTS).map(([id, label]) => ({ id, label }));
  protected readonly minDate = tomorrowLocal();
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly sent = signal<GroupBooking | null>(null);
  protected readonly MIN_SIZE = 2;
  protected readonly MAX_SIZE = 50;

  protected readonly form = inject(NonNullableFormBuilder).group({
    eventType: ['Wedding', Validators.required],
    groupSize: [4, [Validators.required, Validators.min(2), Validators.max(50)]],
    desiredStartsAt: [tomorrowLocal(), Validators.required],
    phone: ['', [Validators.required, Validators.pattern(/^\+?[0-9][0-9 .-]{6,18}[0-9]$/)]],
    services: ['', [Validators.required, Validators.minLength(3), Validators.maxLength(500)]],
    message: [''],
  });

  private readonly sizeValue = toSignal(this.form.controls.groupSize.valueChanges, {
    initialValue: this.form.controls.groupSize.value,
  });
  protected readonly size = computed(() => Number(this.sizeValue()) || 0);
  private readonly phoneStatus = toSignal(this.form.controls.phone.statusChanges, {
    initialValue: this.form.controls.phone.status,
  });
  protected readonly phoneTouched = signal(false);
  protected readonly showPhoneError = computed(
    () =>
      this.phoneStatus() === 'INVALID' &&
      this.phoneTouched() &&
      this.form.controls.phone.value !== '',
  );

  /** A few of the salon's own services, to add with one tap. */
  protected readonly suggestions = computed(() =>
    this.details.hasValue()
      ? [
          ...new Set(
            this.details.value().serviceGroups.flatMap((g) => g.services.map((s) => s.name)),
          ),
        ].slice(0, 8)
      : [],
  );

  /** The first photo of the salon, as on its page. */
  protected readonly cover = computed(() => {
    if (!this.details.hasValue()) {
      return null;
    }
    const media = this.details.value().media;
    return media.find((m) => m.kind !== 'Video')?.url ?? media[0]?.posterUrl ?? null;
  });

  protected eventLabel(id: string): string {
    return GROUP_EVENTS[id] ?? id;
  }

  protected changeSize(delta: number): void {
    const next = Math.min(this.MAX_SIZE, Math.max(this.MIN_SIZE, this.size() + delta));
    this.form.controls.groupSize.setValue(next);
  }

  protected addService(name: string): void {
    const control = this.form.controls.services;
    const current = control.value.trim();
    if (current.toLowerCase().includes(name.toLowerCase())) {
      return;
    }
    control.setValue(current ? `${current}, ${name}` : name);
    control.markAsDirty();
  }

  protected async submit(): Promise<void> {
    if (this.form.invalid || !this.details.hasValue()) {
      return;
    }

    const value = this.form.getRawValue();
    this.busy.set(true);
    this.error.set('');
    try {
      this.sent.set(
        await this.growth.requestGroup({
          establishmentId: this.details.value().id,
          eventType: value.eventType,
          // The local date and time typed by the client, sent as an instant.
          desiredStartsAt: new Date(value.desiredStartsAt).toISOString(),
          groupSize: Number(value.groupSize),
          services: value.services.trim(),
          message: value.message.trim() || null,
          phone: value.phone.trim(),
        }),
      );
    } catch (error) {
      this.error.set(problemMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
