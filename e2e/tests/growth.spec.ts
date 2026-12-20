import { APIRequestContext, Page, expect, test } from "@playwright/test";
import { Account, Salon, createAccount, createSalon } from "../helpers/api";
import { sql } from "../helpers/env";
import { expectNoHorizontalScroll, pickFirstSlot, signIn } from "../helpers/ui";

let request: APIRequestContext;
let admin: Account;
let salon: Salon;

test.beforeAll(async ({ playwright, baseURL }) => {
  request = await playwright.request.newContext({ baseURL });
  admin = await createAccount(request, "Client", "Admin");
  salon = await createSalon(request, admin, { autoConfirm: true });
});

test.afterAll(async () => {
  await request.dispose();
});

/** A Monday-to-Saturday day at least `ahead` days from now (the test salon is open 09:00-18:00 UTC those days). */
function openDay(ahead: number): Date {
  const day = new Date();
  day.setUTCDate(day.getUTCDate() + ahead);
  while (day.getUTCDay() === 0) {
    day.setUTCDate(day.getUTCDate() + 1);
  }
  day.setUTCHours(0, 0, 0, 0);
  return day;
}

async function book(
  client: Account,
  serviceId: string,
  startsAt: Date,
): Promise<string> {
  const response = await request.post("/api/v1/appointments", {
    headers: client.auth,
    data: {
      establishmentId: salon.id,
      serviceIds: [serviceId],
      resourceId: null,
      startsAt: startsAt.toISOString(),
      phone: "0700001234",
      note: null,
    },
  });
  expect(response.ok(), await response.text()).toBeTruthy();
  return ((await response.json()) as { id: string }).id;
}

/** Opens the month of `day` in the booking calendar and selects it. */
async function selectDay(page: Page, day: Date): Promise<void> {
  if (day.getUTCMonth() !== new Date().getUTCMonth()) {
    await page.getByRole("button", { name: "Mois suivant" }).click();
  }
  const label = new Intl.DateTimeFormat("fr-FR", {
    weekday: "long",
    day: "numeric",
    month: "long",
    timeZone: "UTC",
  }).format(day);
  await page.getByRole("gridcell", { name: new RegExp(`^${label} :`) }).click();
}

