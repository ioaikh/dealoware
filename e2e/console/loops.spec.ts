import { test, expect, type Page, type Locator, type Request } from '@playwright/test';
import { expectNoSeriousAxeFindings } from './axe';
import { authenticatorCode, seedOwner } from '../sign-in/owner';
import { answerCloudflare } from '../signed-out/cloudflare';
// Throwaway: each step of S-E2 that waits without a limit, by itself, many times.
const ORIGIN = 'https://admin.core.dealoware.com';
const PAGE = '/admin/settings/default-strategies';
const API = '/admin/api/platform-defaults';
const SERVICE_BUILT_IN = '5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101200';
const CHOSEN = 'This default is now in use for its type.';
const MINUTES = Number(process.env.LOOP_MINUTES ?? 6);
const live = (page: Page) => page.locator('#console-status');
const recordNamed = (page: Page, name: string): Locator => page.locator('.pd-record', { has: page.locator('h3.pd-name', { hasText: name }) });
let events: string[] = []; let t0 = 0; let step = '';
const say = (s: string) => { events.push(`${Date.now() - t0} ${s}`); };
const at = (s: string) => { step = s; say('STEP ' + s); };
const path = (u: string) => { try { return new URL(u).pathname; } catch { return u; } };

async function start(page: Page): Promise<string> {
  const owner = seedOwner({ enrolled: true });
  await answerCloudflare(page, { token: process.env.CONSOLE_E2E_TURNSTILE_TOKEN ?? '' });
  page.on('request', (r) => say(`request ${r.method()} ${path(r.url())}`));
  page.on('response', (r) => say(`response ${r.status()} ${path(r.url())}`));
  page.on('requestfinished', (r) => say(`finished ${path(r.url())}`));
  page.on('requestfailed', (r) => say(`FAILED ${path(r.url())} ${r.failure()?.errorText}`));
  page.on('framenavigated', (f) => say(`navigated ${path(f.url())}`));
  page.on('domcontentloaded', () => say('domcontentloaded'));
  page.on('load', () => say('LOAD'));
  page.on('crash', () => say('CRASH'));
  page.on('console', (m) => say('console ' + m.text().slice(0, 160)));
  await page.addInitScript(() => {
    const p = (t: string) => console.log('[p] ' + Math.round(performance.now()) + ' ' + t + ' y=' + Math.round(scrollY));
    for (const type of ['mousedown', 'mouseup', 'click']) document.addEventListener(type, (e) => { const el = e.target as Element; p(type + ' ' + el.tagName + '.' + el.className + ' ' + (e as MouseEvent).clientY); }, true);
    document.addEventListener('scroll', () => p('scroll'), true);
    window.addEventListener('load', () => p('window load'));
  });
  await page.goto('/admin/sign-in');
  await page.locator('#email').fill(owner.email);
  await page.locator('#password').fill(owner.password);
  await page.getByRole('button', { name: 'Continue', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + '/admin/sign-in/code', { timeout: 15_000 });
  await page.locator('#code').fill(authenticatorCode(owner.secret!));
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + '/admin/');
  await page.waitForLoadState('load');
  await page.goto(PAGE);
  const name = `e2e loop ${Date.now().toString(36)} service`;
  const csrf = await page.locator('meta[name="dw-csrf"]').getAttribute('content');
  const made = await page.request.post(API, {
    headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf ?? '', Origin: ORIGIN },
    data: { type: 'service', name, strategyBody: 'Agree the scope first.', guardrails: { endsAfterMinutes: 20160 } },
  });
  expect(made.status()).toBe(201);
  await page.goto(PAGE);
  return name;
}

