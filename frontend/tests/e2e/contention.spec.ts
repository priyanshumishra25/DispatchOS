import { expect, test } from "@playwright/test";
import { createOrder, ensureFleetOnDuty, login } from "./helpers";

test("two dispatchers race to assign the same order: one wins, the other recovers from the conflict", async ({ browser }) => {
  const alice = await (await browser.newContext()).newPage();
  const bob = await (await browser.newContext()).newPage();
  await login(alice, "dispatcher@harbourcity.demo");
  await login(bob, "dispatcher2@harbourcity.demo");
  await ensureFleetOnDuty(alice);

  const reference = await createOrder(alice, `Contention ${Date.now()}`);
  const orderUrl = alice.url();

  // Both dispatchers open the same pending order's assignment dialog (same version).
  await bob.goto(orderUrl);
  for (const page of [alice, bob]) {
    await page.getByRole("dialog").getByRole("button", { name: "Assign driver" }).click();
    await expect(page.getByRole("dialog", { name: `Assign ${reference}` }).getByText("Best match")).toBeVisible();
  }

  // Alice assigns first.
  await alice.getByRole("list", { name: "Ranked drivers" }).getByRole("button", { name: "Assign" }).first().click();
  await expect(alice.getByText(new RegExp(`${reference} assigned to`))).toBeVisible();

  // Bob, still looking at version 1, picks a different driver: the server rejects it with 409.
  await bob.getByRole("list", { name: "Ranked drivers" }).getByRole("button", { name: "Assign" }).nth(1).click();
  await expect(bob.getByText("Conflict — your view was out of date")).toBeVisible();

  // Recovery: Bob closes the dialog and his drawer already shows the winning assignment via the live stream.
  await bob.keyboard.press("Escape");
  const drawer = bob.getByRole("dialog");
  await expect(drawer.getByText("Assigned").first()).toBeVisible();
  await expect(drawer.getByRole("button", { name: "Assign driver" })).toBeHidden();
  await expect(drawer.locator("ol").last()).toContainText("user:dispatcher@harbourcity.demo");
});
