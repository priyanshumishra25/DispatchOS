import { expect, type Page } from "@playwright/test";

export const PASSWORD = process.env.E2E_PASSWORD ?? process.env.Seed__DemoPassword ?? "";

export async function login(page: Page, email: string) {
  if (!PASSWORD) throw new Error("Set E2E_PASSWORD to the demo password configured via Seed__DemoPassword.");
  await page.goto("/login");
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(PASSWORD);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("heading", { name: "Operations overview" })).toBeVisible();
  await expect(page.getByTestId("connection-status")).toHaveAttribute("data-status", "connected");
}

export async function simulationAction(page: Page, action: "Start" | "Pause" | "Resume" | "Stop") {
  await page.getByTestId("simulation-indicator").click();
  const panel = page.getByRole("dialog");
  if (action === "Start") {
    if (await panel.getByRole("button", { name: "Stop" }).isVisible()) await panel.getByRole("button", { name: "Stop" }).click();
    await panel.getByRole("radio", { name: "10×" }).click();
    await panel.getByRole("button", { name: "Start", exact: true }).click();
    await panel.getByRole("button", { name: "Start simulation" }).click();
  } else {
    await panel.getByRole("button", { name: action, exact: true }).click();
  }
  await page.keyboard.press("Escape");
}

/** Creates an order through the UI and opens its drawer. Returns the order reference. */
export async function createOrder(page: Page, customer: string): Promise<string> {
  await page.getByRole("button", { name: "New order" }).first().click();
  const dialog = page.getByRole("dialog", { name: "New delivery order" });
  await dialog.getByLabel("Customer").fill(customer);
  await dialog.getByLabel("Priority").selectOption("Urgent");
  await dialog.getByLabel("Zone").first().selectOption("Sydney CBD");
  await dialog.getByLabel("Zone").nth(1).selectOption("Surry Hills");
  await dialog.getByRole("button", { name: "Create order" }).click();
  const toast = page.getByText(/^Order DO-.* created$/);
  await expect(toast).toBeVisible();
  const reference = (await toast.textContent())!.replace("Order ", "").replace(" created", "");
  await page.locator("[data-sonner-toast]").filter({ hasText: reference }).getByRole("button", { name: "Open", exact: true }).click();
  await expect(page.getByRole("dialog").getByText(reference)).toBeVisible();
  return reference;
}
