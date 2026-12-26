import { test, expect } from '@playwright/test';
// Throwaway: the error Playwright reports for each place a test can wait in. The app's own pages, signed out.
const HERE = '/admin/sign-in';
test.setTimeout(8_000);
test('shape A: an assertion fails, then the goto in finally never ends', async ({ page }) => {
  await page.goto(HERE);
  try { await expect(page.locator('h1')).toHaveText('no such', { timeout: 500 }); } finally {
    await page.route('**/admin/sign-in*', () => { /* never answered */ });
    await page.goto(HERE + '?again');
  }
});
test('shape B: the body waits for a load event that never comes', async ({ page }) => {
  await page.goto(HERE);
  try { const l = page.waitForEvent('load'); await l; } finally { await page.goto(HERE); }
});
test('shape C: the body waits for a click that is never possible', async ({ page }) => {
  await page.goto(HERE);
  try { await page.getByRole('button', { name: 'none such' }).click(); } finally { await page.goto(HERE); }
});
test('shape D: the body waits for a click that is never possible, with a load wait already begun', async ({ page }) => {
  await page.goto(HERE);
  try { const l = page.waitForEvent('load'); await page.getByRole('button', { name: 'none such' }).click(); await l; } finally { await page.goto(HERE); }
});
