import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { test, expect, type Page, type Request } from '@playwright/test';
import { expectNoSeriousAxeFindings } from './axe';
import { seedEntities, type Seeded } from './entities';
import { authenticatorCode, seedOwner, type Owner } from '../sign-in/owner';
import { answerCloudflare } from '../signed-out/cloudflare';

/**
 * S-E1 Engine settings and a participant's own listing limit on S-B6 (T10,
 * spec §8), against the real app and its edit API, signed in through the
 * real pages. Start it with e2e/console/run.sh.
 *
 * What the server writes into the pages, and every rule of the two writes,
 * is proven by the .NET tests (AdminEngineSettingsTests); these prove what
 * the browser adds: the page in its policy, edit mode and its one PATCH with
 * the value as a number, the server's sentence under the field, "Changes
 * saved." after the page loads itself anew, the 409 and Reload, axe on the
 * view, edit and error states, and 320 px. The setting is put back to 100
 * before each test ends, so the suites after this one find the seeded value.
 */

const ORIGIN = 'https://admin.core.dealoware.com';
const SIGN_IN = '/admin/sign-in';
const CODE = '/admin/sign-in/code';
const PAGE = '/admin/settings/engine';
const API = '/admin/api/settings/engine/listing-limit';
const PAUSE_API = '/admin/api/settings/engine/pause-limit';
const PASS_TOKEN = process.env.CONSOLE_E2E_TURNSTILE_TOKEN ?? '';
const ARTIFACTS = process.env.CONSOLE_E2E_ARTIFACTS;
const DB = process.env.SIGN_IN_E2E_DB ?? '';
const PYTHON = process.env.SIGN_IN_E2E_PYTHON ?? '';

const LIMIT_RULE = 'The listing limit must be a whole number from 1 to 10,000.';
const PAUSE_RULE = 'The pause limit must be a whole number of days from 1 to 90.';
const PAUSE_HINT = 'How many days a negotiation may stay paused after another negotiation agreed the item, before it is closed. A whole number from 1 to 90.';
const OVERRIDE_RULE = 'Leave empty to use the listing limit setting, or give a whole number from 1 to 10,000.';
const CONFLICT = 'This record changed after you opened it. Reload it and try again.';

let owner: Owner;
let seeded: Seeded;
let cspMessages: string[] = [];
let pageErrors: string[] = [];

function engine(): string {
  return test.info().project.name;
}

async function shot(page: Page, name: string): Promise<void> {
  if (!ARTIFACTS) return;
  const before = cspMessages.length;
  await page.screenshot({ path: `${ARTIFACTS}/${name}.png`, fullPage: true });
  if (engine() === 'webkit') {
    await page.waitForTimeout(150);
    cspMessages = cspMessages.filter((text, index) => index < before || !/apply a stylesheet/i.test(text));
  }
}

async function signIn(page: Page): Promise<void> {
  await page.goto(SIGN_IN);
  await expect(page.locator('#sign-in-form')).toBeVisible();
  await page.locator('#email').fill(owner.email);
  await page.locator('#password').fill(owner.password);
  await page.getByRole('button', { name: 'Continue', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + CODE, { timeout: 15_000 });
  await page.locator('#code').fill(authenticatorCode(owner.secret!));
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + '/admin/');
  await page.waitForLoadState('load');
}

/** The page has loaded and its stylesheet applies (a nav link is 2.5rem tall): only then is axe or a size fair. */
async function expectStyled(page: Page): Promise<void> {
  await page.waitForLoadState('load');
  const link = page.getByRole('navigation', { name: 'Admin' }).getByRole('link').first();
  await expect.poll(() => link.evaluate((el) => getComputedStyle(el).minHeight)).toBe('40px');
}

async function open(page: Page, address: string): Promise<void> {
  await page.goto(address);
  await expectStyled(page);
}

/** Every PATCH the page sends, from here on. */
function patchesOf(page: Page): Request[] {
  const sent: Request[] = [];
  page.on('request', (r) => {
    if (r.method() === 'PATCH') sent.push(r);
  });
  return sent;
}

