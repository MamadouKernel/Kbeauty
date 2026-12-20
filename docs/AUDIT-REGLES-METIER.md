# Audit des règles métier par rôle — Keke Beauty

**Date :** 2026-12-20 · **Branche :** `v1.0.1` · **Statut :** audit en lecture seule, aucun fichier de code modifié.

## 1. Périmètre et méthode

- Rôles audités : **Client**, **PartnerOwner** (propriétaire de salon), **PartnerStaff** (collaboratrice), **SuperAdmin**, **Admin**, **AdminKyc**, **AdminSupport**, **AdminAccountant**, plus un volet **transverse** (authentification, dormance, confidentialité, notifications, paiements, limites de débit).
- Source de vérité : le code (`src/backend/src`), contrôlé par lecture des fichiers. La documentation (`PRD_Keke_Beauty.md`, `docs/ETAT-DES-FONCTIONNALITES.md`, `specs/*`) sert de référence de comparaison.
- Chaque règle porte un identifiant (CLI-, PO-, PS-, SA-, AD-, TR-) et une preuve `fichier:ligne`.
- **Limites :** le front Angular n'a pas été audité (les règles sont classées « serveur » quand elles sont appliquées dans l'API). Les tests n'ont pas été exécutés. Les points non vérifiés sont listés en section 6.

Légende d'application : **S** = serveur (API ou domaine), **F** = front seulement, **A** = absente.

## 2. Matrice des rôles

| Rôle | Accès / politique | Création du compte | 2FA |
|---|---|---|---|
| Client | Authentifié, endpoints « client » | Libre-service (inscription) | Facultatif (ouverture de session sur mot de passe seul) |
| PartnerOwner | Politique `Partner` | Libre-service, puis KYC du salon | Obligatoire |
| PartnerStaff | Politique `Staff` (`/api/v1/team`) | Jamais en libre-service : rattachée par le propriétaire | Obligatoire |
| SuperAdmin | Politique `SuperAdmin` | Créé au démarrage (seeder), jamais par API | Obligatoire |
| Admin | Politiques `AdminConfig` + `Admin` | Accordé par le SuperAdmin | Obligatoire |
| AdminKyc | Politiques `AdminKyc` / `AdminModeration` | Accordé par le SuperAdmin | Obligatoire |
| AdminSupport | Politiques `AdminSupport` / `AdminModeration` | Accordé par le SuperAdmin | Obligatoire |
| AdminAccountant | Politique `AdminFinance` | Accordé par le SuperAdmin | Obligatoire |

Sources : `src/backend/src/Modules/KekeBeauty.Modules.Identity/Domain/User.cs:6-24`, `src/backend/src/Modules/KekeBeauty.Modules.Identity/IdentityModule.cs:150-160`.

---

## 3. Règles par rôle

Chemins des preuves relatifs à `src/backend/src/`.

### 3.1 Client (CLI-)

