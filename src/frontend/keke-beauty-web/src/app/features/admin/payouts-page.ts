import { DatePipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  resource,
  signal,
} from '@angular/core';
import { AuthService } from '../../core/auth/auth.service';
import {
  AdminApiService,
  ManualPayoutPreview,
  ManualPayoutRun,
  Payout,
  PayoutApproval,
  Refund,
} from '../../core/admin/admin-api.service';
import { problemMessage } from '../../core/auth/auth.models';
import { formatMoney } from '../../core/format/format';
import { ReasonForm } from './shared/reason-form';

const PAYOUT_LABELS: Record<string, string> = {
  Pending: 'En cours',
  Succeeded: 'Versé',
  Failed: 'Échec',
};

const REFUND_LABELS: Record<string, string> = {
  RefundPending: 'En cours',
  Refunded: 'Remboursé',
  RefundFailed: 'Échec',
};

/** The rules a SuperAdmin override can bypass, by the code the API sends. Disputes are not in the list: they are never overridden. */
const OVERRIDE_LABELS: Record<string, string> = {
  retention_window: 'délai de sécurité après le rendez-vous',
  below_minimum: 'montant minimum de reversement',
};

/** `/admin/reversements` — what the platform pays the partners and the refunds owed to clients (PRD PAY-04, PAY-05). */
@Component({
  selector: 'app-payouts-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, ReasonForm],
  template: `
    <div class="container admin-page">
      <div>
        <p class="eyebrow">Administration</p>
        <h1>Reversements et remboursements</h1>
      </div>

      @if (message(); as text) {
        <p role="status" class="badge" data-tone="ok">{{ text }}</p>
      }
      @if (error(); as text) {
        <p class="form-error" role="alert">{{ text }}</p>
      }

      <section class="admin-card" aria-labelledby="payouts-title">
        <h2 id="payouts-title">Reversements aux établissements</h2>
        <div class="admin-filters">
          <button
            type="button"
            class="btn btn-primary"
            [disabled]="busy() || forcing() !== null"
            (click)="runPayouts()"
          >
            Lancer les reversements dus
          </button>
          @if (isSuperAdmin()) {
            <button
              type="button"
              class="btn btn-ghost"
              [disabled]="busy() || forcing() !== null"
              (click)="startForce()"
            >
              Forcer le versement
            </button>
          }
        </div>
        <p>
          Chaque établissement reçoit le montant des rendez-vous honorés et payés en ligne, diminué
          de la commission de la plateforme, sur le compte Mobile Money enregistré. Les mêmes règles
          que le versement automatique s'appliquent : délai de sécurité après le rendez-vous,
          montant minimum, litiges ouverts exclus. Le reversement réel n'est possible qu'avec un
          compte WiniPayer de production.
        </p>

        @if (forcing() === 'reason') {
          <p>
            Versement forcé : il ignore le délai de sécurité et le montant minimum. Un litige ouvert
            n'est jamais versé.
          </p>
          <app-reason-form
            label="Motif du versement forcé (obligatoire, conservé dans le journal d'audit)"
            confirmLabel="Voir le montant exact"
            [max]="500"
            [busy]="busy()"
            (confirmed)="previewForce($event)"
            (cancelled)="cancelForce()"
          />
        }

        @if (forcing() === 'confirm' && forcePreview(); as preview) {
          <div class="admin-card" aria-labelledby="force-title">
            <h3 id="force-title">Versement forcé</h3>
            <p>
              Montant exact : <strong>{{ formatMoney(preview.total) }}</strong> pour
              {{ preview.lines.length }} établissement(s).
            </p>
            @if (preview.lines.length > 0) {
              <ul>
                @for (line of preview.lines; track line.establishmentId) {
                  <li>
                    {{ line.establishmentName }} : {{ formatMoney(line.amount) }}.
                    @if (line.overridden.length > 0) {
                      Règle contournée : {{ overriddenLabels(line.overridden) }}.
                    } @else {
                      Aucune règle à contourner.
                    }
                  </li>
                }
              </ul>
            } @else {
              <p>Aucun montant à verser.</p>
            }
            @if (preview.held.length > 0) {
              <p>Restera retenu, même en forçant :</p>
              <ul>
                @for (h of preview.held; track h.establishmentId + h.rule) {
                  <li>{{ h.establishmentName }} — {{ formatMoney(h.amount) }} : {{ h.reason }}</li>
                }
              </ul>
            }
            <div class="admin-filters">
              <button
                type="button"
                class="btn btn-primary"
                [disabled]="busy()"
                (click)="confirmForce()"
              >
                Confirmer le versement forcé
              </button>
              <button
                type="button"
                class="btn btn-ghost"
                [disabled]="busy()"
                (click)="cancelForce()"
              >
                Annuler
              </button>
            </div>
          </div>
        }

        @if (approvals.hasValue() && approvals.value().length > 0) {
          <div aria-live="polite">
            <h3>Demandes en attente d'approbation</h3>
            <ul>
              @for (a of approvals.value(); track a.id) {
                <li>
                  {{
                    a.kind === 'GlobalRun'
                      ? 'Lancement global'
                      : a.kind === 'CollaboratorRun'
                        ? a.collaboratorName + ' (' + a.establishmentName + ')'
                        : a.establishmentName
                  }}
                  :
                  {{ formatMoney(a.amount) }}, demandé le
                  {{ a.requestedAt | date: 'dd/MM/yyyy HH:mm' }}
                  @if (a.forced) {
                    (versement forcé)
                  }
                  @if (!a.canDecide) {
                    <small>Votre demande : un autre administrateur doit l'approuver.</small>
                  } @else if (canApprove()) {
                    <div class="admin-filters">
                      <button
                        type="button"
                        class="btn btn-primary btn-sm"
                        [disabled]="busy()"
                        (click)="approve(a)"
                      >
                        Approuver
                      </button>
                      <button
                        type="button"
                        class="btn btn-ghost btn-sm"
                        [disabled]="busy()"
                        (click)="pendingRejection.set(a)"
                      >
                        Rejeter
                      </button>
                    </div>
                  } @else {
                    <small>Seuls un comptable ou le super administrateur peuvent approuver.</small>
                  }
                </li>
              }
            </ul>
          </div>
        }
        @if (pendingRejection(); as request) {
          <p>
            Rejeter la demande de <strong>{{ formatMoney(request.amount) }}</strong> ? Le motif est
            conservé dans le journal d'audit.
          </p>
          <app-reason-form
            label="Motif du rejet (obligatoire)"
            confirmLabel="Rejeter la demande"
            [max]="500"
            [busy]="busy()"
            (confirmed)="reject(request, $event)"
            (cancelled)="pendingRejection.set(null)"
          />
        }

        @if (lastRun(); as run) {
          <div aria-live="polite">
            <h3>Dernier lancement</h3>
            <p>{{ run.paid.length }} reversement(s) effectué(s).</p>
            @if (run.held.length > 0) {
              <p>Sommes retenues et raison :</p>
              <ul>
                @for (h of run.held; track h.establishmentId + h.rule) {
                  <li>{{ h.establishmentName }} — {{ formatMoney(h.amount) }} : {{ h.reason }}</li>
                }
              </ul>
            } @else {
              <p>Aucune somme retenue.</p>
            }
          </div>
        }

        @if (payouts.hasValue()) {
          @if (payouts.value().length === 0) {
            <p>Aucun reversement pour l'instant.</p>
          } @else {
            <div class="table-scroll">
              <table class="admin-table">
                <thead>
                  <tr>
                    <th scope="col">Date</th>
                    <th scope="col">Établissement</th>
                    <th scope="col">Montant</th>
                    <th scope="col">Compte</th>
                    <th scope="col">État</th>
                  </tr>
                </thead>
                <tbody>
                  @for (p of payouts.value(); track p.id) {
                    <tr>
                      <td>{{ p.createdAt | date: 'dd/MM/yyyy HH:mm' }}</td>
                      <td>{{ p.establishmentName }}</td>
                      <td>{{ money(p) }}</td>
                      <td>{{ p.operator }} {{ p.accountMasked }}</td>
                      <td>
                        <span class="badge" [attr.data-tone]="payoutTone(p)">{{
                          payoutLabel(p)
                        }}</span>
                        @if (p.error) {
                          <br />
                          <small>{{ p.error }}</small>
                        }
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        } @else if (payouts.error()) {
          <p class="form-error" role="alert">Impossible de charger les reversements.</p>
        } @else {
          <p role="status">Chargement…</p>
        }
      </section>

      <section class="admin-card" aria-labelledby="refunds-title">
        <h2 id="refunds-title">Remboursements des clients</h2>
        <p>
          Un rendez-vous annulé à temps est remboursé automatiquement. Si le remboursement échoue,
          relancez-le ou, s'il a été fait à la main, saisissez sa référence.
        </p>
        @if (refunds.hasValue()) {
          @if (refunds.value().length === 0) {
            <p>Aucun remboursement.</p>
          } @else {
            <div class="table-scroll">
              <table class="admin-table">
                <thead>
                  <tr>
                    <th scope="col">Date</th>
                    <th scope="col">Établissement</th>
                    <th scope="col">Montant</th>
                    <th scope="col">État</th>
                    <th scope="col"><span class="visually-hidden">Actions</span></th>
                  </tr>
                </thead>
                <tbody>
                  @for (r of refunds.value(); track r.id) {
                    <tr>
                      <td>{{ r.createdAt | date: 'dd/MM/yyyy HH:mm' }}</td>
                      <td>{{ r.establishmentName }}</td>
                      <td>{{ money(r) }}</td>
                      <td>
                        <span class="badge" [attr.data-tone]="refundTone(r)">{{
                          refundLabel(r)
                        }}</span>
                        @if (r.error) {
                          <br />
                          <small>{{ r.error }}</small>
                        }
                      </td>
                      <td>
                        @if (r.status === 'RefundFailed') {
                          <button
                            type="button"
                            class="btn btn-ghost btn-sm"
                            [disabled]="busy()"
                            (click)="retry(r)"
                          >
                            Relancer
                          </button>
                        }
                        @if (r.status === 'RefundFailed') {
                          <button
                            type="button"
                            class="btn btn-ghost btn-sm"
                            [disabled]="busy()"
                            (click)="pendingRefund.set(r)"
                          >
                            Marquer remboursé
                          </button>
                        }
                      </td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        } @else if (refunds.error()) {
          <p class="form-error" role="alert">Impossible de charger les remboursements.</p>
        } @else {
          <p role="status">Chargement…</p>
        }
        @if (pendingRefund(); as refund) {
          <p>
            Confirmer le remboursement de <strong>{{ money(refund) }}</strong> pour le rendez-vous
            chez {{ refund.establishmentName }} ? Le remboursement sera enregistré comme effectué.
          </p>
          <app-reason-form
            label="Référence du remboursement effectué à la main"
            confirmLabel="Confirmer le remboursement"
            [max]="120"
            [busy]="busy()"
            (confirmed)="markDone(refund, $event)"
            (cancelled)="pendingRefund.set(null)"
          />
        }
      </section>

      <section class="admin-card" aria-labelledby="collab-title">
        <h2 id="collab-title">Versements aux collaboratrices</h2>
        <p>
          Les pourboires payés en ligne et les commissions avancées par la plateforme, versés par
          mobile money à la demande des établissements.
        </p>
        @if (collaboratorPayouts.hasValue()) {
          @if (collaboratorPayouts.value().length === 0) {
            <p>Aucun versement pour l'instant.</p>
          } @else {
            <div class="table-scroll">
              <table class="admin-table">
                <thead>
                  <tr>
                    <th scope="col">Date</th>
                    <th scope="col">Collaboratrice</th>
                    <th scope="col">Établissement</th>
                    <th scope="col">Commissions</th>
                    <th scope="col">Pourboires</th>
                    <th scope="col">Total</th>
                    <th scope="col">État</th>
                  </tr>
                </thead>
                <tbody>
                  @for (c of collaboratorPayouts.value(); track c.id) {
                    <tr>
                      <td>{{ c.createdAt | date: 'dd/MM/yyyy HH:mm' }}</td>
                      <td>{{ c.collaboratorName }}</td>
                      <td>{{ c.establishmentName }}</td>
                      <td>
                        {{ money({ amount: c.commissionAmount, currencyCode: c.currencyCode }) }}
                      </td>
                      <td>{{ money({ amount: c.tipAmount, currencyCode: c.currencyCode }) }}</td>
                      <td>{{ money(c) }}</td>
                      <td>{{ c.status }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            </div>
          }
        } @else if (collaboratorPayouts.error()) {
          <p class="form-error" role="alert">Impossible de charger les versements.</p>
        } @else {
          <p role="status">Chargement…</p>
        }
      </section>
    </div>
  `,
})
export class PayoutsPage {
  private readonly api = inject(AdminApiService);
  private readonly auth = inject(AuthService);

