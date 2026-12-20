import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';

const MIN = 3;

/** Asks for the reason that every sensitive admin action must carry (kept in the audit trail, shown to the person concerned). */
@Component({
  selector: 'app-reason-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: `
    form {
      display: grid;
      gap: 0.5rem;
      padding: 1rem;
      border: 1px solid var(--kb-border);
      border-radius: var(--radius-md);
      background: var(--kb-primary-50);
    }
    label {
      display: grid;
      gap: 0.375rem;
      font-weight: 600;
    }
    textarea {
      width: 100%;
      min-height: 4.5rem;
      padding: 0.5rem 0.75rem;
      border: 1px solid var(--kb-field-border);
      border-radius: var(--radius-sm);
      background: var(--kb-card);
      color: var(--kb-ink);
      font: inherit;
      font-weight: 400;
      resize: vertical;
    }
    .actions {
      display: flex;
      flex-wrap: wrap;
      gap: 0.5rem;
    }
  `,
  template: `
    <form novalidate (submit)="submit($event)">
      <label>
        {{ label() }}
        <textarea
          name="reason"
          [value]="text()"
          (input)="onInput($event)"
          [attr.maxlength]="max()"
          [required]="!optional()"
          aria-describedby="reason-help"
        ></textarea>
      </label>
      <p id="reason-help" class="auth-lead">
        @if (optional()) {
          Facultatif. Si vous en saisissez un, {{ MIN }} à {{ max() }} caractères. Ce motif est
          conservé dans le journal d'audit.
        } @else {
          {{ MIN }} à {{ max() }} caractères. Ce motif est conservé dans le journal d'audit.
        }
      </p>
      @if (touched() && !valid()) {
        <p class="form-error" role="alert">Indiquez un motif d'au moins {{ MIN }} caractères.</p>
      }
      <div class="actions">
        <button type="submit" class="btn btn-primary btn-sm" [disabled]="busy()">
          {{ confirmLabel() }}
        </button>
        <button type="button" class="btn btn-ghost btn-sm" (click)="cancelled.emit()">
          Annuler
        </button>
      </div>
    </form>
  `,
})
export class ReasonForm {
  readonly label = input('Motif');
  readonly confirmLabel = input('Confirmer');
  readonly busy = input(false);
  readonly max = input(500);
  /** When true, an empty reason is accepted; the minimum length only applies to typed text. */
  readonly optional = input(false);
  readonly confirmed = output<string>();
  readonly cancelled = output<void>();

  protected readonly MIN = MIN;
  protected readonly text = signal('');
  protected readonly touched = signal(false);
  protected readonly valid = computed(() => {
    const length = this.text().trim().length;
    if (length === 0) {
      return this.optional();
    }
    return length >= MIN && length <= this.max();
  });

  protected onInput(event: Event): void {
    this.text.set((event.target as HTMLTextAreaElement).value);
  }

  protected submit(event: Event): void {
    event.preventDefault();
    this.touched.set(true);
    if (this.valid()) {
      this.confirmed.emit(this.text().trim());
    }
  }
}
