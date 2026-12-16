import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { LucideBadgeCheck, LucideCalendarCheck, LucideCircleCheck } from '@lucide/angular';
import { BeautyScene } from '../beauty-scene/beauty-scene';

/**
 * Frame of the sign-in, sign-up and account-recovery pages: an illustrated plum panel (the promise of the service) next to
 * the form. On a phone the panel shrinks to a short banner above the form, so the form stays first.
 */
@Component({
  selector: 'app-auth-layout',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, BeautyScene, LucideBadgeCheck, LucideCalendarCheck, LucideCircleCheck],
  styles: `
    :host {
      display: block;
    }
    .auth-shell {
      display: grid;
      width: min(100% - 2rem, 72rem);
      margin-inline: auto;
      overflow: hidden;
      border: 1px solid var(--kb-border);
      border-radius: var(--radius-xl);
      background: var(--kb-card);
      box-shadow: var(--shadow-luxe);

      @media (min-width: 900px) {
        grid-template-columns: minmax(0, 0.95fr) minmax(0, 1.05fr);
        min-height: 40rem;
      }
    }

    /* ───── Illustrated panel ───── */
    .aside {
      position: relative;
      display: grid;
      align-content: space-between;
      gap: 1.5rem;
      padding: clamp(1.5rem, 4vw, 2.75rem);
      overflow: hidden;
      color: #fff;
      background: var(--kb-plum-gradient);
    }
    .logo {
      display: inline-flex;
      align-items: center;
      gap: 0.6rem;
      color: #fff;
      font-size: var(--fs-lg);
      font-weight: 700;
      text-decoration: none;
      justify-self: start;

      .mark {
        display: inline-grid;
        place-items: center;
        width: 2.5rem;
        height: 2.5rem;
        padding: 0.3rem;
        border-radius: var(--radius-sm);
        background: #fff;
      }
      .mark img {
        width: 100%;
        height: 100%;
        object-fit: contain;
      }
      em {
        font-style: normal;
        color: #f4ead9;
      }
    }
    .scene {
      position: relative;
      justify-self: center;
      width: min(100%, 22rem);
      aspect-ratio: 1;
    }
    .chip {
      position: absolute;
      display: inline-flex;
      align-items: center;
      gap: 0.4rem;
      padding: 0.45rem 0.8rem;
      border-radius: var(--radius-pill);
      background: rgb(255 255 255 / 94%);
      color: #3f0f52;
      font-size: var(--fs-xs);
      font-weight: 600;
      white-space: nowrap;

      svg {
        width: 0.95rem;
        height: 0.95rem;
        color: #6a2a85;
      }
    }
    .chip--rating {
      top: 12%;
      right: -2%;
    }
    .chip--booked {
      bottom: 10%;
      left: -4%;
    }
    .pitch h2 {
      margin-bottom: 0.75rem;
      color: #fff;
      font-size: var(--fs-h2);
    }
    .pitch h2 em {
      color: #f4ead9;
    }
    .points {
      display: grid;
      gap: 0.55rem;
      margin: 0;
      padding: 0;
      list-style: none;
      color: rgb(255 255 255 / 88%);

      li {
        display: flex;
        align-items: center;
        gap: 0.55rem;
      }
      svg {
        flex-shrink: 0;
        width: 1.1rem;
        height: 1.1rem;
        color: #dcbb85;
      }
    }

    /* On a phone: a short banner, no illustration, the form right below. */
    @media (max-width: 899px) {
      .aside {
        gap: 0.75rem;
      }
      .scene,
      .points {
        display: none;
      }
      .pitch h2 {
        margin: 0;
        font-size: var(--fs-h3);
      }
    }
  `,
  template: `
    <section class="auth-page" [attr.aria-labelledby]="labelledBy()">
      <div class="auth-shell">
        <div class="aside">
          <a class="logo" routerLink="/" aria-label="Keke Beauty — accueil">
            <span class="mark"
              ><img src="/brand/logo-mark.png" alt="" width="40" height="40" decoding="async"
            /></span>
            <span>Keke <em>Beauty</em></span>
          </a>

          <div class="scene" aria-hidden="true">
            <app-beauty-scene />
            <span class="chip chip--rating"
              ><svg lucideBadgeCheck aria-hidden="true"></svg> Salons vérifiés</span
            >
            <span class="chip chip--booked"
              ><svg lucideCalendarCheck aria-hidden="true"></svg> Rendez-vous confirmé</span
            >
          </div>

          <div class="pitch">
            <h2>
              {{ title() }} <em>{{ accent() }}</em>
            </h2>
            <ul class="points">
              @for (point of points(); track point) {
                <li><svg lucideCircleCheck aria-hidden="true"></svg>{{ point }}</li>
              }
            </ul>
          </div>
        </div>

        <div class="auth-card">
          <ng-content />
        </div>
      </div>
    </section>
  `,
})
export class AuthLayout {
  /** Id of the page heading, which names the page region. */
  readonly labelledBy = input.required<string>();
  readonly title = input('Votre beauté,');
  readonly accent = input('à deux pas.');
  readonly points = input<readonly string[]>([
    'Des salons, spas et ongleries vérifiés à Abidjan',
    'Réservation en ligne, confirmation immédiate',
    'Rappels, fidélité et cartes cadeaux',
  ]);
}