/** The setting back at 100, through the page's own API with its tokens, if it is not there already. */
async function putTheSettingBack(page: Page, api: string = API, value: number = 100): Promise<void> {
  const read = await page.request.get(api);
  expect(read.status()).toBe(200);
  if ((await read.json()).value === value) return;
  const csrf = await page.locator('meta[name="dw-csrf"]').getAttribute('content');
  const reset = await page.request.patch(api, {
    headers: { 'Content-Type': 'application/json', 'If-Match': read.headers()['etag'], 'X-CSRF-TOKEN': csrf ?? '', Origin: ORIGIN },
    data: { value },
  });
  expect(reset.status()).toBe(200);
}

/** Takes a setting's row away, or puts it back as it was, behind the page's back (setting_rows.py, which refuses any other database). */
function settingRows(request: { take?: string; put?: unknown }): string {
  const run = spawnSync(PYTHON, [path.join(__dirname, 'setting_rows.py')], {
    input: JSON.stringify({ db: DB, ...request }),
    encoding: 'utf8',
    timeout: 30_000,
  });
  if (run.status !== 0) throw new Error(`setting_rows.py failed: ${run.stderr}`);
  return run.stdout;
}

const live = (page: Page) => page.locator('#console-status');
const editButton = (page: Page) => page.getByRole('button', { name: 'Edit', exact: true });
const saveButton = (page: Page) => page.getByRole('button', { name: 'Save', exact: true });
const limitBox = (page: Page) => page.getByRole('textbox', { name: 'Listing limit', exact: true });

test.beforeEach(async ({ page }) => {
  seeded = seedEntities();
  owner = seedOwner({ enrolled: true });
  cspMessages = [];
  pageErrors = [];
  page.on('console', (message) => {
    const text = message.text();
    if (!/content[- ]security[- ]policy/i.test(text)) return;
    if (text.includes('/favicon.ico')) return;
    const path = new URL(page.url()).pathname;
    if (path.startsWith('/admin/api/') || path.startsWith('/admin/assets/')) return;
    cspMessages.push(text);
  });
  page.on('pageerror', (error) => pageErrors.push(error.message));
  await answerCloudflare(page, { token: PASS_TOKEN });
});

test.afterEach(() => {
  expect(cspMessages).toEqual([]);
  expect(pageErrors).toEqual([]);
});

test('S-E1 from the nav: the limit as text; Edit, a value out of the rule is refused under the field; 150 saved as a number; "Changes saved."; axe; a screenshot', async ({ page }) => {
  await signIn(page);
  const nav = page.getByRole('navigation', { name: 'Admin' });
  await nav.getByRole('link', { name: 'Engine settings', exact: true }).click();
  await expect(page).toHaveURL(ORIGIN + PAGE);
  await expectStyled(page);
  await expect(page).toHaveTitle('Engine settings · Dealoware admin');
  await expect(page.locator('h1')).toHaveText('Engine settings');
  await expect(nav.locator('[aria-current="page"]')).toHaveText('Engine settings');
  try {
    await expect(page.locator('#record .details .view')).toHaveText('100');
    await expect(editButton(page)).toBeVisible();
    await expect(limitBox(page)).toBeHidden();
    await expectNoSeriousAxeFindings(page, 'engine_settings_view');

    await editButton(page).click();
    await expect(limitBox(page)).toBeFocused();
    // T13: S-E1 now has two records; the first one's edit-mode entry is the single-record page's, unchanged.
    await expect.poll(() => page.evaluate(() => history.state)).toEqual({ dwEdit: true });
    await expect(limitBox(page)).toHaveValue('100');
    await expect(saveButton(page)).toBeDisabled();
    await expectNoSeriousAxeFindings(page, 'engine_settings_edit');
    await shot(page, 'engine_settings_desktop');

    // Out of the rule: the server's sentence under the field and in the summary, which takes the focus.
    const patches = patchesOf(page);
    await limitBox(page).fill('0');
    await saveButton(page).click();
    await expect(page.locator('#edit-value-error')).toHaveText(LIMIT_RULE);
    await expect(page.locator('#edit-summary')).toBeFocused();
    await expect(page.locator('#edit-summary-list')).toHaveText(LIMIT_RULE);
    await expect(limitBox(page)).toHaveAttribute('aria-invalid', 'true');
    await expect(limitBox(page)).toHaveValue('0');
    await expectNoSeriousAxeFindings(page, 'engine_settings_error');
    expect(patches).toHaveLength(1);
    expect(patches[0].postDataJSON()).toEqual({ value: 0 });
    expect(new URL(patches[0].url()).pathname).toBe(API);

    // Words are not a number: sent as typed, and refused with the same sentence.
    await limitBox(page).fill('a lot');
    await saveButton(page).click();
    await expect(page.locator('#edit-value-error')).toHaveText(LIMIT_RULE);
    expect(patches[1].postDataJSON()).toEqual({ value: 'a lot' });

    await limitBox(page).fill('150');
    await saveButton(page).click();
    await expect(live(page)).toHaveText('Changes saved.');
    await expect(page.locator('#record .details .view')).toHaveText('150');
    await expect(limitBox(page)).toBeHidden();
    expect(patches[2].postDataJSON()).toEqual({ value: 150 });
    expect(patches).toHaveLength(3);
    const read = await page.request.get(API);
    expect((await read.json()).value).toBe(150);
  } finally {
    await putTheSettingBack(page);
  }
});