**Réservation**
- CLI-06 — Réservation seulement si l'établissement est actif, réservation ouverte et autorisée. `KekeBeauty.Infrastructure/Scheduling/AvailabilityService.cs:46,129` (S)
- CLI-07 — Délai minimum 120 min, horizon 60 jours, appliqués au calcul des créneaux et à la création. `Modules/KekeBeauty.Modules.Catalog/Domain/Establishment.cs:64-65`, `Modules/KekeBeauty.Modules.Scheduling/Domain/SlotCalculator.cs:40-41`, `KekeBeauty.Infrastructure/Scheduling/BookingService.cs:69` (S)
- CLI-08 — Anti double réservation : revérification du créneau puis insertion avec essai des ressources libres. `Scheduling/BookingService.cs:69-72,117-171` (S ; contrainte d'exclusion en base non vérifiée)
- CLI-09 — Téléphone valide obligatoire, note limitée à 500 caractères. `BookingService.cs:50-59` (S)
- CLI-10 — Demande en `Pending` (ou `Confirmed` si confirmation automatique), expiration à 24 h. `BookingService.cs:113,133`, `Scheduling/AppointmentWorkflow.cs:42` (S)
- CLI-11 — Maximum **4 RDV par jour et par cliente** dans un établissement (codé en dur, non documenté). `BookingService.cs:96` (S)
- CLI-12 — Plafond mensuel de RDV selon la formule de l'établissement. `BookingService.cs:76-86` (S)

**Annulation, reprogrammation, retard**
- CLI-13 — Annulation libre jusqu'à `CancelLimitMinutes` (120 min par défaut) ; au-delà, refus sauf frais de tardive acceptés. `BookingService.cs:215-266`, `Establishment.cs:66` (S)
- CLI-14 — Reprogrammation : 2 déplacements maximum, même délai limite, nouveau créneau revérifié (limite non documentée). `BookingService.cs:272,281-330` (S)
- CLI-15 — Proposition de reprogrammation : accepter ou refuser ; sans réponse avant le début proposé, annulation automatique. `BookingService.cs:407-467`, `Scheduling/AppointmentMaintenance.cs:68` (S)
- CLI-16 — Signalement de retard de 10, 15 ou 30 min, une seule fois, dans la fenêtre [début − 3 h ; début + 30 min] (non documenté dans le PRD). `BookingService.cs:361-385` (S)

**Accès au soin, avis, pourboire, litige**
- CLI-17 — Pass QR : RDV `Confirmed` ou `Completed`, non en attente de paiement, valable jusqu'à fin + 6 h. `Scheduling/PassService.cs:37,52-57` (S)
- CLI-18 — Avis : seulement sur un RDV `Completed` du client, un seul par RDV, dans les 90 jours après la fin, note 1 à 5, commentaire 1 000 caractères max. `Reviews/EngagementService.cs:73-129` (S)
- CLI-19 — Photos d'avis : 4 maximum, sur son propre avis uniquement. `Reviews/ReviewPhotoService.cs:16,25,36` (S)
- CLI-20 — Liste publique des avis limitée aux établissements actifs, accès anonyme. `EngagementService.cs:139`, `KekeBeauty.Api/Endpoints/EngagementEndpoints.cs:14-21` (S)
- CLI-21 — Pourboire : entier de 100 à 100 000 XOF, une fois par RDV, RDV terminé. `Scheduling/CommissionService.cs:15-16,50-68`, `Billing/TipPaymentService.cs:35-46` (S)
- CLI-22 — Pourboire sans paiement en ligne : **enregistrement direct, sans contrôle de paiement** (voir CLI-E1). `CommissionService.cs:72-84`, `TipPaymentService.cs:38-43` (S)
- CLI-23 — Litige : description de 2 caractères minimum, RDV passé depuis moins de 7 jours, un seul litige par RDV. `Scheduling/DisputeService.cs:49,71-88` (S)
- CLI-24 — Favoris limités à 200 : message défini, application du plafond non relue. `Reviews/EngagementService.cs:22` (non vérifié)
- CLI-25 — Liste d'attente : date dans l'horizon de l'établissement. `Growth/WaitlistService.cs:51-64` (S)
- CLI-26 — Demande de groupe : 2 à 50 personnes, 24 h d'avance minimum, horizon de 365 jours, 5 demandes ouvertes maximum (non documenté). `Growth/GroupBookingService.cs:40-42,87,92` (S)
- CLI-27 — Cartes cadeaux et fidélité : débit jamais au-delà du solde, carte valable jusqu'à expiration. `Growth/GiftCardService.cs:175`, `Growth/BookingCreditService.cs:92,143` (S)

**Compte et données personnelles**
- CLI-28 — Notifications : lecture et marquage limités à l'utilisateur courant. `KekeBeauty.Api/Endpoints/NotificationEndpoints.cs:19-30` (S)
- CLI-29 — Export des données personnelles en JSON. `Infrastructure/Privacy/PrivacyService.cs:55-93` (S ; export incomplet, voir CLI-E3)
- CLI-30 — Suppression de compte : mot de passe requis, refusée si RDV à venir ou établissement actif ; anonymisation, purge des favoris, notifications, jetons et liste d'attente. `PrivacyService.cs:98-170` (S)
- CLI-31 — Accès anonyme : catalogue, géographie, annuaire, infos et disponibilités de réservation (limitées en débit), avis publics, formules, CGU, fichiers publics, webhooks. `KekeBeauty.Api/Endpoints/*.cs` (`AllowAnonymous`) (S)
- CLI-32 — Simulateur de paiement anonyme `/api/v1/dev/payments/.../simulate`, actif seulement si `Provider=Fake`, refusé en production. `KekeBeauty.Api/Endpoints/BillingEndpoints.cs:228-244`, `KekeBeauty.Api/Program.cs:162-164` (S)

### 3.2 PartnerOwner (PO-)

**Inscription et KYC du salon**
- PO-01 — Soumission : catégorie, horaires, photo et pièce du gérant (recto et verso) obligatoires, seulement depuis `Draft`. `PartnerSupport.cs:27-57`, `PartnerEstablishmentService.cs:281-293` (S)
- PO-02 — Pièce : 4 types, nom 3 à 150 caractères, numéro 4 à 30, expiration entre 1950 et +25 ans. `KycService.cs:21-42` (S)
- PO-03 — Identité modifiable seulement en `Draft`, `ChangesRequested` ou `Rejected`. `OnboardingEntities.cs:55`, `KycService.cs:50,72` (S)
- PO-04 — Documents en WebP, 10 Mo max, bucket privé, jamais renvoyés au partenaire. `PartnerKycEndpoints.cs:41-44`, `KycService.cs:77-86` (S)
- PO-05 — Décision admin : approbation exige identité en attente ou approuvée et recto/verso ; refus et demande de corrections exigent un commentaire (1 000 caractères max). `Partner/ReviewService.cs:143-148,170-197` (S)
- PO-06 — Effets : approuvé → salon `Active` ; refusé → `Rejected` ; corrections → `Draft`. `ReviewService.cs:186-197` (S)
- PO-07 — Purge des pièces : 365 jours par défaut (bornes 30 à 3 650), appliquée aux dossiers approuvés **et** refusés. `Partner/RetentionMaintenance.cs:36-40`, `Admin/AdminSettingsService.cs:30,61-63` (S)

**Profil, catalogue, forfaits, médias**
- PO-08 — Réglages de réservation : pas de 5, 10, 15, 20, 30 ou 60 min ; horizon 1 à 365 j ; délais 0 à 7 j ; frais tardifs 0 à 100 %. `Scheduling/AgendaService.cs:19,39-46` (S)
- PO-09 — Valeurs par défaut : délai minimum 120 min, horizon 60 j, pas 15 min, annulation client 120 min. `Establishment.cs:64-66,73` (S)
- PO-10 — Activer la réservation exige salon publié, prestation réservable, horaires, ressource active et formule avec réservation. `AgendaService.cs:49-60,333-354` (S)
- PO-11 — Prestations : nom 2 à 150, prix 0 à 10 000 000 XOF, durée 5 à 720 min, promo 0 à 90 %, 10 avantages max. `Scheduling/PartnerCatalogService.cs:17,243-275` (S)
- PO-12 — Plafond global de 100 prestations, en plus de la limite de la formule. `PartnerCatalogService.cs:15,119-127` (S)
- PO-13 — Forfait : 2 à 6 prestations simples distinctes du même salon, prix fixe ; une prestation incluse ne peut pas être supprimée. `PartnerCatalogService.cs:295-318,204-206`, `Search/Packages.cs:14-15` (S)
- PO-14 — Photos limitées par la formule : 5 (gratuit), 30 (premium). `PartnerMediaService.cs:34-38`, `ReferenceDataSeeder.cs:42,51` (S)
- PO-15 — Vidéos : fonction « vidéos » requise, quota par formule, MP4 ou WebM détectés par signature, 50 Mo max. `PartnerMediaService.cs:13,101-113`, `VideoSniffer.cs:18-32` (S)
- PO-16 — Ressources (employées ou postes) : 20 maximum. `ResourceService.cs:12,69` (S)

**Agenda et rendez-vous**
- PO-17 — Demande non traitée expire après 24 h (passage automatique à `Expired`). `AppointmentWorkflow.cs:42`, `AppointmentMaintenance.cs:62-65` (S)
- PO-18 — Machine à états et acteurs autorisés (partenaire, client, système). `Scheduling/AppointmentStateMachine.cs:13-29` (S)
- PO-19 — Refus : motif facultatif, 500 caractères max. `AgendaService.cs:123-124,390` (S)
- PO-20 — Proposition de reprogrammation : nouveau créneau recalculé avec délai, horizon et pas ; durée conservée. `AgendaService.cs:149-189`, `AvailabilityService.cs:189-194` (S)
- PO-21 — Reprogrammation sans réponse avant le début proposé → annulée par le système. `AppointmentMaintenance.cs:66-69` (S)
- PO-22 — `Confirmed` → `Completed` automatiquement à la fin du créneau. `AppointmentMaintenance.cs:70-73` (S)
- PO-23 — No-show : seulement après le début et 15 min de grâce, seulement depuis `Confirmed`. `AgendaService.cs:130-147`, `AppointmentStateMachine.cs:22` (S)
- PO-24 — Quota mensuel de RDV de la formule (1 à 100 000). `BookingService.cs:76-88`, `Billing/BillingService.cs:426` (S)
- PO-25 — Marquer payé : espèces seulement si acceptées ; Mobile Money avec référence de 3 à 60 caractères. `AgendaService.cs:264-311` (S)

**Abonnements et droits**
- PO-26 — Droits : seuls `Active` et `Trialing` donnent les droits de la formule, sinon formule gratuite. `Billing/EntitlementService.cs:13-29,45-49` (S)
- PO-27 — Impayé au-delà de 7 jours de grâce (paramétrable 0 à 30) : `PastDue`, réservation et mise en avant fermées ; RDV confirmés conservés. `Billing/BillingOptions.cs:57-58`, `Billing/BillingMaintenance.cs:72,143-168` (S)
- PO-28 — Essai : 0 à 90 jours, une seule fois par formule et établissement, sans paiement. `Billing/BillingService.Changes.cs:39-54,75`, `Billing/BillingEntities.cs:264` (S)
- PO-29 — Engagement : 12 mois par défaut, plage acceptée **1 à 36 mois** (le cahier des charges parle d'un an minimum). `Billing/BillingEntities.cs:252,262`, `Billing/BillingService.cs:419-420` (S)
- PO-30 — Résiliation : abonnement actif → effet à la fin d'engagement ; essai → annulation immédiate. `Billing/BillingService.cs:195-240` (S)
- PO-31 — Promotion d'abonnement : 0 à 90 % sur 1 à N factures. `Billing/BillingService.cs:414-416` (S)
- PO-32 — Relances : J-3, J0, J+3, J+7. `Notifications/NotificationTemplates.cs:48-51` (S)

**Finances**
- PO-33 — Commission des collaboratrices 0 à 100 %, arrondie à 2 décimales, figée à la fin du soin. `Scheduling/TeamService.cs:66-71`, `Scheduling/CommissionService.cs:94-105`, `Scheduling/AppointmentMaintenance.cs:102-106` (S)
- PO-34 — Pourboire : entier de 100 à 100 000 XOF, une seule fois, après soin terminé. `CommissionService.cs:15-16,58-68` (S)
- PO-35 — Frais d'annulation tardive : `ceil(total × %)`, plafonnés au montant payé en ligne ; refusés si aucun paiement en ligne. `Billing/AppointmentPaymentService.cs:61-62`, `Scheduling/BookingService.cs:228-236` (S)
- PO-36 — Versements : minimum 5 000 XOF par défaut (0 à 100 000), rétention 48 h (0 à 720), 4 tentatives espacées de 1 h, 4 h, 24 h. `Billing/BillingOptions.cs:74,77`, `Admin/PayoutSettingsService.cs:24-43`, `Billing/PayoutRules.cs:29-36` (S)
- PO-37 — Acompte 10 à 100 % (défaut 30 %) ; commission plateforme 0 à 30 %, réservée au SuperAdmin. `Billing/PayoutService.cs:108-109`, `Establishment.cs:78`, `Admin/AdminSettingsService.cs:67,108-110` (S)
- PO-38 — Litige ouvert dans les 7 jours après la fin, description 10 à 1 000 caractères, un seul par RDV ; suspend le versement. `Scheduling/DisputeService.cs:45-54,66-86` (S)
- PO-39 — Réponse du partenaire à un litige : 3 à 1 000 caractères. `DisputeService.cs:153-155` (S)
- PO-40 — Réponse à un avis publié : 600 caractères max, réécrivable. `EngagementService.cs:74,164-181` (S)

**Équipe**
- PO-41 — Affectation d'une collaboratrice par e-mail : compte actif, ni propriétaire ni admin ; le rôle `PartnerStaff` est ajouté **sans acceptation** (voir PS-E2). `TeamService.cs:53-96` (S)
- PO-42 — Démarrage d'un soin : fenêtre autour du créneau (2 h après la fin au plus tard) ; fin après une durée minimale. `TeamService.cs:20,192-233,294` (S)

### 3.3 PartnerStaff (PS-)

- PS-01 — Politique `Staff` exigée sur tous les endpoints `/api/v1/team`. `IdentityModule.cs:154`, `KekeBeauty.Api/Endpoints/TeamEndpoints.cs:17` (S)
- PS-02 — Aucun accès aux routes `/api/v1/pro` (agenda, finances, équipe, comptoir), réservées à `PartnerOwner`. `IdentityModule.cs:153`, `PartnerEndpoints.cs:14,22`, `AgendaEndpoints.cs:14,20,94-96` (S)
- PS-03 — Pas d'inscription libre-service en tant que staff. `User.cs:17`, `AuthService.cs:40` (S)
- PS-04 — Rattachement uniquement par le propriétaire, pour un salon qu'il possède, sur un compte existant identifié par e-mail. `TeamService.cs:53-102` (S)
- PS-05 — Un propriétaire, un administrateur ou un compte suspendu ne peut pas devenir collaboratrice. `TeamService.cs:82-85` (S)
- PS-06 — Rattachement : rôle `PartnerStaff` ajouté ; retiré au détachement si plus aucune ressource ne pointe vers ce compte, tous salons confondus. `TeamService.cs:89-92,104-126,340-353` (S)
- PS-07 — 2FA obligatoire. `Identity/Application/AuthService.cs:523-527` (S)
- PS-08 — Planning limité à ses ressources actives, sur les salons où elle est rattachée. `TeamService.cs:138-162,307-311` (S)
- PS-09 — Démarrer un soin : RDV de la collaboratrice, statut `Confirmed`, hors paiement en attente, fenêtre de 30 min avant à 2 h après le créneau. `TeamService.cs:192-215,292-294` (S)
- PS-10 — Terminer un soin : démarrage préalable exigé, pas de double fin, durée minimale d'une minute ; commission figée à la fin. `TeamService.cs:217-246,23,231-238` (S ; voir PS-E1)
- PS-11 — Commission = part du prix (taux de la ressource, arrondi), pourboire en plus ; taux borné entre 0 et 100 %. `CommissionService.cs:25-34,105`, `TeamService.cs:66-69` (S)
- PS-12 — Le staff ne voit que ses propres gains ; le propriétaire ne voit que les gains de son salon. `CommissionService.cs:25-46` (S)
- PS-13 — Versements : le staff renseigne son compte mobile et consulte ses seuls versements ; seul le propriétaire déclenche un paiement manuel, avec contrôle d'appartenance. `Billing/CollaboratorPayoutService.cs:83-144,181` (S)
- PS-14 — Éligibilité : seules les prestations terminées et non litigieuses sont dues ; réclamations traitées une seule fois (verrou par salon, réservation avant appel à la passerelle). `CollaboratorPayoutService.cs:251-259,431-456` (S)
- PS-15 — Notes techniques : lecture et écriture ouvertes à tous les membres actifs du salon et au propriétaire, pour toute cliente ayant réservé dans le salon (voir PS-E3). `TeamService.cs:250-288,323-335` (S)
- PS-16 — Pas d'encaissement, de passage en caisse ni de finances côté staff : ces fonctions restent au propriétaire. `AgendaEndpoints.cs:20,94-96` (S, par absence d'endpoint)
- PS-17 — Multi-salons autorisé ; planning et gains agrègent tous les salons. `SchedulingConfigurations.cs:9`, `TeamService.cs:130-190` (S)
- PS-18 — Garde-fou d'interface : `roleGuard('PartnerStaff')` sur `/equipe` ; ce n'est pas la barrière réelle. `app.routes.ts:128`, `auth.guards.ts:16-17` (F, non déterminant)

### 3.4 SuperAdmin et Admin (SA-)

- SA-01 — Le rôle SuperAdmin n'est jamais attribuable par API ; il est créé au démarrage. `Identity/Infrastructure/SuperAdminSeeder.cs:41`, `Infrastructure/Admin/AdminUserService.cs:151-163` (S)
- SA-02 — Seul un SuperAdmin crée, modifie ou retire des administrateurs. `KekeBeauty.Api/Endpoints/AdminEndpoints.cs:28`, `AdminUserService.cs:148-258` (S)
- SA-03 — Quatre rôles délégables (Admin, AdminKyc, AdminSupport, AdminAccountant) ; SuperAdmin ni accordable ni retirable. `Identity/Domain/User.cs:23`, `AdminUserService.cs:160,202-216,243-246` (S)
- SA-04 — Un admin ne peut ni modifier son propre rôle ni se suspendre. `AdminUserService.cs:91,196,232` (S)
- SA-05 — Octroi d'un rôle admin seulement à un compte existant, actif, à e-mail vérifié, non déjà admin. `AdminUserService.cs:165-185` (S ; ne vérifie pas l'absence de rôle partenaire, voir AD-E2)
- SA-06 — Octroi, changement ou retrait de rôle révoque les sessions ; rôles relus en base à chaque requête. `AdminUserService.cs:188,224,254,261-266`, `Identity/IdentityModule.cs:116-127` (S)
- SA-07 — 2FA TOTP obligatoire pour tous les rôles admin. `Identity/Application/AuthService.cs:524-527,545` (S)
- SA-08 — Suspension et réactivation : motif de 3 à 500 caractères ; un Admin ne peut ni suspendre un SuperAdmin ni un autre admin délégué ; seul un SuperAdmin agit sur les rôles délégués. `AdminUserService.cs:83-106`, `AdminEndpoints.cs:66-74` (S)
- SA-09 — Suspension : refresh tokens et appareils de confiance révoqués ; compte suspendu rejeté à chaque requête. `AdminUserService.cs:118-121`, `Identity/IdentityModule.cs:96`, `AuthService.cs:94,171,221` (S)
- SA-10 — Dormance automatique des comptes clients inactifs, réactivée à la connexion (absente de la PRD et des specs). `Identity/Domain/User.cs:251-258`, `InactivityPolicy.cs:24`, `AuthService.cs:181` (S)
- SA-11 — Commission plateforme (0 à 30 %) et activation des paiements en ligne réservées au SuperAdmin ; les autres paramètres sont accessibles à Admin. `Admin/AdminSettingsService.cs:91,108-113`, `AdminEndpoints.cs:23,214-216` (S ; masquage côté formulaire non vérifié)
- SA-12 — Paramètres de versement automatique (`payouts.*`) réservés au SuperAdmin, motif obligatoire, audit avant/après. `AdminEndpoints.cs:30,251-253`, `Admin/PayoutSettingsService.cs:110-130` (S)
- SA-13 — Forcer un versement (contourner rétention ou minimum) : SuperAdmin seul, motif obligatoire ; un litige ouvert n'est jamais contournable. `Billing/ManualPayoutRules.cs:42-58`, `Billing/PayoutService.cs:341-343,378` (S)
- SA-14 — Versement unitaire d'un salon ouvert à Admin et AdminAccountant, sans force, avec règles automatiques. `AdminEndpoints.cs:26,135-137`, `Billing/PayoutService.cs:196-205` (S)
- SA-15 — Sauvegardes de base réservées au SuperAdmin (lister, créer, télécharger, supprimer), chaque action auditée ; suppression d'une sauvegarde en cours refusée ; 3 dernières réussies conservées. `AdminEndpoints.cs:29,256-282`, `Infrastructure/Backups/BackupService.cs:125-247` (S)
- SA-16 — Journal d'audit lisible par Admin et SuperAdmin, filtrable (acteur, IP, données). `AdminEndpoints.cs:27`, `Admin/AdminSupport.cs:55-131` (S)
- SA-17 — Modération de salon (suspendre, réactiver, retirer un média) : motif obligatoire, transitions valides, propriétaire notifié, audit. Rôles : SuperAdmin, Admin, AdminKyc, AdminSupport. `AdminEndpoints.cs:21,87-97`, `Admin/AdminModerationService.cs:85-145` (S)
- SA-18 — Un compte admin ne peut pas être ajouté comme collaborateur d'équipe. `Scheduling/TeamService.cs:82` (S)
- SA-19 — Plans, tarifs et codes promo modifiables par SuperAdmin et Admin. `KekeBeauty.Api/Endpoints/BillingEndpoints.cs:34,150-178` (S)
- SA-20 — Canaux (test SMS, création d'expéditeur), textes légaux et templates modifiables par Admin (politique `AdminConfig`). `AdminEndpoints.cs:24-25,159-165,221-223` (S)

### 3.5 AdminKyc (AD-)

- AD-01 — File et dossiers KYC réservés à AdminKyc, Admin et SuperAdmin. `KekeBeauty.Api/Endpoints/AdminReviewEndpoints.cs:12,20`, `IdentityModule.cs:156` (S)
- AD-02 — Chaque ouverture de pièce d'identité est auditée avec IP ; réponse `Cache-Control: no-store`. `Infrastructure/Partner/ReviewService.cs:103-135`, `AdminReviewEndpoints.cs:40-55` (S)
- AD-03 — Rejet et demande de corrections exigent un motif (1 000 caractères max). `ReviewService.cs:146-154` (S)
- AD-04 — Approbation exige identité valide, recto et verso. `ReviewService.cs:175-184` (S)
- AD-05 — Un dossier ne se décide qu'une fois (statut `PendingReview`), sans jeton de concurrence (voir AD-E6). `ReviewService.cs:162-165` (S)
- AD-06 — File triée par date de soumission croissante, pagination plafonnée à 50. `ReviewService.cs:23,33-47` (S)
- AD-07 — Contrôles semi-automatiques (expiration, nom, doublon) calculés et affichés, **non bloquants** à l'approbation (conforme à ADM-03 « à titre indicatif »). `ReviewService.cs:80-87,137-200` (S)
- AD-08 — Séparation des tâches : un admin ne valide pas son propre dossier. **Absente** (voir AD-E2). `ReviewService.cs:167-169,203` (A)

### 3.6 AdminSupport (AD-, utilisateurs, litiges, avis, modération)

- AD-09 — Suspension ou réactivation d'un compte avec motif (3 à 500 caractères), sans auto-suspension, sans toucher à un SuperAdmin ni, hors SuperAdmin, à un autre admin ; sessions révoquées. `Infrastructure/Admin/AdminUserService.cs:85-121` (S)
- AD-10 — Endpoints utilisateurs et litiges sous la politique AdminSupport. `AdminEndpoints.cs:20`, `DisputeEndpoints.cs:42`, `IdentityModule.cs:157` (S)
- AD-11 — Litige ouvert par la cliente dans les 7 jours suivant la fin du RDV ; un seul par RDV. `Scheduling/DisputeService.cs:48-49,71-87` (S)
- AD-12 — Réponse de l'établissement seulement si le litige est ouvert et s'il en est propriétaire. `DisputeService.cs:136-150` (S)
- AD-13 — Résolution (remboursement du client ou rejet) : motif obligatoire ; remboursement intégral du dernier paiement « Paid » ; action auditée. `DisputeService.cs:186-231` (S)
- AD-14 — Un litige ouvert est une retenue : jamais versé tant qu'il est ouvert. `Billing/PayoutService.cs:433-438`, `Billing/ManualPayoutRules.cs:16,58` (S ; filtrage dans `Payable()` non relu)
- AD-15 — Masquage d'un avis avec motif (300 caractères max), restauration, audit. `KekeBeauty.Api/Endpoints/EngagementEndpoints.cs:91-100`, `Reviews/EngagementService.cs:218-237` (S)
- AD-16 — Suspension ou réactivation d'un établissement avec motif, transitions contrôlées, audit. `Admin/AdminModerationService.cs:127-149` (S)
- AD-17 — Retrait d'un média avec motif, audit et notification au propriétaire. `AdminModerationService.cs:85-125` (S)

### 3.7 AdminAccountant (AD-, finance)

- AD-18 — Forçage d'un versement réservé au SuperAdmin, motif obligatoire, règles contournées tracées ; double contrôle service et endpoint. `Billing/ManualPayoutRules.cs:37-55`, `Billing/PayoutService.cs:293-305,341-346,376-381` (S)
- AD-19 — Paramètres de versement (minimum, rétention) réservés au SuperAdmin, motif requis. `AdminEndpoints.cs:30,245-254`, `Admin/PayoutSettingsService.cs:51` (S)
- AD-20 — Versement d'un établissement respecte rétention et minimum ; ni motif ni double validation. `AdminEndpoints.cs:135-137`, `Billing/PayoutService.cs:200-205` (S)
- AD-21 — Une même prestation n'est versée qu'une fois (réservation atomique, verrou par établissement). `Billing/PayoutService.cs:227-257` (S)
- AD-22 — Relance d'impayé limitée par un délai (contrôle via le journal d'audit), auditée. `Admin/AdminFinanceService.cs:193-224` (S)
- AD-23 — Relance d'un remboursement échoué : seulement si l'état est `RefundFailed` ; saisie manuelle avec référence de 3 à 100 caractères ; audit. `Billing/AppointmentPaymentService.cs:476-512`, `AdminEndpoints.cs:145-151` (S)
- AD-24 — Export CSV des paiements, lecture seule (sans audit, voir AD-E7). `Admin/AdminFinanceService.cs:227`, `AdminEndpoints.cs:110-117` (S)
- AD-25 — Plans et codes promo gérés sous AdminFinance. `BillingEndpoints.cs:34-35` (S)