  protected readonly formatMoney = formatMoney;
  /** Only a SuperAdmin sees the override. The server refuses it for anyone else with 403. */
  protected readonly isSuperAdmin = computed(
    () => this.auth.user()?.roles.includes('SuperAdmin') ?? false,
  );

  /** Only a SuperAdmin or an AdminAccountant decides a request; the server enforces it too. */
  protected readonly canApprove = computed(() => {
    const roles = this.auth.user()?.roles ?? [];
    return roles.includes('SuperAdmin') || roles.includes('AdminAccountant');
  });
  /** The pending request whose rejection reason is being typed, if any. */
  protected readonly pendingRejection = signal<PayoutApproval | null>(null);

  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly message = signal<string | null>(null);
  /** The refund whose reference is being typed in the inline form, if any. */
  protected readonly pendingRefund = signal<Refund | null>(null);
  /** The override steps: the reason is asked first, then the exact amount is shown for confirmation. */
  protected readonly forcing = signal<'reason' | 'confirm' | null>(null);
  protected readonly forceReason = signal('');
  protected readonly forcePreview = signal<ManualPayoutPreview | null>(null);
  /** What the last normal or forced run paid and held. */
  protected readonly lastRun = signal<ManualPayoutRun | null>(null);
  protected readonly payouts = resource({ loader: () => this.api.payouts() });
  protected readonly approvals = resource({ loader: () => this.api.payoutApprovals() });
  protected readonly refunds = resource({ loader: () => this.api.refunds() });
  protected readonly collaboratorPayouts = resource({
    loader: () => this.api.collaboratorPayouts(),
  });

