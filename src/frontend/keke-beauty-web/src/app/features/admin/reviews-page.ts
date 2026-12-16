import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject, resource, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { AdminApiService, type AdminReview } from '../../core/admin/admin-api.service';
import { problemMessage } from '../../core/auth/auth.models';
import { StarRating } from '../../shared/star-rating/star-rating';
import { ReasonForm } from './shared/reason-form';

/** `/admin/avis` — moderation: hide an abusive review, with a reason kept in the audit log, or put it back online. */
@Component({
  selector: 'app-reviews-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, FormsModule, ReasonForm, RouterLink, StarRating],
  styles: `
    .head {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 0.5rem 1rem;
    }
    .comment {
      white-space: pre-line;
    }
    .photos {
      display: flex;
      flex-wrap: wrap;
      gap: 0.5rem;

      img {
        width: 5rem;
        height: 5rem;
        border-radius: var(--radius-sm);
        object-fit: cover;
      }
    }
  `,
  template: `
    <div class="container admin-page">
      <div>
        <p class="eyebrow">Administration</p>
        <h1>Avis</h1>
        <p class="auth-lead">
          Un avis masqué disparaît de la fiche du salon et de sa note. Une mauvaise note sincère
          n'est pas un abus.
        </p>
      </div>

      <form class="admin-filters" (ngSubmit)="search()">
        <label>
          Recherche
          <input class="admin-input" name="q" [(ngModel)]="q" placeholder="Salon ou commentaire" />
        </label>
        <label>
          Statut
          <select class="admin-input" name="status" [(ngModel)]="status">
            <option value="">Tous</option>
            <option value="Published">En ligne</option>
            <option value="Hidden">Masqués</option>
          </select>
        </label>
        <button type="submit" class="btn btn-primary">Rechercher</button>
      </form>

      @if (message(); as text) {
        <p role="status" class="badge" data-tone="ok">{{ text }}</p>
      }
      @if (error(); as text) {
        <p class="form-error" role="alert">{{ text }}</p>
      }

      @if (reviews.hasValue()) {
        @let result = reviews.value();
        @for (r of result.items; track r.id) {
          <article class="admin-card" [attr.aria-label]="r.authorName + ', ' + r.establishmentName">
            <div class="head">
              <h2>
                <a class="link" [routerLink]="['/etablissements', r.establishmentSlug]">{{
                  r.establishmentName
                }}</a>
              </h2>
              <span class="badge" [attr.data-tone]="r.status === 'Hidden' ? 'bad' : 'ok'">{{
                r.status === 'Hidden' ? 'Masqué' : 'En ligne'
              }}</span>
            </div>
            <p class="head">
              <app-star-rating [average]="r.rating" [count]="1" [showText]="false" />
              <span class="visually-hidden">{{ r.rating }} étoile(s) sur 5</span>
              <span>{{ r.authorName }} · {{ r.createdAt | date: 'dd/MM/yyyy' }}</span>
            </p>
            <p class="comment">{{ r.comment || 'Sans commentaire.' }}</p>
            @if (r.photos.length > 0) {
              <div class="photos">
                @for (photo of r.photos; track photo.id) {
                  <img
                    [src]="photo.thumbUrl ?? photo.url"
                    alt="Photo jointe à l’avis"
                    loading="lazy"
                  />
                }
              </div>
            }
            @if (r.replyText) {
              <p><strong>Réponse du salon :</strong> {{ r.replyText }}</p>
            }
            @if (r.hiddenReason) {
              <p><strong>Motif :</strong> {{ r.hiddenReason }}</p>
            }

            @if (hiding() === r.id) {
              <app-reason-form
                label="Motif du masquage"
                confirmLabel="Masquer l’avis"
                [max]="300"
                [busy]="busy()"
                (confirmed)="hide(r, $event)"
                (cancelled)="hiding.set(null)"
              />
            } @else {
              <div class="row-actions">
                @if (r.status === 'Hidden') {
                  <button
                    type="button"
                    class="btn btn-ghost btn-sm"
                    [disabled]="busy()"
                    (click)="restore(r)"
                  >
                    Remettre en ligne
                  </button>
                } @else {
                  <button type="button" class="btn btn-ghost btn-sm" (click)="hiding.set(r.id)">
                    Masquer…
                  </button>
                }
              </div>
            }
          </article>
        } @empty {
          <p class="hint">Aucun avis ne correspond.</p>
        }
        <div class="pager">
          <button
            type="button"
            class="btn btn-ghost btn-sm"
            [disabled]="page() <= 1"
            (click)="go(-1)"
          >
            Précédent
          </button>
          <span>Page {{ result.page }} · {{ result.total }} avis</span>
          <button
            type="button"
            class="btn btn-ghost btn-sm"
            [disabled]="result.page * result.pageSize >= result.total"
            (click)="go(1)"
          >
            Suivant
          </button>
        </div>
      } @else if (reviews.error()) {
        <p class="form-error" role="alert">Impossible de charger les avis.</p>
      } @else {
        <p role="status">Chargement…</p>
      }
    </div>
  `,
})
export class ReviewsPage {
  private readonly api = inject(AdminApiService);

  protected q = '';
  protected status = '';
  private readonly filter = signal({ q: '', status: '' });
  protected readonly page = signal(1);
  protected readonly hiding = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly message = signal('');
  protected readonly error = signal('');

  protected readonly reviews = resource({
    params: () => ({ ...this.filter(), page: this.page() }),
    loader: ({ params }) => this.api.reviews(params),
  });

  protected search(): void {
    this.page.set(1);
    this.filter.set({ q: this.q.trim(), status: this.status });
  }

  protected go(step: number): void {
    this.page.update((page) => Math.max(1, page + step));
  }

  protected hide(review: AdminReview, reason: string): Promise<void> {
    return this.run(() => this.api.hideReview(review.id, reason), 'Avis masqué.');
  }

  protected restore(review: AdminReview): Promise<void> {
    return this.run(() => this.api.restoreReview(review.id), 'Avis remis en ligne.');
  }

  private async run(action: () => Promise<void>, done: string): Promise<void> {
    this.busy.set(true);
    this.message.set('');
    this.error.set('');
    try {
      await action();
      this.hiding.set(null);
      this.message.set(done);
      this.reviews.reload();
    } catch (error) {
      this.error.set(problemMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