### 3.8 Règle transverse d'administration

- AD-26 — La politique `Admin` regroupe les cinq rôles d'administration ; les politiques d'un même groupe se cumulent. Aucun endpoint `/api/v1/admin` sans politique n'a été trouvé ; le fallback exige seulement l'authentification. `IdentityModule.cs:150-155`, `AdminEndpoints.cs:28-30` (S)

---

### 3.9 Règles transverses (TR-)

**Authentification et comptes**
- TR-01 — Inscription publique limitée à Client et PartnerOwner. `Modules/KekeBeauty.Modules.Identity/Domain/User.cs:17`, `Application/AuthService.cs:40-43` (S)
- TR-02 — CGU obligatoires à l'inscription par e-mail, date conservée. `AuthService.cs:45-48,72`, `User.cs:83` (S ; **absent pour Google**, voir TR-E1)
- TR-03 — Attribution d'un rôle admin : e-mail prouvé et compte actif. `KekeBeauty.Infrastructure/Admin/AdminUserService.cs:177-185` (S ; la connexion ne vérifie pas `EmailConfirmed`, `AuthService.cs:135-184`)
- TR-04 — Mot de passe : 10 à 128 caractères, lettre et chiffre, liste de mots courants et motifs refusés, sans l'e-mail. `Application/PasswordRules.cs:134-167,215-217`, `AuthService.cs:57-61,118-122` (S ; pas de changement de mot de passe connecté)
- TR-05 — Verrou de compte : 5 mots de passe faux → verrou 15 min, vérifié avant le mot de passe. `Domain/User.cs:177-185`, `AuthService.cs:156-169`, `AuthOptions.cs:53-54` (S)
- TR-06 — TOTP : fenêtre ±1 pas, anti-rejeu, 5 essais par défi. `Application/TotpService.cs:37-45`, `AuthService.cs:326-328` (S)
- TR-07 — Verrou 2FA par compte : 5 mauvais codes → 15 min, durée doublée à chaque récidive, plafond 24 h. `Domain/User.cs:147-159`, `AuthService.cs:288-303`, `AuthOptions.cs:63` (S)
- TR-08 — 10 codes de secours à usage unique, hachés. `Application/TokenService.cs:52-63`, `AuthService.cs:276-281,334-340` (S)
- TR-09 — 2FA adaptatif : obligatoire pour PartnerOwner, PartnerStaff et admins ; facultatif pour Client (ouverture de session sur mot de passe seul). `AuthService.cs:509-527,533-553` (S)
- TR-10 — Appareil de confiance 30 jours (cookie `kb_td`), révoqué au reset et à la suspension. `AuthService.cs:354-380,492-507,634-647`, `AuthOptions.cs:46` (S)
- TR-11 — Google désactivé par défaut ; compte non prouvé : mot de passe et 2FA retirés, sessions révoquées. `AuthOptions.cs:19`, `AuthService.cs:188-191,209-216` (S)
- TR-12 — WhatsApp désactivé par défaut ; réponse identique que le numéro existe ou non ; 3 codes par numéro et 10 min ; code à 6 chiffres, 5 essais. `AuthOptions.cs:27,33,36`, `Application/AuthService.WhatsApp.cs:18-38,159-163` (S)
- TR-13 — JWT d'accès 15 min (HS256). À chaque requête : compte `Active`, session non révoquée, rôles relus en base. `AuthOptions.cs:13`, `TokenService.cs:18-46`, `IdentityModule.cs:73-112` (S)
- TR-14 — Refresh token opaque, haché, rotatif ; expiration glissante égale à l'inactivité admin (60 min par défaut, bornes 5 à 1 440), plafonnée à 30 j ; cookie httpOnly, SameSite=Strict. `AuthService.cs:384-422,608-613`, `Admin/AdminSettingsService.cs:58-60`, `AuthEndpoints.cs:103-110` (S)
- TR-15 — Rejeu d'un refresh remplacé au-delà de 60 s : révocation de toutes les sessions. `AuthService.cs:399-405,425-428`, `AuthOptions.cs:52` (S)
- TR-16 — Déconnexion : session entière révoquée, cookie effacé. `AuthService.cs:430-457`, `AuthEndpoints.cs:75-81` (S)
- TR-17 — Réinitialisation : lien 60 min, usage unique, révoque toutes les sessions ; réponse identique (202). `AuthService.cs:89-131`, `AuthOptions.cs:65` (S)

