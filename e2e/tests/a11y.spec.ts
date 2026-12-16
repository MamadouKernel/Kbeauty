import AxeBuilder from '@axe-core/playwright';
import { Page, expect, test } from '@playwright/test';
import { Account, Salon, createAccount, createSalon } from '../helpers/api';
import { signIn } from '../helpers/ui';

/**
 * Automated WCAG 2.1 A and AA checks (axe-core) on the public pages. They find what a tool can find (contrast, names, roles,
 * landmarks, labels, headings order); they do not replace a screen-reader walkthrough, which is out of scope here.
 */
const PAGES = [
  '/',
  '/etablissements',
  '/etablissements/maison-eclat-coiffure',
  '/tarifs',
  '/cgu',
  '/confidentialite',
  '/mentions-legales',
  '/connexion',
  '/inscription',
  '/mot-de-passe-oublie',
];

type AxeOptions = ConstructorParameters<typeof AxeBuilder>[0];

async function violations(page: Page, only?: string) {
  // Entrance animations fade text in: measured half-way, they look like a contrast fault.
  await page.waitForLoadState('networkidle');
  const axe = new AxeBuilder({ page: page as unknown } as AxeOptions);
  const results = await (only
    ? axe.withRules([only])
    : axe.withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'best-practice'])
  ).analyze();
  return results.violations.map((v) => ({
    rule: v.id,
    impact: v.impact,
    help: v.help,
    targets: v.nodes.slice(0, 8).map((n) => `${n.target.join(' ')} — ${n.any[0]?.message ?? ''}`),
  }));
}

for (const path of PAGES) {
  test(`${path} has no accessibility violation`, async ({ page }) => {
    await page.goto(path);
    expect(await violations(page)).toEqual([]);
  });
}

test.describe('dark theme', () => {
  test.use({ colorScheme: 'dark', contextOptions: { reducedMotion: 'reduce' } });

  for (const path of PAGES) {
    test(`${path} keeps enough contrast in the dark`, async ({ page }) => {
      await page.goto(path);
      await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
      expect(await violations(page, 'color-contrast')).toEqual([]);
    });
  }

  test('the signed-in areas keep enough contrast in the dark', async ({ page, browser, baseURL, playwright }) => {
    test.setTimeout(300_000);
    const request = await playwright.request.newContext({ baseURL });
    const admin: Account = await createAccount(request, 'Client', 'Admin');
    const salon: Salon = await createSalon(request, admin);
    const client = await createAccount(request, 'Client');
    const pro = `/pro/etablissements/${salon.id}`;
    const areas: [Account, string[]][] = [
      [client, ['/compte', '/compte/rendez-vous', '/compte/fidelite', `/etablissements/${salon.slug}/reserver`]],
      [salon.owner, ['/pro', `${pro}/agenda`, `${pro}/fidelite`, `${pro}/finances`, `${pro}/paiements`]],
      [admin, ['/admin', '/admin/utilisateurs', '/admin/parametres']],
    ];
    const faults: unknown[] = [];
    for (const [account, paths] of areas) {
      const context = await browser.newContext({ baseURL, colorScheme: 'dark', reducedMotion: 'reduce' });
      const tab = account === client ? page : await context.newPage();
      await signIn(tab, account);
      for (const path of paths) {
        await tab.goto(path);
        await expect(tab).toHaveURL(new RegExp(`${path}$`));
        const found = await violations(tab, 'color-contrast');
        if (found.length) {
          faults.push({ path, found });
        }
      }
      await context.close();
    }
    await request.dispose();
    expect(faults).toEqual([]);
  });
});
