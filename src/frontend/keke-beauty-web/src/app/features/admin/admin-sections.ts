export interface AdminSection {
  readonly path: string;
  readonly label: string;
  readonly roles: readonly string[];
}

/** Back-office sections and the roles allowed to open them. Mirrors the route guards in app.routes.ts. */
export const ADMIN_SECTIONS: readonly AdminSection[] = [
  { path: '/admin/kyc', label: 'Dossiers KYC', roles: ['SuperAdmin', 'Admin', 'AdminKyc'] },
  {
    path: '/admin/utilisateurs',
    label: 'Utilisateurs',
    roles: ['SuperAdmin', 'Admin', 'AdminSupport'],
  },
  {
    path: '/admin/etablissements',
    label: 'Établissements',
    roles: ['SuperAdmin', 'Admin', 'AdminKyc', 'AdminSupport'],
  },
  {
    path: '/admin/finances',
    label: 'Finances',
    roles: ['SuperAdmin', 'Admin', 'AdminAccountant'],
  },
  {
    path: '/admin/reversements',
    label: 'Reversements',
    roles: ['SuperAdmin', 'Admin', 'AdminAccountant'],
  },
  { path: '/admin/litiges', label: 'Litiges', roles: ['SuperAdmin', 'Admin', 'AdminSupport'] },
  { path: '/admin/avis', label: 'Avis', roles: ['SuperAdmin', 'Admin', 'AdminSupport'] },
  { path: '/admin/parametres', label: 'Paramètres', roles: ['SuperAdmin', 'Admin'] },
  { path: '/admin/journal', label: 'Journal d’audit', roles: ['SuperAdmin', 'Admin'] },
  { path: '/admin/administrateurs', label: 'Administrateurs', roles: ['SuperAdmin'] },
];

/** The sections a user with these roles may open, in navigation order. */
export function adminSectionsFor(roles: readonly string[] | null | undefined): AdminSection[] {
  return ADMIN_SECTIONS.filter((section) => section.roles.some((role) => roles?.includes(role)));
}