**Dormance et suspension**
- TR-18 — Dormance (clients seulement) : avertissement à 80 j, `Dormant` à 90 j sans RDV à venir ; réactivation à la connexion ; job quotidien. Seuils codés en dur. `Application/InactivityPolicy.cs:91-107`, `Infrastructure/Identity/DormantAccountMaintenance.cs:24,51-88`, `User.cs:235-258` (S)
- TR-19 — Suspension (avec motif) : sessions et appareils révoqués, JWT refusé dès la requête suivante, connexion refusée. SuperAdmin non suspendable. `AdminUserService.cs:83-122`, `IdentityModule.cs:98`, `AuthService.cs:171-174` (S)

**Confidentialité (RGPD / ARTCI, loi 2013-450)**
- TR-20 — Export JSON (no-store) et effacement par anonymisation : mot de passe requis ; refusé si établissement actif ou RDV à venir ; admins exclus. `Infrastructure/Privacy/PrivacyService.cs:55-127`, `Api/Endpoints/PrivacyEndpoints.cs:16-41` (S)
- TR-21 — Effacement : notes de soin, notifications, jetons et pièces KYC supprimés ; RDV et paiements conservés sans note ni téléphone ; avis conservés sous « Ancien client ». `PrivacyService.cs:129-156`, `User.cs:119-137`, `Reviews/EngagementService.cs:212` (S)
- TR-22 — Pièces KYC purgées après décision, délai admin (défaut 365 j, bornes 30 à 3 650). `Partner/RetentionMaintenance.cs:32-50`, `Admin/AdminSettingsService.cs:61-63` (S)