test(`T13, S-E1's second row: the pause limit, a record of its own; Edit hides the listing limit's Edit; 0 refused under its field; 14 saved as a number; "Changes saved."; axe`, async ({ page }) => {
  await signIn(page);
  await open(page, PAGE);
  const record = page.locator('#record-pause');
  const pauseEdit = page.getByRole('button', { name: 'Edit pause limit', exact: true });
  const daysBox = page.getByRole('textbox', { name: 'Pause limit', exact: true });
  try {
    await expect(record.locator('dt')).toHaveText('Pause limit');
    await expect(record.locator('.details .view')).toHaveText('7 days');
    await expect(page.locator('#record .details .view')).toHaveText('100');
    await expect(pauseEdit).toBeVisible();
    await expect(editButton(page)).toBeVisible();
    await expect(daysBox).toBeHidden();

    await pauseEdit.click();
    await expect(daysBox).toBeFocused();
    // Two records on the page: this one's edit-mode entry names it; the first record's entries carry no name.
    await expect.poll(() => page.evaluate(() => history.state)).toEqual({ dwEdit: true, dwRecord: '-pause' });
    await expect(daysBox).toHaveValue('7');
    await expect(page.locator('#edit-value-hint-pause')).toHaveText(PAUSE_HINT);
    // One record in edit mode at a time: the listing limit's Edit is gone meanwhile.
    await expect(editButton(page)).toBeHidden();
    await expect(limitBox(page)).toBeHidden();
    await expectNoSeriousAxeFindings(page, 'pause_limit_edit');

    const patches = patchesOf(page);
    await daysBox.fill('0');
    await saveButton(page).click();
    await expect(page.locator('#edit-value-error-pause')).toHaveText(PAUSE_RULE);
    await expect(page.locator('#edit-summary-pause')).toBeFocused();
    await expect(page.locator('#edit-summary-list-pause')).toHaveText(PAUSE_RULE);
    await expect(daysBox).toHaveAttribute('aria-invalid', 'true');
    await expectNoSeriousAxeFindings(page, 'pause_limit_error');
    expect(patches[0].postDataJSON()).toEqual({ value: 0 });
    expect(new URL(patches[0].url()).pathname).toBe(PAUSE_API);

    await daysBox.fill('14');
    await saveButton(page).click();
    await expect(live(page)).toHaveText('Changes saved.');
    await expect(record.locator('.details .view')).toHaveText('14 days');
    await expect(pauseEdit).toBeFocused();
    await expect(editButton(page)).toBeVisible();
    expect(patches[1].postDataJSON()).toEqual({ value: 14 });
    expect(patches).toHaveLength(2);
    expect((await (await page.request.get(PAUSE_API)).json()).value).toBe(14);
    expect((await (await page.request.get(API)).json()).value).toBe(100);
    await shot(page, 'engine_settings_pause_limit_desktop');
  } finally {
    await putTheSettingBack(page, PAUSE_API, 7);
  }
});

