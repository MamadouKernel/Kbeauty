import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { niceMax, tickIndexes } from './scale';

export interface TrendValue {
  readonly label: string;
  /** Short label for the axis. */
  readonly tick: string;
  readonly value: number;
}

const compact = new Intl.NumberFormat('fr-FR', { notation: 'compact', maximumFractionDigits: 1 });

/** One measure over time: its total, then a curve read with the pointer, a finger or the arrow keys. */
@Component({
  selector: 'app-trend-chart',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: `
    :host {
      --line: var(--kb-plum-500);

      display: grid;
      gap: 0.25rem;
      min-width: 0;
      padding: 1.25rem;
      border: 1px solid var(--kb-border);
      border-radius: var(--radius-lg);
      background: var(--kb-card);
      box-shadow: var(--shadow-soft);
    }
    :host-context([data-theme='dark']) {
      --line: var(--kb-plum-400);
    }
    h3 {
      margin: 0;
      font-size: var(--fs-md);
      font-weight: 600;
      color: var(--kb-ink-muted);
    }
    .total {
      font-size: 1.5rem;
      font-weight: 700;
      color: var(--kb-ink);
    }
    .readout {
      min-height: 1.5em;
      font-size: var(--fs-sm);
      color: var(--kb-ink-muted);

      strong {
        color: var(--kb-ink);
      }
    }
    .frame {
      display: grid;
      grid-template-columns: 2.75rem minmax(0, 1fr);
      gap: 0.375rem 0.5rem;
      margin-top: 0.5rem;
    }
    .y,
    .x {
      position: relative;
      font-size: var(--fs-2xs);
      color: var(--kb-ink-muted);

      span {
        position: absolute;
        white-space: nowrap;
      }
    }
    .y span {
      right: 0;
      transform: translateY(-50%);
    }
    .x {
      grid-column: 2;
      height: 1rem;
    }
    .plot {
      position: relative;
      height: 9rem;
      border-radius: 0.25rem;
      cursor: crosshair;
      touch-action: pan-y;

      &:focus-visible {
        outline: 3px solid var(--kb-primary-400);
        outline-offset: 4px;
      }
    }
    .grid {
      position: absolute;
      inset-inline: 0;
      height: 1px;
      background: var(--kb-border);
    }
    svg {
      position: absolute;
      inset: 0;
      width: 100%;
      height: 100%;
      overflow: visible;
    }
    .area {
      fill: var(--line);
      opacity: 0.1;
    }
    .line {
      fill: none;
      stroke: var(--line);
      stroke-width: 2;
      stroke-linecap: round;
      stroke-linejoin: round;
      vector-effect: non-scaling-stroke;
    }
    .cross {
      position: absolute;
      inset-block: 0;
      width: 1px;
      background: var(--kb-ink-muted);
    }
    .dot {
      position: absolute;
      width: 0.75rem;
      height: 0.75rem;
      border: 2px solid var(--kb-card);
      border-radius: 50%;
      background: var(--line);
      transform: translate(-50%, -50%);
    }
  `,
  template: `
    <h3>{{ name() }}</h3>
    <p class="total">{{ format()(total()) }}</p>
    <p class="readout">
      <strong>{{ format()(values()[current()].value) }}</strong>
      · {{ text(current()) }}
    </p>
    <div class="frame">
      <div class="y" aria-hidden="true">
        @for (t of yTicks(); track t) {
          <span [style.top.%]="y(t)">{{ short(t) }}</span>
        }
      </div>
      <div
        class="plot"
        role="slider"
        tabindex="0"
        aria-valuemin="0"
        [attr.aria-label]="name() + ' : lire la courbe'"
        [attr.aria-valuemax]="values().length - 1"
        [attr.aria-valuenow]="current()"
        [attr.aria-valuetext]="text(current()) + ' : ' + format()(values()[current()].value)"
        (pointermove)="point($event)"
        (pointerdown)="point($event)"
        (pointerleave)="active.set(null)"
        (keydown)="move($event)"
        (blur)="active.set(null)"
      >
        @for (t of yTicks(); track t) {
          <div class="grid" [style.top.%]="y(t)"></div>
        }
        <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
          <path class="area" [attr.d]="line() + 'L100,100L0,100Z'" />
          <path class="line" [attr.d]="line()" />
        </svg>
        @if (active() !== null) {
          <div class="cross" [style.left.%]="x(current())"></div>
        }
        <div
          class="dot"
          [style.left.%]="x(current())"
          [style.top.%]="y(values()[current()].value)"
        ></div>
      </div>
      <div class="x" aria-hidden="true">
        @for (i of xTicks(); track i) {
          <span [style.left.%]="x(i)" [style.transform]="'translateX(-' + x(i) + '%)'">{{
            values()[i].tick
          }}</span>
        }
      </div>
    </div>
  `,
})
export class TrendChart {
  readonly name = input.required<string>();
  /** At least two values, oldest first; the last one is still in progress. */
  readonly values = input.required<readonly TrendValue[]>();
  readonly format = input<(value: number) => string>((value) => value.toLocaleString('fr-FR'));

  /** The point being read, null when nobody is reading the curve. */
  protected readonly active = signal<number | null>(null);
  protected readonly current = computed(() => {
    const last = this.values().length - 1;
    return Math.min(this.active() ?? last, last);
  });
  protected readonly total = computed(() => this.values().reduce((sum, v) => sum + v.value, 0));
  private readonly top = computed(() => niceMax(Math.max(...this.values().map((v) => v.value))));
  protected readonly yTicks = computed(() => [this.top(), this.top() / 2, 0]);
  protected readonly xTicks = computed(() => tickIndexes(this.values().length, 5));
  protected readonly line = computed(() =>
    this.values()
      .map((v, i) => `${i === 0 ? 'M' : 'L'}${this.x(i)},${this.y(v.value)}`)
      .join(''),
  );

  protected x(index: number): number {
    return (index / (this.values().length - 1)) * 100;
  }

  protected y(value: number): number {
    return 100 - (value / this.top()) * 100;
  }

  protected short(value: number): string {
    return compact.format(value);
  }

  protected text(index: number): string {
    return this.values()[index].label + (index === this.values().length - 1 ? ' (en cours)' : '');
  }

  protected point(event: PointerEvent): void {
    const box = (event.currentTarget as HTMLElement).getBoundingClientRect();
    const ratio = Math.min(1, Math.max(0, (event.clientX - box.left) / box.width));
    this.active.set(Math.round(ratio * (this.values().length - 1)));
  }

  protected move(event: KeyboardEvent): void {
    const last = this.values().length - 1;
    const target: Record<string, number> = {
      ArrowLeft: this.current() - 1,
      ArrowDown: this.current() - 1,
      ArrowRight: this.current() + 1,
      ArrowUp: this.current() + 1,
      Home: 0,
      End: last,
    };
    if (event.key in target) {
      event.preventDefault();
      this.active.set(Math.min(last, Math.max(0, target[event.key])));
    }
  }
}