**Notifications**
- TR-23 — In-app toujours ; push, e-mail, WhatsApp et SMS selon réglages admin et préférences ; rappels désactivables. `Scheduling/NotificationService.cs:57-138`, `Notifications/ChannelService.cs:195` (S)
- TR-24 — WhatsApp : accord par numéro, versionné, append-only ; « STOP » retire tous les accords. `Notifications/WhatsAppConsentService.cs:11,52-113,136-150`, `ZavuWebhook.cs:226` (S)
- TR-25 — Réservation sans attente du mail : notification in-app enregistrée d'abord, envois externes mis en file (3 tentatives). File **en mémoire**. `Scheduling/NotificationService.cs:70-82`, `Scheduling/NotificationQueue.cs:18-26`, `Modules/.../Application/BackgroundQueue.cs:12,17-22` (S)

**Débit, fallback, paiements**
- TR-26 — Limites : auth 30/min par IP ; global 600/min par IP sur `/api` ; compteur Redis partagé avec repli local. `AuthOptions.cs:68`, `Identity/IdentityModule.cs:163-170`, `Api/Http/SecurityHeaders.cs:60`, `SharedKernel/SharedRateLimit.cs:34-45` (S)
- TR-27 — Fallback deny-by-default : route non déclarée = authentifiée ; anonymes déclarés explicitement. `Identity/IdentityModule.cs:150-152` (S)
- TR-28 — `X-Forwarded-For` pris en compte seulement si `Proxy:TrustForwardedHeaders`. `Api/Http/SecurityHeaders.cs:23` (S)
- TR-29 — Webhooks de paiement : anonymes, signature HMAC (comparaison en temps constant pour CinetPay), statut, montant et devise relus chez le fournisseur ; 401 si signature fausse, 503 si différé. `Api/Endpoints/BillingEndpoints.cs:187-228`, `Billing/CinetPayGateway.cs:118-131`, `Billing/WinipayGateway.cs:66-110`, `Billing/PaymentProcessor.cs:42-105,172-193` (S)
- TR-30 — Idempotence : événement unique, paiement non `Pending` ignoré, règlement réclamé atomiquement. `Billing/PaymentProcessor.cs:55-81,189-193` (S)
- TR-31 — Remboursement : RDV annulé, refusé ou expiré → remboursement, réclamation idempotente. Paiement en ligne désactivé par défaut. `Billing/AppointmentPaymentService.cs:310-332,352-357`, `docs/ETAT-DES-FONCTIONNALITES.md:58` (S)