  protected money(item: { amount: number; currencyCode: string }): string {
    return formatMoney(item.amount, item.currencyCode);
  }

  protected overriddenLabels(codes: readonly string[]): string {
    return codes.map((code) => OVERRIDE_LABELS[code] ?? code).join(', ');
  }

  protected payoutLabel(payout: Payout): string {
    return PAYOUT_LABELS[payout.status] ?? payout.status;
  }

  protected payoutTone(payout: Payout): string {
    return payout.status === 'Succeeded' ? 'ok' : payout.status === 'Failed' ? 'bad' : 'warn';
  }

  protected refundLabel(refund: Refund): string {
    return REFUND_LABELS[refund.status] ?? refund.status;
  }

  protected refundTone(refund: Refund): string {
    return refund.status === 'Refunded' ? 'ok' : refund.status === 'RefundFailed' ? 'bad' : 'warn';
  }

  protected runPayouts(): Promise<void> {
    const confirmed = window.confirm(
      'Lancer les reversements dus ? Les montants seront envoyés tout de suite sur les comptes Mobile Money des établissements. Cette action ne peut pas être annulée.',
    );
    if (!confirmed) {
      return Promise.resolve();
    }
    return this.run(async () => {
      const outcome = await this.api.runPayouts();
      if (isPayoutApproval(outcome)) {
        return APPROVAL_SENT;
      }
      this.lastRun.set(outcome);
      return summarize(outcome);
    });
  }

