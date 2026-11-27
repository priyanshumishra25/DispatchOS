import { expect, test } from "@playwright/test";
import { createOrder, login, simulationAction } from "./helpers";

test("dispatcher creates, assigns and completes a delivery with live updates and an audit trail", async ({ page }) => {
  await login(page, "dispatcher@harbourcity.demo");

  // Start a simulation so a fleet is on shift and moving.
  await simulationAction(page, "Start");
  await expect(page.getByTestId("simulation-indicator")).toContainText("Simulation running");
  await expect(page.getByTestId("kpi-available")).not.toContainText(/^Available drivers0/, { timeout: 30_000 });

  const reference = await createOrder(page, `E2E Customer ${Date.now()}`);
  const drawer = page.getByRole("dialog");
  await expect(drawer.getByText("Pending").first()).toBeVisible();

  // Review the explainable ranking, then let the dispatch engine assign. Under a busy simulation the top
  // candidate can fill up between ranking and assignment; auto-assign falls back to the next-ranked driver server-side.
  await drawer.getByRole("button", { name: "Assign driver" }).click();
  const assign = page.getByRole("dialog", { name: `Assign ${reference}` });
  await expect(assign.getByText("Best match")).toBeVisible();
  await expect(assign.getByText(/straight-line to pickup/).first()).toBeVisible();
  await assign.getByRole("button", { name: "Auto-assign best" }).click();
  await expect(page.getByText(/Auto-assigned to SYD-/)).toBeVisible();

  // Real-time: the simulated driver starts the pickup; the open drawer updates with no reload.
  await expect(drawer.getByText("En route to pickup").first()).toBeVisible({ timeout: 60_000 });

  // Pause the simulation and finish the delivery manually from wherever it has got to.
  const orderUrl = page.url();
  await page.keyboard.press("Escape");
  await simulationAction(page, "Pause");
  await page.goto(orderUrl);
  for (const step of ["Confirm pickup", "Start transit", "Mark delivered"]) {
    const button = drawer.getByRole("button", { name: step });
    if (await button.isVisible()) {
      await button.click();
      await expect(button).toBeHidden();
    }
  }
  await expect(drawer.getByText("Delivered").first()).toBeVisible();

  // The timeline is the audit trail: system and human actors are both recorded.
  const timeline = drawer.locator("ol").last();
  await expect(timeline).toContainText("Delivered");
  await expect(timeline).toContainText("user:dispatcher@harbourcity.demo");
  await expect(timeline).toContainText("simulation:NormalOperations");

  // And it is queryable from the Audit Trail page.
  await page.keyboard.press("Escape");
  await page.getByRole("link", { name: "Audit Trail" }).click();
  await page.getByLabel("Action").fill("order.delivered");
  await expect(page.getByRole("table", { name: "Audit events" })).toContainText("order.delivered");
});