---

## 4. Écarts et risques, classés par sévérité

Sévérités : **Haute** (à corriger avant ouverture réelle) · **Moyenne** · **Basse**. Aucun écart « critique » n'a été relevé au sens bloquant, mais CLI-E2 et TR-E1 doivent être traités avant la mise en production.

### 4.1 Haute

| ID | Écart | Preuve | Correction suggérée |
|---|---|---|---|
| **PS-E2** (PS-04, PO-41) | **Rattachement d'une collaboratrice sans invitation ni acceptation.** Un propriétaire ajoute n'importe quel compte par e-mail ; le compte reçoit le rôle `PartnerStaff` et accède au planning du salon et aux notes clientes. Le test `TeamPortalTests` confirme l'absence de cette étape. | `TeamService.cs:76-92` | Jeton d'invitation par e-mail, acceptation ou refus côté collaboratrice avant l'ajout du rôle. |
| **AD-E2** (AD-08, SA-05) | **Pas de séparation des tâches KYC.** `DecideAsync` ne compare jamais `adminId` au propriétaire. `GrantAdminAsync` n'exclut pas un compte partenaire : un propriétaire promu admin peut approuver son propre salon. | `ReviewService.cs:167-169,203`, `AdminUserService.cs:171-179` | Refuser le rôle admin à un compte ayant un salon ; refuser la décision si `adminId == OwnerUserId`. |
| **AD-E1** (AD-14) | **Litige sur un RDV déjà versé, remboursé sans récupération.** Rétention 48 h, fenêtre de litige 7 jours : le versement peut partir avant le litige. `ResolveAsync` rembourse même si le versement est fait. Aucune récupération auprès du salon trouvée. | `DisputeService.cs:71-82,224-231`, `BillingOptions.cs:77` | Geler le versement pendant la fenêtre de litige, ou prévoir une récupération. |
| **PO-E1** (PO-23) | **No-show sur un soin déjà commencé.** Le propriétaire peut marquer `NoShow` un RDV démarré par la collaboratrice ; la commission et le pourboire ne sont pas comptés, et `NoShow` est traité comme payable. | `AgendaService.cs:130-147`, `CommissionService.cs:90-91`, `PayoutService.cs:67` | Refuser le no-show si `StartedAt` est renseigné. |
| **CLI-E1** (CLI-22) | **Pourboire déclaré sans paiement, qui gonfle le chiffre d'affaires du salon.** Le montant saisi par la cliente entre dans le CA du partenaire et la récap hebdomadaire ; il n'est pas versé aux collaboratrices. Non documenté. | `CommissionService.cs:72-84`, `Billing/PartnerFinanceService.cs:126`, `Growth/WeeklyRecapMaintenance.cs:88` | Ne compter que les pourboires payés, ou documenter et afficher la mention « déclaré ». |
| **CLI-E2** (CLI-30) | **Effacement de compte incomplet.** Ne traite ni les photos d'avis (fichiers de stockage compris), ni les litiges (`ClientUserId`), ni les cartes cadeaux (`HolderUserId`), ni les points de fidélité. Le commentaire `User.cs:118` dit pourtant « rien de personnel ne survit ». Risque réel si une photo montre le visage. **À vérifier en priorité.** | `PrivacyService.cs:142-170`, `User.cs:118` | Étendre l'anonymisation et la purge des photos ; corriger le commentaire. |
| **TR-E1** | **Inscription Google sans consentement aux CGU.** Le compte est créé sans `AcceptTerms` ; `TermsAcceptedAt` reste null. Contredit la tâche T711 de `specs/008`. | `AuthService.cs:205`, `User.cs:83` | Exiger l'acceptation des CGU avant la création du compte Google. |
| **TR-E2** (latent) | **Liaison Google par e-mail sans contrôle du `sub`.** Un compte déjà lié à un autre identifiant Google peut être ouvert par un Google dont l'e-mail vérifié correspond (adresse recyclée). Latent : Google est désactivé par défaut. | `AuthService.cs:200-201,209` | Refuser si `GoogleSubject` est renseigné et différent. |
| **PO-E2** (documentaire / juridique) | **Paiement client et commission plateforme contraires au PRD.** Le PRD exclut tout paiement client en V1 (H7). Le code gère acompte, commission et remboursement ; le flux est désactivé par défaut mais activable. | `AdminSettingsService.cs:36,110,126` | Trancher : retirer le flux, ou mettre à jour le PRD et le dossier juridique. |

