import { APIRequestContext, expect, test } from '@playwright/test';
import { Account, Salon, createAccount, createSalon } from '../helpers/api';
import { expectNoHorizontalScroll, pickFirstSlot, signIn } from '../helpers/ui';

let request: APIRequestContext;
let admin: Account;
let salon: Salon;

test.beforeAll(async ({ playwright, baseURL }) => {
  request = await playwright.request.newContext({ baseURL });
  admin = await createAccount(request, 'Client', 'Admin');
  salon = await createSalon(request, admin, { autoConfirm: true });
});

test.afterAll(async () => {
  await request.dispose();
});

test('a salon sells two services as a package and a client books it at one price', async ({ page, browser, baseURL }) => {
  // The owner brings two services together.
  const owner = await (await browser.newContext({ baseURL })).newPage();
  await signIn(owner, salon.owner);
  await owner.goto(`/pro/etablissements/${salon.id}/prestations`);
  const picker = owner.getByRole('group', { name: /Forfait : prestations comprises/ });
  await picker.getByRole('checkbox', { name: /Coupe longue/ }).check();
  await picker.getByRole('checkbox', { name: /Brushing/ }).check();
  await owner.getByLabel('Nom', { exact: true }).fill('Forfait Beauté');
  await owner.getByLabel('Prix (FCFA)').fill('12000');
  await expect(picker.getByText(/économisent 3\s000/)).toBeVisible();
  await expect(owner.getByLabel('Durée (minutes)')).toHaveValue('90');
  await owner.getByRole('button', { name: 'Ajouter le forfait' }).click();
  await expect(owner.getByText(/Comprend : Coupe longue \+ Brushing/)).toBeVisible();
  await owner.setViewportSize({ width: 360, height: 800 });
  await expectNoHorizontalScroll(owner);

  // The client sees what it contains, and the package takes the place of the service already ticked.
  const client = await createAccount(request, 'Client');
  await signIn(page, client);
  await page.goto(`/etablissements/${salon.slug}`);
  await expect(page.getByText(/Comprend :\s+Coupe longue \+\s+Brushing/)).toBeVisible();
  await page.goto(`/etablissements/${salon.slug}/reserver`);
  const cut = page.getByRole('checkbox', { name: /^Coupe longue/ });
  await cut.check();
  await page.getByRole('checkbox', { name: /^Forfait Beauté/ }).check();
  await expect(cut).not.toBeChecked();
  await expect(cut).toBeDisabled();
  await expect(page.getByText(/Total : 12\s000/)).toBeVisible();
  await pickFirstSlot(page, 1);
  await page.getByLabel(/Votre téléphone/).fill('07 00 00 12 34');
  await page.setViewportSize({ width: 360, height: 800 });
  await expectNoHorizontalScroll(page);
  await page.getByRole('button', { name: 'Envoyer ma demande' }).click();
  await expect(page.getByRole('heading', { name: 'Rendez-vous confirmé' })).toBeVisible();

  // Both sides see what has to be done.
  await page.goto('/compte/rendez-vous');
  await expect(page.getByText(/Forfait Beauté \(Coupe longue \+ Brushing\)/)).toBeVisible();
});