  protected startForce(): void {
    this.message.set(null);
    this.error.set(null);
    this.forcePreview.set(null);
    this.forcing.set('reason');
  }

  protected cancelForce(): void {
    this.forcing.set(null);
    this.forcePreview.set(null);
    this.forceReason.set('');
  }

  /** Reads what the forced run would pay. Nothing is moved until the SuperAdmin confirms. */
  protected previewForce(reason: string): Promise<void> {
    return this.run(async () => {
      this.forceReason.set(reason);
      this.forcePreview.set(await this.api.previewPayouts(true, reason));
      this.forcing.set('confirm');
      return '';
    });
  }

  protected confirmForce(): Promise<void> {
    return this.run(async () => {
      const outcome = await this.api.runPayouts({ force: true, reason: this.forceReason() });
      this.cancelForce();
      if (isPayoutApproval(outcome)) {
        return APPROVAL_SENT;
      }
      this.lastRun.set(outcome);
      return `${summarize(outcome)} (versement forcé, journalisé).`;
    });
  }

  /** Approves a request of another admin: the payout runs now, once. A refused transfer leaves the request pending. */
  protected approve(request: PayoutApproval): Promise<void> {
    const confirmed = window.confirm(
      `Approuver ce montant de ${formatMoney(request.amount)} ? Il sera envoyé tout de suite sur le compte Mobile Money. Cette action ne peut pas être annulée.`,
    );
    if (!confirmed) {
      return Promise.resolve();
    }
    return this.run(async () => {
      await this.api.approvePayout(request.id);
      return 'Demande approuvée : le reversement a été lancé.';
    });
  }