### 4.2 Moyenne

| ID | Écart | Preuve |
|---|---|---|
| PS-E3 | **Notes techniques lisibles par tout le salon**, sans lien avec les soins réalisés, indéfiniment. L'ETAT indique « sans donnée de santé » mais rien ne le garantit côté serveur. | `TeamService.cs:323-335` |
| PS-E1 | **Soin terminé sans contrôle de statut.** `FinishAsync` ne vérifie que `StartedAt`, `FinishedAt` et la durée ; un RDV annulé ou absent peut recevoir une fin. Impact financier limité (filtres de statut), mais incohérence de données. Aucun test ne couvre ce cas. | `TeamService.cs:226`, `CollaboratorPayoutService.cs:434-436`, `CommissionService.cs:128` |
| CLI-E3 | **Export RGPD incomplet** : pas d'avis, photos, favoris, litiges, pourboires, cartes cadeaux, fidélité, liste d'attente, demandes de groupe. | `PrivacyService.cs:21-34` |
| TR-E4 | **Export RGPD incomplet côté partenaires et consentements** : pas de numéro lié, pas de registre WhatsApp, pas d'identité KYC (effacée en `:133-136`), pas d'abonnements push. `VALIDATION-JURIDIQUE.md` présente l'export comme complet. | `PrivacyService.cs:55-95` |
| TR-E5 | **Énumération de comptes** : message distinct pour un compte inconnu, et 409 `email_taken`. La spec 002 (US1.2, SC-003) exige qu'aucune existence ne soit révélée. Le commentaire assume le choix. | `AuthService.cs:141-147,63-68` |
| TR-E6 | **Webhook de paiement dédoublonné avant traitement.** Si `SettleAsync` lève une exception autre que `PaymentGatewayException`, l'événement reste marqué traité ; le retry répond `Duplicate` et le paiement reste `Pending` jusqu'à la réconciliation horaire. Signature CinetPay jamais testée contre les vrais serveurs (`PENTEST.md:8`). | `PaymentProcessor.cs:55-65,87,103` |
| TR-E3 | **Relance marketing par e-mail sans accord marketing**, activée par défaut. `WHATSAPP-TEMPLATES.md:43` réserve l'invitation aux clientes ayant donné leur accord. Qualification juridique à faire. | `ReengagementMaintenance.cs`, `NotificationService.cs:102-105`, `ChannelService.cs:195` |
| PO-E3 | **Frais d'annulation tardive inopérants par défaut** : sans paiement en ligne, l'annulation tardive est toujours refusée. Les RDV payés sur place ne subissent jamais ces frais. | `AgendaService.cs:43,69`, `BookingService.cs:231-236` |
| PO-E4 | **Rétention KYC non conforme au PRD** : PRD ONB-03 prévoit 90 jours et seulement pour les dossiers refusés ; le code applique 365 jours et purge aussi les approuvés. | `RetentionMaintenance.cs:36-40`, `PRD_Keke_Beauty.md:345` |
| PO-E5 | **Salon refusé sans voie de correction** : le salon passe en `Rejected` et la soumission n'est acceptée qu'en `Draft`. Il faut créer un nouvel établissement. | `ReviewService.cs:191-192`, `PartnerEstablishmentService.cs:281` |
| PO-E6 | **No-show impossible sur les RDV de moins de 15 min** : la fenêtre est `[début + 15 min ; fin[`, et `Completed` est automatique à la fin. Le PRD (§7.4) place `NoShow` après `Completed`. | `AgendaService.cs:130-147`, `AppointmentMaintenance.cs:70-73` |
| PO-E7 | **Vidéo de 60 s non appliquée** (H10) : la durée envoyée par le client est acceptée jusqu'à 3 600 s, sans contrôle réel du fichier. | `PartnerMediaService.cs:196` |
| PO-E8 | **Engagement de 1 à 36 mois** alors que le cahier des charges parle d'un an minimum. | `BillingService.cs:419` |
| AD-E3 | **Pas de double validation sur les versements** : un AdminAccountant seul verse un salon, ou lance un run global sans motif ni plafond. Le PRD ne prévoit pas de double validation. | `AdminEndpoints.cs:135-137`, `PayoutService.cs:341-373` |
| AD-E4 | **Marquage « remboursé » manuel sans contrôle de montant** ni second valideur. | `AppointmentPaymentService.cs:492-512` |
| AD-E5 | **Chevauchements de rôles** : AdminKyc et AdminSupport reçoivent `AdminModeration` (un réviseur KYC peut suspendre un salon) ; AdminSupport déclenche des remboursements hors `AdminFinance` ; AdminAccountant peut modifier tarifs et codes promo. La spec 004 (« Admin/SuperAdmin seulement ») est obsolète. | `IdentityModule.cs:156-158`, `BillingEndpoints.cs:34-35` |
| AD-E6 | **Décision KYC sans protection de concurrence** : deux admins peuvent décider en parallèle, le second écrase `ReviewedBy`. | `ReviewService.cs:156-165,216` |
| AD-E7 | **Traçabilité incomplète** (ADM-06) : masquage d'avis audité sans IP ; export CSV des paiements non audité. | `EngagementService.cs:234`, `AdminFinanceService.cs:227` |
| SA-E1 | **Périmètre de canaux et letexto non tranché** : un Admin généraliste crée un expéditeur facturable et envoie des SMS de test. Le PRD ne précise pas le rôle. | `AdminEndpoints.cs:159-165` |
| SA-E2 | **Versements par Admin et AdminAccountant** sans passer par le SuperAdmin ; le PRD ne décrit pas les versements parmi les actions admin (ADM-04). À confirmer. | `AdminEndpoints.cs:135-137` |
| TR-E7 | **Specs 002 désalignées du code** : la spec prévoit 2FA pour tous, un e-mail confirmé requis pour se connecter, et WhatsApp désactivé sans code. Le code fait l'inverse (TR-09, TR-03, TR-12). `PENTEST.md:108` affirme à tort que le 2FA n'a pas de verrou (TR-07). | `specs/002-lot1-identite/spec.md` |
| TR-E8 | **Documentation juridique inexacte** : `VALIDATION-JURIDIQUE.md` annonce « un seul cookie technique » alors que `kb_td` dure 30 jours, et présente la rétention KYC comme non configurable. La dormance (80 et 90 j) n'est documentée nulle part. | `AuthOptions.cs:46`, `AdminSettingsService.cs:61-63` |
| PS-E4 | **Doc de planning en avance sur le code** : l'ETAT annonce « uniquement ses RDV du jour » ; le serveur accepte n'importe quelle date. Pas de fuite (seules ses ressources sont lues). | `TeamEndpoints.cs:23`, `TeamService.cs:151` |

