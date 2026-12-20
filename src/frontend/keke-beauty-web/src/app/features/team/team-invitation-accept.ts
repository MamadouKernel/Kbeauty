import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { problemMessage } from '../../core/auth/auth.models';
import { AuthService } from '../../core/auth/auth.service';
import { TeamService } from '../../core/team/team.service';

/**
 * `/team/invitation?token=…` — the link sent by e-mail. The guard sends a signed-out visitor to sign-in first and brings her back here.
 * Accepting links her account to the resource only if the account has the invited e-mail address.
 */
@Component({
  selector: 'app-team-invitation-accept',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  styles: `
    .page {
      display: grid;
      gap: 1.25rem;
      max-width: 36rem;
      padding-block: clamp(1.5rem, 4vw, 3rem);
    }
    h1,
    p {
      margin: 0;
    }
  `,
  template: `
    <div class="container page">
      <p class="eyebrow">Équipe</p>
      <h1>Invitation à rejoindre une <em>équipe</em></h1>

      @if (!token()) {
        <p class="form-error" role="alert">
          Ce lien d'invitation est incomplet. Ouvrez le lien reçu par e-mail en entier.
        </p>
      } @else if (accepted()) {
        <p class="badge" data-tone="ok" role="status">
          Invitation acceptée : vous êtes maintenant collaboratrice.
        </p>
        <a class="btn btn-primary" routerLink="/equipe">Voir mon planning</a>
      } @else {
        <p class="hint">
          Acceptez avec le compte créé avec l'adresse e-mail à laquelle l'invitation a été envoyée.
        </p>
        @if (error()) {
          <p class="form-error" role="alert">{{ error() }}</p>
        }
        <button class="btn btn-primary" type="button" [disabled]="busy()" (click)="accept()">
          Accepter l'invitation
        </button>
      }
    </div>
  `,
})
export class TeamInvitationAccept {
  private readonly route = inject(ActivatedRoute);
  private readonly team = inject(TeamService);
  private readonly auth = inject(AuthService);

  protected readonly token = signal(this.route.snapshot.queryParamMap.get('token') ?? '');
  protected readonly busy = signal(false);
  protected readonly accepted = signal(false);
  protected readonly error = signal('');

  protected async accept(): Promise<void> {
    this.busy.set(true);
    this.error.set('');
    try {
      await this.team.acceptInvitation(this.token());
      // The staff role is read from the session: refresh it so the planning is reachable right away.
      await this.auth.refresh();
      this.accepted.set(true);
    } catch (error) {
      this.error.set(problemMessage(error));
    } finally {
      this.busy.set(false);
    }
  }
}