/** Runs one round again and again until the time is up; a round that takes over 12 s is a stall, printed with its events. */
async function loop(page: Page, label: string, round: (i: number) => Promise<void>, reset: () => Promise<void>): Promise<void> {
  const until = Date.now() + MINUTES * 60_000;
  let done = 0; let stalls = 0; let faults = 0; let longest = 0;
  while (Date.now() < until && stalls + faults < 6) {
    events = []; t0 = Date.now();
    let timer: NodeJS.Timeout | undefined;
    const work = round(done).then(() => 'ok', (e) => 'fault ' + String(e).split('\n').slice(0, 4).join(' | '));
    const end = await Promise.race([work, new Promise<string>((f) => { timer = setTimeout(() => f('stall'), 12_000); })]);
    clearTimeout(timer);
    longest = Math.max(longest, Date.now() - t0);
    if (end === 'ok') { done += 1; continue; }
    if (end === 'stall') stalls += 1; else faults += 1;
    const state = await Promise.race([
      page.evaluate(() => ({ ready: document.readyState, y: scrollY, note: document.getElementById('console-status')?.textContent, hist: JSON.stringify(history.state), off: document.querySelectorAll('button:disabled').length })).catch((e) => String(e).split('\n')[0]),
      new Promise((f) => setTimeout(() => f('no answer in 3 s'), 3000)),
    ]);
    console.log(`LOOP ${label} ${end} in round ${done} at step "${step}" state ${JSON.stringify(state)}\n  ` + events.slice(-90).join('\n  '));
    await reset();
  }
  console.log(`LOOP ${label} RESULT rounds=${done} stalls=${stalls} faults=${faults} longest=${longest} ms`);
}

test.describe.configure({ timeout: (MINUTES + 3) * 60_000 });

test('loop use: Use, then the built-in again, with the load wait', async ({ page }) => {
  const name = await start(page);
  await loop(page, 'use', async () => {
    at('first use'); await recordNamed(page, name).getByRole('button', { name: `Use for its type ${name}`, exact: true }).click();
    at('first note'); await expect(live(page)).toHaveText(CHOSEN);
    const builtIn = recordNamed(page, 'Platform default: a service');
    at('built-in not in use'); await expect(builtIn.locator('.badges')).toContainText('Not in use');
    const loaded = page.waitForEvent('load'); loaded.catch(() => {});
    at('second use'); await builtIn.getByRole('button', { name: 'Use for its type Platform default: a service', exact: true }).click();
    at('await loaded'); await loaded;
    at('second note'); await expect(live(page)).toHaveText(CHOSEN);
    at('built-in in use'); await expect(recordNamed(page, 'Platform default: a service').locator('.badges')).toContainText('In use');
    at('plain load'); await page.goto(PAGE);
  }, async () => {
    await page.goto(PAGE);
    const it = await page.request.get(`${API}/${SERVICE_BUILT_IN}`);
    if (!(await it.json()).inUse) {
      const csrf = await page.locator('meta[name="dw-csrf"]').getAttribute('content');
      await page.request.patch(`${API}/${SERVICE_BUILT_IN}`, { headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf ?? '', Origin: ORIGIN, 'If-Match': it.headers()['etag'] }, data: { inUse: true } });
      await page.goto(PAGE);
    }
  });
});

test('loop save: Edit, Save, the request\'s own headers', async ({ page }) => {
  const name = await start(page);
  let sent: Request | undefined;
  page.on('request', (r) => { if (r.method() === 'PATCH') sent = r; });
  await loop(page, 'save', async (i) => {
    const row = recordNamed(page, name);
    const etag = await row.getAttribute('data-etag');
    at('edit'); await row.getByRole('button', { name: `Edit ${name}`, exact: true }).click();
    at('fill'); await row.getByLabel('Ends after', { exact: true }).fill(String(1000 + (i % 500)));
    at('save'); await row.getByRole('button', { name: 'Save', exact: true }).click();
    at('saved note'); await expect(live(page)).toHaveText('Changes saved.');
    at('allHeaders'); expect((await sent!.allHeaders())['if-match']).toBe(etag);
    at('plain load'); await page.goto(PAGE);
  }, async () => { await page.goto(PAGE); });
});

test('loop axe', async ({ page }) => {
  await start(page);
  await loop(page, 'axe', async () => { at('axe'); await expectNoSeriousAxeFindings(page, 'loop'); }, async () => { await page.goto(PAGE); });
});

test('loop screenshot', async ({ page }) => {
  const name = await start(page);
  await recordNamed(page, name).getByRole('button', { name: `Edit ${name}`, exact: true }).click();
  await recordNamed(page, name).getByLabel('Ends after', { exact: true }).fill('0');
  await loop(page, 'screenshot', async () => { at('screenshot'); await page.screenshot({ fullPage: true }); }, async () => { await page.goto(PAGE); });
});