test(`T13, S-E1 with the listing limit's row missing: no #record, and the pause limit is still edited and saved in the browser`, async ({ page }) => {
  await signIn(page);
  const row = JSON.parse(settingRows({ take: 'listing-limit' }));
  const pauseEdit = page.getByRole('button', { name: 'Edit pause limit', exact: true });
  const daysBox = page.getByRole('textbox', { name: 'Pause limit', exact: true });
  try {
    await open(page, PAGE);
    await expect(page.locator('#listing-limit-missing')).toBeVisible();
    await expect(page.locator('#record')).toHaveCount(0);
    await expect(editButton(page)).toHaveCount(0);
    await expect(pauseEdit).toBeVisible();

    await pauseEdit.click();
    await expect(daysBox).toBeFocused();
    await expect.poll(() => page.evaluate(() => history.state)).toEqual({ dwEdit: true, dwRecord: '-pause' });
    const patches = patchesOf(page);
    await daysBox.fill('9');
    await saveButton(page).click();
    await expect(live(page)).toHaveText('Changes saved.');
    await expect(page.locator('#record-pause .details .view')).toHaveText('9 days');
    await expect(pauseEdit).toBeFocused();
    expect(patches[0].postDataJSON()).toEqual({ value: 9 });
    expect(patches).toHaveLength(1);
    expect((await (await page.request.get(PAUSE_API)).json()).value).toBe(9);
  } finally {
    await putTheSettingBack(page, PAUSE_API, 7);
    settingRows({ put: row });
  }
  expect((await page.request.get(API)).status()).toBe(200);
});

test('S-E1: a change made elsewhere after the page was opened is a 409 with Reload; nothing is saved over it', async ({ page }) => {
  await signIn(page);
  await open(page, PAGE);
  try {
    await editButton(page).click();
    // The setting moves on behind the page's back, with a token of its own.
    const read = await page.request.get(API);
    const csrf = await page.locator('meta[name="dw-csrf"]').getAttribute('content');
    const moved = await page.request.patch(API, {
      headers: { 'Content-Type': 'application/json', 'If-Match': read.headers()['etag'], 'X-CSRF-TOKEN': csrf ?? '', Origin: ORIGIN },
      data: { value: 120 },
    });
    expect(moved.status()).toBe(200);

    await limitBox(page).fill('130');
    await saveButton(page).click();
    await expect(page.locator('#edit-conflict-text')).toHaveText(CONFLICT);
    await expect(page.locator('#edit-conflict')).toBeFocused();
    expect((await (await page.request.get(API)).json()).value).toBe(120);

    await page.getByRole('button', { name: 'Reload', exact: true }).click();
    await expect(page.locator('#record .details .view')).toHaveText('120');
  } finally {
    await putTheSettingBack(page);
  }
});

test('S-E1 at 320 px: nothing scrolls sideways in view or edit mode; axe', async ({ page }) => {
  await signIn(page);
  await page.setViewportSize({ width: 320, height: 800 });
  await open(page, PAGE);
  const wide = () => page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);
  expect(await wide()).toBe(false);
  await editButton(page).click();
  expect(await wide()).toBe(false);
  await expect(limitBox(page)).toBeInViewport();
  await expectNoSeriousAxeFindings(page, 'engine_settings_320');
  await shot(page, 'engine_settings_320');
});

test('S-B6: a participant\'s own listing limit; set to 5, refused at 0, cleared back to the listing limit setting', async ({ page }) => {
  await signIn(page);
  const alex = seeded.participants['Alex Rivera'];
  await open(page, `/admin/participants/${alex.id}`);
  const row = page.locator('.detail', { has: page.locator('dt', { hasText: 'Listing limit' }) });
  await expect(row.locator('.view')).toHaveText('Uses the listing limit setting');

  const patches = patchesOf(page);
  await editButton(page).click();
  await expect(limitBox(page)).toHaveValue('');
  await limitBox(page).fill('0');
  await saveButton(page).click();
  await expect(page.locator('#edit-listingLimitOverride-error')).toHaveText(OVERRIDE_RULE);
  expect(patches[0].postDataJSON()).toEqual({ listingLimitOverride: 0 });
  await expectNoSeriousAxeFindings(page, 'participant_limit_error');

  await limitBox(page).fill('5');
  await saveButton(page).click();
  await expect(live(page)).toHaveText('Changes saved.');
  await expect(row.locator('.view')).toHaveText('5');
  expect(patches[1].postDataJSON()).toEqual({ listingLimitOverride: 5 });

  // An empty box clears it: the listing limit setting applies again.
  await editButton(page).click();
  await expect(limitBox(page)).toHaveValue('5');
  await limitBox(page).fill('');
  await saveButton(page).click();
  await expect(live(page)).toHaveText('Changes saved.');
  await expect(row.locator('.view')).toHaveText('Uses the listing limit setting');
  expect(patches[2].postDataJSON()).toEqual({ listingLimitOverride: null });
});