  protected reject(request: PayoutApproval, reason: string): Promise<void> {
    return this.run(async () => {
      await this.api.rejectPayout(request.id, reason);
      this.pendingRejection.set(null);
      return "Demande rejetée. Aucun montant n'a été versé.";
    });
  }

  protected retry(refund: Refund): Promise<void> {
    return this.run(async () => {
      await this.api.retryRefund(refund.id);
      return 'Remboursement relancé.';
    });
  }

  protected markDone(refund: Refund, reference: string): Promise<void> {
    return this.run(async () => {
      await this.api.markRefunded(refund.id, reference);
      this.pendingRefund.set(null);
      return 'Remboursement marqué comme effectué.';
    });
  }

  private async run(action: () => Promise<string>): Promise<void> {
    this.busy.set(true);
    this.error.set(null);
    this.message.set(null);
    try {
      this.message.set(await action());
    } catch (e) {
      this.error.set(problemMessage(e));
    } finally {
      this.busy.set(false);
      this.payouts.reload();
      this.refunds.reload();
      this.approvals.reload();
    }
  }
}

const APPROVAL_SENT =
  "Demande envoyée : un autre administrateur doit l'approuver avant tout virement.";

function isPayoutApproval(value: ManualPayoutRun | PayoutApproval): value is PayoutApproval {
  return 'canDecide' in value;
}

function summarize(report: ManualPayoutRun): string {
  const paid =
    report.paid.length === 0
      ? 'Aucun reversement effectué.'
      : `${report.paid.length} reversement(s) lancé(s), ${formatMoney(report.total)} au total.`;
  return report.held.length === 0
    ? paid
    : `${paid} ${report.held.length} somme(s) retenue(s), voir le détail ci-dessous.`;
}