test.describe("Beyond V1 (lot 7)", () => {
  test("a full day offers the waiting list and the client is told when a slot frees up", async ({
    page,
    browser,
    baseURL,
  }) => {
    test.setTimeout(240_000);
    // A single client may book at most 4 slots of a day (anti-hoarding cap), so spread the 9 hourly
    // visits that fill the day across three bookers.
    const bookers = [
      await createAccount(request, "Client"),
      await createAccount(request, "Client"),
      await createAccount(request, "Client"),
    ];
    const waiter = await createAccount(request, "Client");

    // Fill the whole day with one-hour visits.
    const day = openDay(4);
    const ids: string[] = [];
    for (let hour = 9; hour < 18; hour++) {
      const start = new Date(day);
      start.setUTCHours(hour);
      const booker = bookers[Math.floor((hour - 9) / 4)];
      ids.push(await book(booker, salon.hourService, start));
    }

    await signIn(page, waiter);
    await page.goto(`/etablissements/${salon.slug}/reserver`);
    await page.getByRole("checkbox", { name: /Brushing/ }).check();
    await selectDay(page, day);
    await expect(page.getByText("Cette journée est complète.")).toBeVisible();
    await page
      .getByRole("button", { name: "Me prévenir si un créneau se libère" })
      .click();
    await expect(
      page.getByText(/vous serez prévenu\(e\) dès qu’un créneau se libère/),
    ).toBeVisible();

    // The booker of that slot (ids[3] is the 4th hour, booked by the first booker) cancels: the waiting client is told.
    const cancelled = await request.post(
      `/api/v1/appointments/${ids[3]}/cancel`,
      { headers: bookers[0].auth, data: {} },
    );
    expect(cancelled.ok(), await cancelled.text()).toBeTruthy();

    await page.goto("/compte/fidelite");
    await expect(
      page.getByText("Créneau libéré : vous avez été prévenu(e)"),
    ).toBeVisible();

    // The establishment saw who was waiting.
    const owner = await (await browser.newContext({ baseURL })).newPage();
    await signIn(owner, salon.owner);
    await owner.goto(`/pro/etablissements/${salon.id}/demandes`);
    await expect(owner.getByRole("cell", { name: "Prévenue" })).toBeVisible();
  });

  test("the owner sets up a loyalty card and sells a gift card the client follows from her account", async ({
    page,
    browser,
    baseURL,
  }) => {
    test.setTimeout(180_000);
    const client = await createAccount(request, "Client");

    await signIn(page, salon.owner);
    await page.goto(`/pro/etablissements/${salon.id}/fidelite`);
    await page.getByLabel("Points par tranche de 1 000 F").fill("10");
    await page.getByLabel("Points pour une récompense").fill("100");
    await page
      .getByLabel("Récompense", { exact: true })
      .fill("Un brushing offert");
    await page.getByRole("button", { name: "Enregistrer" }).click();
    await expect(
      page.getByText("Carte de fidélité enregistrée."),
    ).toBeVisible();

    await page.getByLabel("Montant (F)").fill("25000");
    await page.getByLabel("Pour", { exact: true }).fill("Aya Traoré");
    await page.getByRole("button", { name: "Créer la carte" }).click();
    const created = page.getByText(/Carte créée : code KB-/);
    await expect(created).toBeVisible();
    const code = /KB-[A-Z0-9]{4}-[A-Z0-9]{4}/.exec(
      (await created.textContent()) ?? "",
    )![0];

    // The public page shows the card.
    const visitor = await (await browser.newContext({ baseURL })).newPage();
    await visitor.goto(`/etablissements/${salon.slug}`);
    await expect(visitor.locator("p.loyalty")).toContainText(
      "Un brushing offert",
    );

    // The client adds the gift card to her account; the owner debits part of it.
    const clientPage = await (await browser.newContext({ baseURL })).newPage();
    await signIn(clientPage, client);
    await clientPage.goto("/compte/fidelite");
    await clientPage
      .getByLabel("Code reçu")
      .fill(code.toLowerCase().replaceAll("-", " "));
    await clientPage
      .getByRole("button", { name: "Ajouter à mon compte" })
      .click();
    await expect(clientPage.getByText(`Carte ${code} ajoutée`)).toBeVisible();

    await page.getByLabel("Retrouver une carte par son code").fill(code);
    await page.getByRole("button", { name: "Rechercher" }).click();
    await expect(
      page.getByText(new RegExp(`Carte ${code} : solde 25`)),
    ).toBeVisible();
    await page.getByLabel("Montant à débiter").first().fill("10000");
    page.once("dialog", (dialog) => void dialog.accept());
    await page.getByRole("button", { name: "Débiter" }).first().click();
    await expect(page.getByText(/débités : solde 15/)).toBeVisible();

    await clientPage.reload();
    await expect(
      clientPage.locator(".gift").filter({ hasText: code }),
    ).toContainText("15");
  });

  test("a client books with her loyalty reward and a gift card, and gets both back when she cancels", async ({
    page,
  }) => {
    test.setTimeout(180_000);
    const client = await createAccount(request, "Client");
    const pro = `/api/v1/pro/establishments/${salon.id}`;
    const program = await request.put(`${pro}/loyalty`, {
      headers: salon.owner.auth,
      data: {
        isActive: true,
        pointsPer1000: 10,
        rewardThreshold: 100,
        rewardDescription: "Une remise sur votre visite",
        rewardAmount: 2000,
      },
    });
    expect(program.ok(), await program.text()).toBeTruthy();
    const issued = await request.post(`${pro}/gift-cards`, {
      headers: salon.owner.auth,
      data: { amount: 5000, recipientName: "Aya" },
    });
    expect(issued.ok(), await issued.text()).toBeTruthy();
    const { code } = (await issued.json()) as { code: string };
    // Points are earned by finished visits only: no API gives them away.
    sql(
      `INSERT INTO scheduling.loyalty_transactions (id, establishment_id, client_user_id, kind, points, created_at) VALUES (gen_random_uuid(), '${salon.id}', '${client.userId}', 'Earn', 120, now())`,
    );

    await signIn(page, client);
    await page.goto(`/etablissements/${salon.slug}/reserver`);
    await page.getByRole("checkbox", { name: /Coupe longue/ }).check();
    // Not today: less than two hours before the visit it can no longer be cancelled online.
    await pickFirstSlot(page, 1);
    await page.getByLabel(/Votre téléphone/).fill("07 00 00 12 34");
    await page.getByLabel(/Utiliser ma récompense fidélité/).check();
    await page.getByLabel(/Code d’une carte cadeau/).fill(code.toLowerCase());
    await page.getByRole("button", { name: "Appliquer" }).click();

    // 10 000 F, less the 2 000 F reward, less the 5 000 F card.
    await expect(page.locator("dd.due")).toHaveText(/^3\s000/);
    await expectNoHorizontalScroll(page);
    await page
      .getByRole("button", { name: /Confirmer|Envoyer ma demande/ })
      .click();
    await expect(
      page.getByRole("heading", { name: /Rendez-vous confirmé|Demande envoyée/ }),
    ).toBeVisible();

    const balance = async () => {
      const cards = await request.get("/api/v1/me/gift-cards", {
        headers: client.auth,
      });
      return ((await cards.json()) as { code: string; balance: number }[]).find(
        (c) => c.code === code,
      )?.balance;
    };
    const points = () =>
      sql(
        `SELECT sum(points) FROM scheduling.loyalty_transactions WHERE client_user_id = '${client.userId}'`,
      );
    expect(await balance()).toBe(0);
    expect(points()).toBe("20");

    await page.goto("/compte/rendez-vous");
    page.once("dialog", (dialog) => dialog.accept());
    await page.getByRole("button", { name: "Annuler le rendez-vous" }).click();
    await expect(page.getByText("Annulé par vous").first()).toBeVisible();
    expect(await balance()).toBe(5000);
    expect(points()).toBe("120");
  });

  test("a client asks for a group and accepts nothing until the establishment sends a quote", async ({
    page,
    browser,
    baseURL,
  }) => {
    test.setTimeout(180_000);
    const client = await createAccount(request, "Client");

    await signIn(page, client);
    await page.goto(`/etablissements/${salon.slug}`);
    await page.getByRole("link", { name: "Groupe ou événement" }).click();
    await expect(
      page.getByRole("heading", { name: /Un événement chez/ }),
    ).toBeVisible();
    await page.getByLabel("Nombre de personnes").fill("6");
    await page.getByLabel("Téléphone").fill("0700001234");
    await page
      .getByLabel("Prestations souhaitées")
      .fill("Coiffure de la mariée et tresses pour 5 demoiselles");
    await page.getByRole("button", { name: "Envoyer la demande" }).click();
    await expect(
      page.getByText(/Demande envoyée pour 6 personnes/),
    ).toBeVisible();

    const owner = await (await browser.newContext({ baseURL })).newPage();
    await signIn(owner, salon.owner);
    await owner.goto(`/pro/etablissements/${salon.id}/demandes`);
    await owner.getByPlaceholder("Prix total (F)").fill("180000");
    await owner
      .getByPlaceholder(/Votre message/)
      .fill("Avec plaisir, nous venons à 9 h.");
    await owner.getByRole("button", { name: "Accepter avec ce devis" }).click();
    await expect(owner.getByText("Acceptée")).toBeVisible();

    await page.goto("/compte/fidelite");
    const request_ = page.locator("li").filter({ hasText: "Mariage" });
    await expect(request_).toContainText("Acceptée");
    await expect(request_).toContainText("180");
  });

  test("home recommends nearby salons and the dark theme applies everywhere without breaking the layout", async ({
    page,
  }) => {
    const client = await createAccount(request, "Client");

    await page.goto("/");
    const nearby = page.getByRole("region", {
      name: /Salons près de chez vous/,
    });
    await expect(nearby.locator(".reason").first()).toBeVisible();

    await signIn(page, client);
    await page.goto("/compte");
    await page.getByRole("radio", { name: "Sombre" }).check();
    await page.getByRole("radio", { name: "Grande", exact: true }).check();
    await expect(page.locator("html")).toHaveAttribute("data-theme", "dark");
    await expect(page.locator("html")).toHaveAttribute(
      "data-text-size",
      "large",
    );

    // Remembered on the device.
    await page.goto(`/etablissements/${salon.slug}`);
    await expect(page.locator("html")).toHaveAttribute("data-theme", "dark");
    const background = await page.evaluate(
      () => getComputedStyle(document.body).backgroundColor,
    );
    expect(background).not.toBe("rgb(255, 252, 248)");
    await expectNoHorizontalScroll(page);
  });
});
