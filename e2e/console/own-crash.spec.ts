import { spawnSync } from 'node:child_process';
import { test, expect } from '@playwright/test';
// Throwaway: a test whose own page crashes must fail, with stored cores and without.
const pids = () => spawnSync('pgrep', ['WPEWebProcess'], { encoding: 'utf8' }).stdout.split('\n').filter(Boolean);
for (const signal of ['ABRT', 'SEGV']) {
  test(`own page crashes with ${signal}: this must FAIL`, async ({ page }) => {
    test.skip(!process.env.SE2_OWN_CRASH);
    page.on('crash', () => console.log('PROBE crash event of the own page'));
    await page.goto('/admin/sign-in');
    console.log('PROBE own page: kill', signal, pids().length, 'web process(es)');
    spawnSync('kill', ['-' + signal, ...pids()]);
    await expect(page.locator('h1')).toBeVisible();
    await page.waitForTimeout(3_000);
    await page.goto('/admin/sign-in');
    console.log('PROBE own page went on after the crash');
  });
}
