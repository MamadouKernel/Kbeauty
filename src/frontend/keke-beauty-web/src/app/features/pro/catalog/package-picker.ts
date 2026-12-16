import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { formatDuration, formatMoney } from '../../../core/format/format';
import { PartnerServiceItem } from '../../../core/partner/partner.service';

const MAX_PARTS = 6;

/** The services a package brings together; choosing none keeps a plain service. */
@Component({
  selector: 'app-package-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: `
    fieldset {
      display: grid;
      gap: 0.25rem 1.25rem;
      min-width: 0;
      margin: 0;
      padding: 0.75rem 1rem 1rem;
      border: 1px solid var(--kb-border);
      border-radius: var(--radius-md);

      @media (min-width: 640px) {
        grid-template-columns: 1fr 1fr;
      }
    }
    legend {
      padding-inline: 0.375rem;
      font-size: var(--fs-sm);
      font-weight: 600;
    }
    p {
      grid-column: 1 / -1;
    }
    label {
      display: flex;
      align-items: center;
      gap: 0.625rem;
      min-height: 2.75rem;
    }
    input {
      flex: none;
      width: 1.25rem;
      height: 1.25rem;
      accent-color: var(--kb-primary-600);
    }
    small {
      display: block;
      color: var(--kb-ink-muted);
    }
  `,
  template: `
    <fieldset>
      <legend>Forfait : prestations comprises (facultatif)</legend>
      <p class="hint">
        Cochez de 2 à {{ max }} prestations pour les vendre ensemble, à un prix unique.
      </p>
      @for (s of services(); track s.id) {
        <label>
          <input
            type="checkbox"
            [checked]="selected().includes(s.id)"
            [disabled]="!selected().includes(s.id) && selected().length >= max"
            (change)="toggle(s.id)"
          />
          <span>
            {{ s.name }}
            <small>{{ duration(s.durationMinutes) }} · {{ money(priceOf(s)) }}</small>
          </span>
        </label>
      }
      @if (selected().length === 1) {
        <p class="field-error" role="alert">Ajoutez au moins une autre prestation.</p>
      } @else if (selected().length > 1) {
        <p role="status">
          <strong>Séparément : {{ money(separatePrice()) }}</strong>
          @if (price() < separatePrice()) {
            · vos clientes économisent {{ money(separatePrice() - price()) }}
          } @else {
            · votre forfait n'est pas moins cher que les prestations séparées
          }
        </p>
      }
    </fieldset>
  `,
})
export class PackagePicker {
  /** The plain services that may be part of the package. */
  readonly services = input.required<readonly PartnerServiceItem[]>();
  readonly selected = input.required<readonly string[]>();
  readonly price = input.required<number>();
  readonly changed = output<string[]>();

  protected readonly max = MAX_PARTS;
  protected readonly separatePrice = computed(() =>
    this.services()
      .filter((s) => this.selected().includes(s.id))
      .reduce((sum, s) => sum + this.priceOf(s), 0),
  );

  protected toggle(id: string): void {
    const selected = this.selected();
    this.changed.emit(selected.includes(id) ? selected.filter((x) => x !== id) : [...selected, id]);
  }

  protected priceOf(service: PartnerServiceItem): number {
    return service.effectivePrice ?? service.price;
  }

  protected duration(minutes: number): string {
    return formatDuration(minutes);
  }

  protected money(amount: number): string {
    return formatMoney(amount, this.services()[0]?.currencyCode ?? 'XOF');
  }
}