### 4.3 Basse

| ID | Écart | Preuve |
|---|---|---|
| CLI-E4 | Litige possible sur un RDV encore `Confirmed` une fois sa fin passée (sans doute voulu pour les no-shows, mais non documenté). | `DisputeService.cs:78-81` |
| CLI-E5 | Simulateur de paiement anonyme : seule la garde `Provider=Fake` protège la route. | `BillingEndpoints.cs:228-244`, `Program.cs:162` |
| PO-E9 | Statut `SubscriptionStatus.Suspended` défini mais jamais affecté (le PRD §7.8 l'utilise). | `BillingEntities.cs:16` |
| PO-E10 | Règles codées absentes du PRD : essais, promotions d'abonnement, quotas de formule, litiges « Keke Protect », limite de 4 RDV par jour et par cliente. | `BillingService.cs`, `BookingService.cs:96` |
| PS-E5 | Oracle d'e-mails pour un propriétaire : messages « compte inexistant » et « compte non éligible » distincts. | `TeamService.cs:26-27,79-84` |
| PS-E6 | Fuseau du planning multi-salons pris sur le premier salon du dictionnaire (ordre non garanti). Faible tant que les salons sont dans le même fuseau. | `TeamService.cs:149` |
| PS-E7 | Doc : le staff « gère l'agenda de l'établissement » (PRD l.87) alors que le code se limite à ses propres RDV ; l'ETAT dit « sans versement automatique » alors que `RunDueAsync` verse chaque jour. | `CollaboratorPayoutService.cs:201-234` |
| SA-E3 | Réactiver un compte effacé (RGPD) est possible : `ChangeStatusAsync` ne vérifie pas `DeletedAt`. Le compte repasse `Active` mais la connexion reste bloquée. | `AdminUserService.cs:96-100,125`, `User.cs:135` |
| SA-E4 | Dormance absente de la PRD et des specs ; un admin ne peut pas réactiver un compte dormant (`InvalidTransition`). | `AdminUserService.cs:108` |
| SA-E5 | Révocation de sessions avant `SaveChangesAsync`, sans transaction : échec partiel possible (échec fermé, non atomique). | `AdminUserService.cs:118-121,188-190,224-226,254-256` |
| SA-E6 | `AdminSupport` et `AdminKyc` peuvent suspendre et réactiver des salons ; la spec 007 ne le restreint pas. À confirmer comme voulu. | `AdminEndpoints.cs:21` |
| SA-E7 | IP du journal d'audit réelle seulement si `Proxy:TrustForwardedHeaders` est activé ; `compose.yml` le définit à `true`, configuration de production non vérifiée. | `SecurityHeaders.cs:23,46`, `compose.yml:62` |
| TR-E10 | Réinitialisation de mot de passe possible pour un compte suspendu avec un jeton émis avant suspension (la connexion reste refusée). | `AuthService.cs:109-131` |
| TR-E11 | Verrou de compte exploitable en déni ciblé : 5 échecs toutes les 15 min bloquent une cliente indéfiniment. Compromis à assumer. | `AuthService.cs:156-160`, `User.cs:177-185` |
| TR-E12 | Effacement non transactionnel : des `ExecuteDelete` précèdent le `SaveChanges`. Une erreur en cours de route laisse un effacement partiel. | `PrivacyService.cs:140-168` |
| TR-E13 | File d'envoi en mémoire : débordement ou redémarrage perdent les e-mails, SMS ou WhatsApp en attente. | `BackgroundQueue.cs:12,17-22`, `NotificationQueue.cs:20` |
| TR-E14 | SMS sans contrôle de consentement (latent : canal désactivé en production). | `NotificationService.cs:131-138` |
| TR-E15 | WhatsApp : PRD prévoit 5 min et 3 envois par 15 min ; code 10 min et 3 par 10 min. Les mauvais codes WhatsApp n'incrémentent pas le verrou (≈15 essais / 10 min / numéro). Désactivé par défaut. | `AuthOptions.cs:33,36`, `AuthService.WhatsApp.cs:185-212` |
| TR-E16 | Paiements et factures conservés après effacement (`ClientUserId` conservé) ; pas de règle de purge. | `PrivacyService.cs:142-143` |
| TR-E17 | Commentaire inexact sur l'effet de la suspension sur le JWT : l'effet est immédiat (TR-13). | `AdminUserService.cs` (vers l.113) |
| TR-E18 | `push.example` autorisé parmi les hôtes Web Push. | `ChannelService.cs:124` |
| AD-E8 | Contrôles KYC indicatifs (conforme au PRD) : une approbation peut passer avec document expiré ou doublon. À garder en connaissance de cause. | `ReviewService.cs:80-87` |
| AD-E9 | Périmètre d'AdminAccountant (tarifs et codes promo) non tranché par ADM-05. | `BillingEndpoints.cs:34-35` |

---

## 5. Recommandations prioritaires

1. **Invitation des collaboratrices** (PS-E2) : le trou le plus important côté données personnelles et accès au planning.
2. **Séparation des tâches KYC** (AD-E2) et **litige sur versement déjà payé** (AD-E1) : risques financiers et de conformité directs.
3. **Pourboires non payés** (CLI-E1) : le chiffre d'affaires affiché au salon peut être gonflé.
4. **Effacement de compte** (CLI-E2, TR-E4) : compléter avant toute ouverture réelle, en particulier pour les photos d'avis.
5. **Google** (TR-E1, TR-E2) : consentement aux CGU et contrôle du `sub`, avant d'activer Google.
6. **Mise à jour documentaire** : PRD (paiement V1, H11 avis), specs 002 et 004, `VALIDATION-JURIDIQUE.md`, rétention KYC, dormance, engagement.

## 6. Points non vérifiés

- Front Angular : aucune règle « interface seule » n'a été recherchée ; masquage des champs admin non vérifié.
- Tests : aucun test n'a été lancé ; les conclusions viennent de la lecture du code.
- Contrainte d'exclusion en base pour la double réservation (PRD §8.3).
- Application effective du plafond de 200 favoris (CLI-24).
- Suppression des fichiers de photos d'avis en stockage (CLI-E2) : à vérifier en priorité.
- Filtrage des litiges dans `Payable()` (AD-14).
- Contenu des factures après effacement (TR-E16).
- Renouvellement tacite, prorata lors d'un changement de formule, numérotation des factures (PO-).
- Valeur par défaut de `includeDisputed` dans la politique de versement automatique.
- Journalisation des consultations de pièces KYC (AD-02) : lue au niveau du service, pas testée.
